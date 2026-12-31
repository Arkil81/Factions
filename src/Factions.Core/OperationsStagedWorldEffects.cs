using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Private WorldModel/FactionState effects for one staged Operations cycle (Slice 3). All reads
    /// and writes the cycle's matching/dispatch logic makes go through this journal until
    /// <see cref="TryCommit"/> publishes them, step by step, dropping any step whose effects no
    /// longer fit the live world. This class deliberately owns no persisted state; an incomplete
    /// instance is discarded on reload.
    /// See docs/handover/2026-08-14 HANDOVER.md's read/mutation map for the full effect inventory this
    /// mirrors.
    /// </summary>
    public sealed class OperationsStagedWorldEffects : IFuelLegSink
    {
        private sealed class NodeOverlay
        {
            public readonly Dictionary<string, long> Inventory;
            public readonly Dictionary<string, int> ShipStock;
            // Read-only copy — Operations never mutates store listings, but Consume/HasSuitable need
            // it to compute Available() against the same frozen instant as ShipStock.
            public readonly Dictionary<string, int> ListedForSale;
            public readonly Dictionary<string, double> DemandHistory;
            public DateTime LastHaulDepartedUtc;
            public DateTime LastMinedUtc;
            public DateTime MineCooldownUntilUtc;

            public NodeOverlay(SpatialNode node)
            {
                Inventory = new Dictionary<string, long>(node.Inventory);
                ShipStock = new Dictionary<string, int>(node.ShipStock);
                // The shelf and the roster-held hulls together: what no operation may draw.
                ListedForSale = new Dictionary<string, int>(ShipPool.Withheld(node));
                DemandHistory = new Dictionary<string, double>(node.DemandHistory);
                LastHaulDepartedUtc = node.LastHaulDepartedUtc;
                LastMinedUtc = node.LastMinedUtc;
                MineCooldownUntilUtc = node.MineCooldownUntilUtc;
            }
        }

        /// <summary>
        /// Everything one step of the cycle wrote, held apart so the commit can publish or drop it
        /// as a unit. The overlays above are what the cycle reads back; a group is what the commit
        /// replays: the changes a step made, not the values it left, so another actor's write between
        /// capture and commit survives.
        ///
        /// <para>A step is the unit because every effect that is valid only together is made inside
        /// one: a haul's hull, its load from each pickup source, its departure stamps, its fleet and
        /// fuel leg; a mine trip's hull, fleet, mined stamp, cooldown and preemption; a bootstrap
        /// transfer's draw and credit. Dropping a whole step is the same as that step finding
        /// nothing to do, which every later step already tolerates: each later decision saw at most
        /// what the dropped step left, so it was never optimistic about it.</para>
        /// </summary>
        private sealed class EffectGroup
        {
            public Dictionary<(string NodeId, string Key), long> Inventory;
            public Dictionary<(string NodeId, string Key), int> Ships;
            public Dictionary<string, DateTime> HaulDeparted, Mined, MineCooldown;
            public List<PendingFleetAction> Fleets;
            public List<FuelLegRecord> FuelLegs;
            public List<string> FuelLogs, Logs;
            // Parallel to Logs: the index in DemandPosts a line reports, or -1 for none.
            public List<int> LogDemand;
            public List<DemandEntry> DemandPosts;
            // Parallel to DemandPosts: whether the staged register saw the row as new.
            public List<bool> DemandIsNew;
            // Parallel to DemandPosts, filled at commit: whether the row was published.
            public List<bool> DemandPublished;
            public List<KeyValuePair<StandingOrder, DateTime>> ScanTimes;
            public List<KeyValuePair<StandingOrder, KeyValuePair<string, MineScanTally>>> ScanSignatures;
            // The step's Haul outcomes, so a dropped step can be taken back out of the counts.
            public int Dispatched, Direct, Pickup, Teleported;
            public List<InvestmentRequest> Investments;
            public List<KeyValuePair<string, string>> Preemptions;
            public bool Dropped;
        }

        private readonly Dictionary<string, NodeOverlay> _nodes;
        private readonly List<EffectGroup> _groups = new List<EffectGroup>();
        // Allocated on the step's first write, so a step that writes nothing costs nothing.
        private EffectGroup _open;
        // DemandRegister.ConsumeSequence at capture: a row consumed after it was met meanwhile.
        private long _consumeSequenceAtCapture;
        // Upsert-key tracking so PostInvestment's isNew return matches live InvestmentRegister.Post's
        // semantics (false on a same-key refresh) -- without this, MaybePostLocalShipyardInvestment's
        // isNew-gated log line fires once per failed vector instead of once per cycle whenever several
        // vectors in the same cycle route toward the same shipyard-less planet.
        private readonly HashSet<string> _investmentKeys = new HashSet<string>(StringComparer.Ordinal);
        // Staged non-destructive-until-commit consumption of this cycle's pending DemandHistory
        // credits: exactly the snapshot each node captured at Preparing time, subtracted at commit via
        // WorldModel.ConsumePendingDemandHistoryUpTo. Never drained early — see
        // FoldDemandHistory's staged counterpart in OperationsManager.Cycle.cs.
        private readonly Dictionary<string, Dictionary<string, double>> _pendingHistoryCredits
            = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        // This cycle's unserved demand rows, held here rather than written straight to FactionState
        // so an invalidated cycle discards them along with every other staged effect. Empty until
        // StageUnservedDemands runs, which is what makes a cycle that ended before matching (no
        // demands, no standing order) clear the faction's previous set at commit.
        private readonly List<UnservedDemand> _unservedDemands = new List<UnservedDemand>();
        // Faction-scoped demand upsert view mirroring DemandRegister.Post's last-write-wins
        // semantics, keyed exactly like DemandRegister's own composite key, so a same-cycle read
        // (PostShipDemand's max-capacity preserve) sees exactly what live Tick() would see.
        private readonly Dictionary<string, DemandEntry> _demandsByKey = new Dictionary<string, DemandEntry>(StringComparer.Ordinal);
        private bool _committed;

        private OperationsStagedWorldEffects(Dictionary<string, NodeOverlay> nodes)
        {
            _nodes = nodes;
        }

        public static OperationsStagedWorldEffects Capture(FactionState state, WorldModel world)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (world == null) throw new ArgumentNullException(nameof(world));

            var nodes = new Dictionary<string, NodeOverlay>(StringComparer.Ordinal);
            foreach (SpatialNode node in world.Graph.OwnedBy(state.Tag))
                nodes[node.Id] = new NodeOverlay(node);

            var effects = new OperationsStagedWorldEffects(nodes);
            effects._consumeSequenceAtCapture = world.Demand.ConsumeSequence;
            foreach (DemandEntry demand in world.Demand.SnapshotFactionDemands(state.Tag))
                effects._demandsByKey[DemandKey(demand)] = demand;
            foreach (InvestmentRequest investment in world.Investments.SnapshotFor(state.Tag))
                effects._investmentKeys.Add(InvestmentKey(investment));
            foreach (PendingFleetAction fleet in state.PendingFleets)
                if (fleet.FleetId != null) effects._heldFleetIds.Add(fleet.FleetId);

            return effects;
        }

        // ---- effect groups ----------------------------------------------------------------------------

        /// <summary>Starts a new effect group: everything written from here until the next call is
        /// published or dropped together. The cycle calls this once per step.</summary>
        public void BeginGroup() { _open = null; }

        /// <summary>Groups the last commit dropped because they no longer fit the live world.</summary>
        public int DroppedGroups { get; private set; }

        /// <summary>Haul outcomes counted in steps the last commit dropped: dispatches of any kind,
        /// direct dispatches, pickup-convoy dispatches, bootstrap transfers.</summary>
        public int DroppedDispatched { get; private set; }
        public int DroppedDirect { get; private set; }
        public int DroppedPickup { get; private set; }
        public int DroppedTeleported { get; private set; }

        /// <summary>Demand posts the last commit did not publish -- in a dropped step, or held back as
        /// already met -- split by whether the staged register counted them as new or a refresh.</summary>
        public int UnpublishedNewDemands { get; private set; }
        public int UnpublishedDemandRefreshes { get; private set; }

        /// <summary>Counts a Haul outcome against the open step, so the commit can take it back out
        /// if it drops the step.</summary>
        public void CountDispatch(int dispatched, int direct, int pickup, int teleported)
        {
            if (dispatched == 0 && direct == 0 && pickup == 0 && teleported == 0) return;
            EffectGroup g = Open();
            g.Dispatched += dispatched;
            g.Direct += direct;
            g.Pickup += pickup;
            g.Teleported += teleported;
        }

        /// <summary>Held until commit with the step that set it. See
        /// <see cref="IOperationsExecutionContext.SetNextScanUtc"/>.</summary>
        public void SetNextScanUtc(StandingOrder order, DateTime value)
        {
            if (order != null) Append(ref Open().ScanTimes, new KeyValuePair<StandingOrder, DateTime>(order, value));
        }

        public void SetScanLogSignature(StandingOrder order, string signature, MineScanTally scan)
        {
            if (order != null)
                Append(ref Open().ScanSignatures, new KeyValuePair<StandingOrder, KeyValuePair<string, MineScanTally>>(order,
                    new KeyValuePair<string, MineScanTally>(signature, scan)));
        }

        private EffectGroup Open()
        {
            if (_open == null)
            {
                _open = new EffectGroup();
                _groups.Add(_open);
            }
            return _open;
        }

        private static void AddDelta<T>(ref Dictionary<(string NodeId, string Key), T> map, string nodeId, string key,
            T delta, Func<T, T, T> add)
        {
            if (map == null) map = new Dictionary<(string NodeId, string Key), T>();
            T current;
            map.TryGetValue((nodeId, key), out current);
            map[(nodeId, key)] = add(current, delta);
        }

        private static void Stamp(ref Dictionary<string, DateTime> map, string nodeId, DateTime value)
        {
            if (map == null) map = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            map[nodeId] = value;
        }

        private static void Append<T>(ref List<T> list, T item)
        {
            if (list == null) list = new List<T>();
            list.Add(item);
        }

        // ---- inventory ----------------------------------------------------------------------------

        public long GetNodeInventory(string nodeId, string itemKey)
        {
            NodeOverlay node;
            long value;
            return _nodes.TryGetValue(nodeId, out node) && node.Inventory.TryGetValue(itemKey, out value) ? value : 0;
        }

        public void AddNodeInventory(string nodeId, string itemKey, long delta)
        {
            NodeOverlay node;
            if (!_nodes.TryGetValue(nodeId, out node) || string.IsNullOrEmpty(itemKey)) return;
            long current;
            node.Inventory.TryGetValue(itemKey, out current);
            long next = current + delta;
            if (next < 0) next = 0;
            node.Inventory[itemKey] = next;
            if (next != current) AddDelta(ref Open().Inventory, nodeId, itemKey, next - current, (a, b) => a + b);
        }

        // ---- ship stock -----------------------------------------------------------------------------

        public int GetShipStock(string nodeId, string prefabId)
        {
            NodeOverlay node;
            int value;
            return _nodes.TryGetValue(nodeId, out node) && node.ShipStock.TryGetValue(prefabId, out value) ? value : 0;
        }

        public IEnumerable<KeyValuePair<string, int>> SnapshotShipStock(string nodeId)
        {
            NodeOverlay node;
            return _nodes.TryGetValue(nodeId, out node) ? node.ShipStock : System.Linq.Enumerable.Empty<KeyValuePair<string, int>>();
        }

        public int ConsumeShip(string nodeId, ActionKind kind, IPrefabCatalogue cat, int desiredCount,
            out string prefabId, ShipPool.RouteEnvironment? route,
            ShipPool.RouteEnvironment? viaRoute = null, HaulHullCost cost = null)
        {
            NodeOverlay node;
            if (!_nodes.TryGetValue(nodeId, out node)) { prefabId = null; return 0; }
            int taken = ShipPool.Consume(node.ShipStock, node.ListedForSale, kind, cat, desiredCount, out prefabId, route, viaRoute, cost);
            RecordShips(nodeId, prefabId, -taken);
            return taken;
        }

        private void RecordShips(string nodeId, string prefabId, int delta)
        {
            if (delta == 0) return;
            AddDelta(ref Open().Ships, nodeId, prefabId ?? "", delta, (a, b) => a + b);
        }

        public int AvailableShips(string nodeId, string prefabId)
        {
            NodeOverlay node;
            return _nodes.TryGetValue(nodeId, out node)
                ? ShipPool.Available(node.ShipStock, node.ListedForSale, prefabId) : 0;
        }

        public int ConsumeShipPrefab(string nodeId, string prefabId, int desiredCount)
        {
            NodeOverlay node;
            if (!_nodes.TryGetValue(nodeId, out node)) return 0;
            int taken = ShipPool.ConsumePrefab(node.ShipStock, node.ListedForSale, prefabId, desiredCount);
            RecordShips(nodeId, prefabId, -taken);
            return taken;
        }

        public void ReturnShip(string nodeId, string prefabId, int count)
        {
            NodeOverlay node;
            if (!_nodes.TryGetValue(nodeId, out node) || count <= 0) return;
            ShipPool.Return(node.ShipStock, prefabId, count);
            RecordShips(nodeId, prefabId, count);
        }

        public bool HasSuitableShip(string nodeId, ActionKind kind, IPrefabCatalogue cat, ShipPool.RouteEnvironment? route,
            ShipPool.RouteEnvironment? viaRoute = null)
        {
            NodeOverlay node;
            return _nodes.TryGetValue(nodeId, out node)
                && ShipPool.HasSuitable(node.ShipStock, node.ListedForSale, kind, cat, route, viaRoute);
        }

        public bool OwnsSuitableShip(string nodeId, ActionKind kind, IPrefabCatalogue cat)
        {
            NodeOverlay node;
            return _nodes.TryGetValue(nodeId, out node) && ShipPool.HasSuitable(node.ShipStock, null, kind, cat, null);
        }

        // ---- haul timestamps ------------------------------------------------------------------------

        public DateTime GetLastHaulDepartedUtc(string nodeId)
        {
            NodeOverlay node;
            return _nodes.TryGetValue(nodeId, out node) ? node.LastHaulDepartedUtc : default(DateTime);
        }

        public void SetLastHaulDepartedUtc(string nodeId, DateTime value)
        {
            NodeOverlay node;
            if (!_nodes.TryGetValue(nodeId, out node)) return;
            node.LastHaulDepartedUtc = value;
            Stamp(ref Open().HaulDeparted, nodeId, value);
        }

        // ---- mine timestamp --------------------------------------------------------------------------

        public DateTime GetLastMinedUtc(string nodeId)
        {
            NodeOverlay node;
            return _nodes.TryGetValue(nodeId, out node) ? node.LastMinedUtc : default(DateTime);
        }

        public void SetLastMinedUtc(string nodeId, DateTime value)
        {
            NodeOverlay node;
            if (!_nodes.TryGetValue(nodeId, out node)) return;
            node.LastMinedUtc = value;
            Stamp(ref Open().Mined, nodeId, value);
        }

        /// <summary>False for a node this cycle never captured (anything the faction does not own),
        /// so the caller can fall back to the live value rather than read an unstaged node as
        /// "never cooled". The bootstrap Mine mint only ever stamps an owned deposit, so the staged
        /// branch is the one that matters; the fallback preserves the read for every other caller.</summary>
        public bool TryGetMineCooldownUntilUtc(string nodeId, out DateTime value)
        {
            NodeOverlay node;
            if (_nodes.TryGetValue(nodeId, out node)) { value = node.MineCooldownUntilUtc; return true; }
            value = default(DateTime);
            return false;
        }

        public void SetMineCooldownUntilUtc(string nodeId, DateTime value)
        {
            NodeOverlay node;
            if (!_nodes.TryGetValue(nodeId, out node)) return;
            node.MineCooldownUntilUtc = value;
            Stamp(ref Open().MineCooldown, nodeId, value);
        }

        /// <summary>Held until <see cref="TryCommit"/>, with the owner's trip that justifies it.</summary>
        public void RequestMinePreemption(string depositId, string ownerTag)
        {
            if (depositId != null && ownerTag != null)
                Append(ref Open().Preemptions, new KeyValuePair<string, string>(depositId, ownerTag));
        }

        // ---- demand history -------------------------------------------------------------------------

        public IEnumerable<KeyValuePair<string, double>> SnapshotDemandHistory(string nodeId)
        {
            NodeOverlay node;
            return _nodes.TryGetValue(nodeId, out node) ? node.DemandHistory : System.Linq.Enumerable.Empty<KeyValuePair<string, double>>();
        }

        public double GetDemandHistoryValue(string nodeId, string itemKey)
        {
            NodeOverlay node;
            double value;
            return _nodes.TryGetValue(nodeId, out node) && node.DemandHistory.TryGetValue(itemKey, out value) ? value : 0;
        }

        public void SetDemandHistory(string nodeId, string itemKey, double value)
        {
            NodeOverlay node;
            if (_nodes.TryGetValue(nodeId, out node)) node.DemandHistory[itemKey] = value;
        }

        public void RemoveDemandHistory(string nodeId, string itemKey)
        {
            NodeOverlay node;
            if (_nodes.TryGetValue(nodeId, out node)) node.DemandHistory.Remove(itemKey);
        }

        /// <summary>Stages this node's pending-credit snapshot, the credits the cycle folds, to be
        /// subtracted from the node's pending set at commit — see
        /// <see cref="WorldModel.ConsumePendingDemandHistoryUpTo"/>. Credits that arrive while the cycle
        /// runs are not in the snapshot and stay pending.</summary>
        public void StagePendingDemandHistoryConsumption(string nodeId, Dictionary<string, double> expected)
        {
            _pendingHistoryCredits[nodeId] = expected;
        }

        // ---- pending fleets -------------------------------------------------------------------------

        public void AppendPendingFleet(PendingFleetAction fleet) { Append(ref Open().Fleets, fleet); }

        /// <summary>Every id this cycle must not mint again: the faction's roster as captured, and
        /// each id minted since. An id minted for a dispatch that then fails stays reserved, which
        /// costs nothing -- the cycle's next mint simply takes the next ordinal. A fleet added to the
        /// roster after capture is not in this set, so its id can collide with one minted here; the
        /// commit drops the step that minted a colliding id rather than add a second fleet under
        /// it.</summary>
        private readonly HashSet<string> _heldFleetIds = new HashSet<string>(StringComparer.Ordinal);

        public string MintFleetId(string actorTag, DateTime departedUtc, string targetId, string extra)
        {
            string id = PendingFleetAction.MintId(_heldFleetIds.Contains, actorTag, departedUtc, targetId, extra);
            _heldFleetIds.Add(id);
            return id;
        }

        // ---- fuel ledger ----------------------------------------------------------------------------

        /// <summary>Buffers a leg the cycle priced. A discarded cycle never dispatched those legs,
        /// so it must not have measured them either.</summary>
        public void RecordFuelLeg(FuelLegRecord record) { Append(ref Open().FuelLegs, record); }

        /// <summary>The leg's FUEL_DRAWN line, buffered with the record it belongs to.</summary>
        public void AddFuelLog(string line) { if (line != null) Append(ref Open().FuelLogs, line); }

        // ---- demand register ------------------------------------------------------------------------

        public List<DemandEntry> SnapshotItemDemands(string factionTag)
        {
            var result = new List<DemandEntry>();
            foreach (DemandEntry d in _demandsByKey.Values)
                if (string.Equals(d.FactionTag, factionTag, StringComparison.Ordinal)
                    && d.Kind != null && d.Kind.StartsWith("Item:", StringComparison.Ordinal))
                    result.Add(d);
            return result;
        }

        public bool TryGetShipDemand(string factionTag, string kind, string nodeId, string destNodeId, out DemandEntry entry)
        {
            // OperationsManager only ever posts and reads fleet demands, so this asks for the
            // fleet row explicitly -- the same default the live DemandRegister.TryGet takes.
            return _demandsByKey.TryGetValue(
                DemandKey(factionTag, kind, nodeId, destNodeId, false, null), out entry);
        }

        public bool PostDemand(DemandEntry demand)
        {
            string key = DemandKey(demand);
            DemandEntry prior;
            bool isNew = !_demandsByKey.TryGetValue(key, out prior);
            // Same refresh-preserve contract as live DemandRegister.Post -- the staged entry is what
            // TryGetShipDemand/SnapshotItemDemands read back this cycle, and it is what the commit
            // replays, so dropping a preserved field here loses it for good.
            if (!isNew) demand = DemandEntry.PreserveOnRefresh(prior, demand);
            _demandsByKey[key] = demand;
            EffectGroup g = Open();
            Append(ref g.DemandPosts, demand);
            Append(ref g.DemandIsNew, isNew);
            return isNew;
        }

        // ---- investments ----------------------------------------------------------------------------

        public bool PostInvestment(InvestmentRequest investment)
        {
            Append(ref Open().Investments, investment);
            return _investmentKeys.Add(InvestmentKey(investment));
        }

        // ---- unserved demands ---------------------------------------------------------------------

        /// <summary>Stages the rows this cycle's matching found no owned source for. Replaces
        /// anything staged earlier, so a restarted phase cannot double-publish a row.</summary>
        public void StageUnservedDemands(IEnumerable<UnservedDemand> rows)
        {
            _unservedDemands.Clear();
            if (rows == null) return;
            foreach (UnservedDemand row in rows) _unservedDemands.Add(row);
        }

        // ---- logs -------------------------------------------------------------------------------------

        public void AddLog(string message)
        {
            AddLogFor(message, -1);
        }

        /// <summary>A line about the row the most recent <see cref="PostDemand"/> posted in this step;
        /// published only if that row is.</summary>
        public void AddDemandPostLog(string message)
        {
            EffectGroup g = _open;
            AddLogFor(message, g != null && g.DemandPosts != null ? g.DemandPosts.Count - 1 : -1);
        }

        private void AddLogFor(string message, int demandIndex)
        {
            if (message == null) return;
            EffectGroup g = Open();
            Append(ref g.Logs, message);
            Append(ref g.LogDemand, demandIndex);
        }

        /// <summary>The node ids captured for this cycle — the faction's owned nodes at begin time.</summary>
        public IEnumerable<string> NodeIds { get { return _nodes.Keys; } }

        /// <summary>
        /// Publishes this journal and reports whether it did.
        ///
        /// <para>Refused only when <see cref="OperationsCycleCommitGuard.IsStillValid"/> fails: the
        /// faction's dormancy, the nodes it owns and their identity, or its standing orders changed.
        /// Those are the plan's premises; nothing is written, and the caller restarts the cycle.</para>
        ///
        /// <para>Otherwise it always publishes. The demand history the cycle folded is published as
        /// staged (Operations is its only writer), and the pending credits it folded are subtracted
        /// from what is pending now, so credits that arrived while it ran stay pending. Then each
        /// step's <see cref="EffectGroup"/> is checked against the live world, in the order the steps
        /// ran, and either applied or dropped whole. A group is dropped when one of its draws finds
        /// less stock than it takes, a hull it takes is no longer drawable (taken, listed for sale or
        /// held for a roster), a fleet it adds carries an id the roster now holds, or that fleet
        /// delivers to a (node, item) pair claimed since capture. An applied group moves inventories
        /// and ship stock by its own change, on top of whatever other actors wrote meanwhile, and
        /// moves a node's timestamps only forward. A dropped group's fleets, fuel legs, demand posts,
        /// investments, preemptions, standing-order scan times and log lines are dropped with it; the
        /// next sweep plans that work again from the world as it then is. A fleet also drops its group
        /// when a sibling item of the same metal order at its delivery node was claimed since capture,
        /// as the matcher would have skipped the row.</para>
        ///
        /// <para>A demand row the cycle posted is not published if the register consumed a row of the
        /// same faction, kind and node since capture: that need was met while the cycle ran, and
        /// re-posting it would revive the row the consumer just retired. A line the cycle logged about
        /// that row (<see cref="AddDemandPostLog"/>) is held back with it.</para>
        /// </summary>
        public bool TryCommit(OperationsCycleCommitGuard guard, FactionState state, WorldModel world, List<string> log)
        {
            if (_committed || guard == null || state == null || world == null || !guard.IsStillValid(state, world))
                return false;

            foreach (var credit in _pendingHistoryCredits)
                world.ConsumePendingDemandHistoryUpTo(credit.Key, credit.Value);
            foreach (KeyValuePair<string, NodeOverlay> entry in _nodes)
                ReplaceDouble(world.Graph.Nodes[entry.Key].DemandHistory, entry.Value.DemandHistory);

            var liveIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (PendingFleetAction fleet in state.PendingFleets)
                if (fleet.FleetId != null) liveIds.Add(fleet.FleetId);
            var added = new HashSet<(string NodeId, string ItemKey)>();
            guard.CollectAddedClaimPairs(state, added);
            var scratch = new HashSet<(string NodeId, string ItemKey)>();

            int dropped = 0, droppedDispatched = 0, droppedDirect = 0, droppedPickup = 0, droppedTeleported = 0;
            foreach (EffectGroup group in _groups)
            {
                if (!GroupFits(group, world, liveIds, added, scratch))
                {
                    group.Dropped = true;
                    dropped++;
                    droppedDispatched += group.Dispatched;
                    droppedDirect += group.Direct;
                    droppedPickup += group.Pickup;
                    droppedTeleported += group.Teleported;
                    continue;
                }
                ApplyGroup(group, world);
                if (group.Fleets != null)
                    foreach (PendingFleetAction fleet in group.Fleets)
                        if (fleet.FleetId != null) liveIds.Add(fleet.FleetId);
            }
            DroppedGroups = dropped;
            DroppedDispatched = droppedDispatched;
            DroppedDirect = droppedDirect;
            DroppedPickup = droppedPickup;
            DroppedTeleported = droppedTeleported;

            // Armed here rather than when the fleet was staged, for the reason the fuel draw below
            // is: the groups have just published, so the draw reads the stock this cycle really
            // leaves behind and a dropped group draws nothing.
            foreach (EffectGroup group in _groups)
            {
                if (group.Dropped || group.Fleets == null) continue;
                foreach (PendingFleetAction staged in group.Fleets)
                {
                    PendingFleetAction fleet = staged;
                    FleetMunitions.Arm(ref fleet, world, world.Tuning, log, state);
                    state.PendingFleets.Add(fleet);
                }
            }
            if (world.FuelLedger != null)
            {
                // The draw runs here, not when the leg was priced: the groups above have just
                // published, so it reads the stock this cycle really leaves behind, and a cycle that
                // was discarded and re-run takes the fuel exactly once.
                foreach (EffectGroup group in _groups)
                {
                    if (group.Dropped || group.FuelLegs == null) continue;
                    for (int i = 0; i < group.FuelLegs.Count; i++)
                    {
                        FuelLegRecord leg = group.FuelLegs[i];
                        leg.Draw = DrawForLeg(leg, state, world, log);
                        world.FuelLedger.Record(leg);
                    }
                }
            }
            if (log != null)
                foreach (EffectGroup group in _groups)
                    if (!group.Dropped && group.FuelLogs != null) log.AddRange(group.FuelLogs);
            OperationsManager.PublishUnservedDemands(state, _unservedDemands);
            int unpublishedNew = 0, unpublishedRefresh = 0;
            foreach (EffectGroup group in _groups)
            {
                if (group.DemandPosts == null) continue;
                group.DemandPublished = new List<bool>(group.DemandPosts.Count);
                for (int i = 0; i < group.DemandPosts.Count; i++)
                {
                    DemandEntry demand = group.DemandPosts[i];
                    bool publish = !group.Dropped
                        && !world.Demand.ConsumedSince(demand.FactionTag, demand.Kind, demand.NodeId,
                            demand.DestinedForSale, _consumeSequenceAtCapture);
                    group.DemandPublished.Add(publish);
                    if (publish) world.Demand.Post(demand);
                    else if (group.DemandIsNew[i]) unpublishedNew++;
                    else unpublishedRefresh++;
                }
            }
            UnpublishedNewDemands = unpublishedNew;
            UnpublishedDemandRefreshes = unpublishedRefresh;
            foreach (EffectGroup group in _groups)
                if (!group.Dropped && group.Investments != null)
                    foreach (InvestmentRequest investment in group.Investments) world.Investments.Post(investment);
            foreach (EffectGroup group in _groups)
                if (!group.Dropped && group.Preemptions != null)
                    foreach (KeyValuePair<string, string> p in group.Preemptions) MinePreemption.Request(world, p.Key, p.Value);
            if (log != null)
                foreach (EffectGroup group in _groups)
                {
                    if (group.Dropped || group.Logs == null) continue;
                    for (int i = 0; i < group.Logs.Count; i++)
                    {
                        int about = group.LogDemand[i];
                        if (about >= 0 && !group.DemandPublished[about]) continue;
                        log.Add(group.Logs[i]);
                    }
                }
            _committed = true;
            return true;
        }

        /// <summary>Whether <paramref name="group"/> still fits the live world, with every group
        /// before it already applied. See <see cref="TryCommit"/>.</summary>
        private static bool GroupFits(EffectGroup group, WorldModel world, HashSet<string> liveIds,
            HashSet<(string NodeId, string ItemKey)> added, HashSet<(string NodeId, string ItemKey)> scratch)
        {
            SpatialNode live;
            if (group.Inventory != null)
                foreach (KeyValuePair<(string NodeId, string Key), long> d in group.Inventory)
                {
                    if (d.Value >= 0) continue;
                    if (!world.Graph.Nodes.TryGetValue(d.Key.NodeId, out live)) return false;
                    long now;
                    live.Inventory.TryGetValue(d.Key.Key, out now);
                    if (now < -d.Value) return false;
                }
            if (group.Ships != null)
                foreach (KeyValuePair<(string NodeId, string Key), int> d in group.Ships)
                {
                    if (d.Value >= 0) continue;
                    if (!world.Graph.Nodes.TryGetValue(d.Key.NodeId, out live)) return false;
                    if (ShipPool.Drawable(live, d.Key.Key) < -d.Value) return false;
                }
            if (group.Fleets != null)
                foreach (PendingFleetAction fleet in group.Fleets)
                {
                    if (fleet.FleetId != null && liveIds.Contains(fleet.FleetId)) return false;
                    if (added.Count == 0) continue;
                    scratch.Clear();
                    OperationsManager.AddHaulClaimPairs(fleet, scratch, false, true);
                    // The matcher skips a metal order's row when another member of that order at the
                    // node is claimed (MetalOrders.SiblingClaimed), so a sibling claimed since
                    // capture drops the haul as its own pair would.
                    foreach (var pair in scratch)
                        if (added.Contains(pair) || MetalOrders.SiblingClaimed(world, pair.NodeId, pair.ItemKey, added))
                            return false;
                }
            return true;
        }

        /// <summary>Moves the live nodes by <paramref name="group"/>'s own change. Its draws were
        /// checked by <see cref="GroupFits"/>; the floors at zero only mirror the overlay's.</summary>
        private static void ApplyGroup(EffectGroup group, WorldModel world)
        {
            if (group.Inventory != null)
                foreach (KeyValuePair<(string NodeId, string Key), long> d in group.Inventory)
                {
                    SpatialNode live = world.Graph.Nodes[d.Key.NodeId];
                    long now;
                    live.Inventory.TryGetValue(d.Key.Key, out now);
                    long next = now + d.Value;
                    live.Inventory[d.Key.Key] = next < 0 ? 0 : next;
                }
            if (group.Ships != null)
                foreach (KeyValuePair<(string NodeId, string Key), int> d in group.Ships)
                {
                    SpatialNode live = world.Graph.Nodes[d.Key.NodeId];
                    int now;
                    live.ShipStock.TryGetValue(d.Key.Key, out now);
                    int next = now + d.Value;
                    live.ShipStock[d.Key.Key] = next < 0 ? 0 : next;
                }
            if (group.HaulDeparted != null)
                foreach (KeyValuePair<string, DateTime> s in group.HaulDeparted)
                {
                    SpatialNode live = world.Graph.Nodes[s.Key];
                    if (s.Value > live.LastHaulDepartedUtc) live.LastHaulDepartedUtc = s.Value;
                }
            if (group.Mined != null)
                foreach (KeyValuePair<string, DateTime> s in group.Mined)
                {
                    SpatialNode live = world.Graph.Nodes[s.Key];
                    if (s.Value > live.LastMinedUtc) live.LastMinedUtc = s.Value;
                }
            if (group.MineCooldown != null)
                foreach (KeyValuePair<string, DateTime> s in group.MineCooldown)
                {
                    SpatialNode live = world.Graph.Nodes[s.Key];
                    if (s.Value > live.MineCooldownUntilUtc) live.MineCooldownUntilUtc = s.Value;
                }
            if (group.ScanTimes != null)
                foreach (KeyValuePair<StandingOrder, DateTime> s in group.ScanTimes) s.Key.NextScanUtc = s.Value;
            if (group.ScanSignatures != null)
                foreach (KeyValuePair<StandingOrder, KeyValuePair<string, MineScanTally>> s in group.ScanSignatures)
                {
                    s.Key.LastScanLogSignature = s.Value.Key;
                    s.Key.LastScan = s.Value.Value;
                }
        }

        /// <summary>One committed leg's draw, or null when the mode is below
        /// <see cref="FuelDrawModes.Draw"/>, the site named no origin, or the node has since gone.
        /// The FUEL_IMPORTED line goes into the same log the cycle's other lines do.</summary>
        private static FuelDrawResult DrawForLeg(FuelLegRecord leg, FactionState state, WorldModel world,
                                                 List<string> log)
        {
            if (world.Tuning == null) return null;
            if (string.IsNullOrEmpty(leg.OriginNodeId) || leg.Burn == null) return null;

            SpatialNode node;
            if (!world.Graph.Nodes.TryGetValue(leg.OriginNodeId, out node)) return null;

            if (world.Tuning.FuelDrawMode < FuelDrawModes.Draw)
            {
                FuelDraw.MeterBurn(node, leg.Burn, world.UtcNow, world.Tuning);
                return null;
            }

            FuelDrawResult draw = FuelDraw.TryFuel(node, leg.Burn, state, world, world.Tuning);
            if (!draw.Any) return null;
            RosterLog.Fuel(world, state.Tag, leg.LogId, draw);
            if (DebugTraces.Fuel && log != null && FuelMeter.ShouldReport(draw))
                log.Add(FuelMeter.FormatImport(leg.LogId, state.Tag, node.Id, draw));
            return draw;
        }

        private static void ReplaceDouble(Dictionary<string, double> target, Dictionary<string, double> source)
        {
            target.Clear();
            foreach (KeyValuePair<string, double> item in source) target.Add(item.Key, item.Value);
        }

        private static string DemandKey(DemandEntry demand)
        {
            return DemandKey(demand.FactionTag, demand.Kind, demand.NodeId, demand.DestNodeId,
                demand.DestinedForSale, demand.RequiredGridSize);
        }

        private static string DemandKey(string factionTag, string kind, string nodeId, string destNodeId,
            bool destinedForSale, string requiredGridSize)
        {
            return (factionTag ?? string.Empty) + "" + (kind ?? string.Empty) + ""
                + (nodeId ?? string.Empty) + "" + (destNodeId ?? string.Empty) + ""
                + (destinedForSale ? "1" : "0") + "" + (requiredGridSize ?? string.Empty);
        }

        private static string InvestmentKey(InvestmentRequest investment)
        {
            return (investment.FactionTag ?? string.Empty) + "" + ((int)investment.Cap).ToString()
                + "" + (investment.TargetPlanetId ?? string.Empty)
                + SiteTerm(investment.TargetSite)
                + "\u001f" + (investment.TargetFeature ?? string.Empty);
        }

        /// <summary>The staged key must split the two regions of one body exactly as
        /// <see cref="InvestmentRegister"/>'s own dedupe key does, or a ground request and a well
        /// request for the same planet fold into one staged entry.</summary>
        private static string SiteTerm(StationSite? site)
        {
            return site == null ? string.Empty : "\u001f" + ((int)site.Value).ToString();
        }
    }
}
