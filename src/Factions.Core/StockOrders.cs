using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Stock standing orders (<see cref="StandingOrderKind.Stock"/>): "keep N of this item at this
    /// node". An order does two things and nothing else.
    ///
    /// <para><b>It asks.</b> Each production pass posts the node's gap as demand, in the row shape
    /// <see cref="FleetMunitions.PostReserveForNode"/> uses: a <c>Need:</c> row for the gap and a gross
    /// <c>Item:</c> row for the target. From there the item arrives by whatever already serves a
    /// demand row: a haul from another owned node, the faction's own production, or a purchase from a
    /// partner that has it.</para>
    ///
    /// <para><b>It holds.</b> <see cref="Keep"/> is subtracted from the node's routable surplus, so the
    /// target is neither hauled away to another node's demand nor sold. The faction's own use is not
    /// held back: player withdrawals (<see cref="NodeTransfer"/>), production inputs and fleet
    /// munition draws (<c>FleetMunitions.Arm</c>).
    /// The order refills what they take.</para>
    ///
    /// <para><b>Its rank claims.</b> An order's <see cref="StandingOrder.Priority"/> puts its item, and
    /// the inputs of the recipe that makes it, on the claim scale ship builds and capability installs
    /// share (<see cref="StockClaimFloor"/>): a build or install ranked below the order leaves them,
    /// and a tie goes to the build or install. Rank 0 claims nothing they would give up.</para>
    ///
    /// <para>Several orders for the same node and item add up. A paused order, or one at a node the
    /// faction does not own, neither asks nor holds.</para>
    ///
    /// <para><b>A metal order</b> (<c>Metal:Iron</c>) asks for a source of a metal rather than one
    /// item: the ingot or any ore that refines to it (<see cref="MetalYieldTable"/>), counted in
    /// metal-equivalent units, co-products included. It asks with one row per candidate item
    /// (<see cref="PostMetalDemands"/>) and holds what it has counted, the ingot first
    /// (<see cref="Publish"/>). Its rank claims nothing yet: the claim scale is per item.</para>
    ///
    /// <para>Provenance: FAC-431; all stations FAC-499; rank FAC-501; metal orders FAC-545.</para>
    /// </summary>
    public static class StockOrders
    {
        /// <summary>Summed target per (node, item) over <paramref name="state"/>'s unpaused Stock
        /// orders at nodes it owns. Null when there are none.
        ///
        /// <para>An <see cref="StandingOrder.AllStations"/> order applies at every founded station
        /// the faction owns, read from ownership now, so a station founded or taken later is covered
        /// with no edit. The most specific order wins: at a (node, item) any per-node order names,
        /// the per-node orders alone set the target and the all-stations orders are ignored there, so
        /// a player can raise or lower one station against the faction default.</para></summary>
        public static Dictionary<(string NodeId, string ItemKey), long> Targets(FactionState state, SpatialGraph graph)
        {
            Dictionary<(string NodeId, string ItemKey), int> ranks;
            return WithoutMetal(Collect(state, graph, false, out ranks), null);
        }

        /// <summary><see cref="Targets"/>, and in <paramref name="ranks"/> the highest
        /// <see cref="StandingOrder.Priority"/> among the orders that set each target -- the per-node
        /// orders where one names the (node, item), the all-stations orders elsewhere.</summary>
        public static Dictionary<(string NodeId, string ItemKey), long> TargetsWithRanks(
            FactionState state, SpatialGraph graph, out Dictionary<(string NodeId, string ItemKey), int> ranks)
        {
            return WithoutMetal(Collect(state, graph, true, out ranks), ranks);
        }

        /// <summary>Summed target per (node, metal key) over the unpaused metal Stock orders
        /// (<c>Metal:Iron</c>), by the same station and override rules as <see cref="Targets"/>.
        /// Metal-equivalent units. Null when there are none.</summary>
        public static Dictionary<(string NodeId, string ItemKey), long> MetalTargets(FactionState state, SpatialGraph graph)
        {
            Dictionary<(string NodeId, string ItemKey), int> ranks;
            Dictionary<(string NodeId, string ItemKey), long> all = Collect(state, graph, false, out ranks);
            if (all == null) return null;
            Dictionary<(string NodeId, string ItemKey), long> metal = null;
            foreach (KeyValuePair<(string NodeId, string ItemKey), long> t in all)
            {
                if (!MetalYieldTable.IsMetalKey(t.Key.ItemKey)) continue;
                if (metal == null) metal = new Dictionary<(string NodeId, string ItemKey), long>();
                metal[t.Key] = t.Value;
            }
            return metal;
        }

        /// <summary>What <paramref name="state"/>'s Stock orders keep at <paramref name="nodeId"/>, by item
        /// key, metal keys included: the targets the orders act on (<see cref="Collect"/>'s rule, an
        /// all-stations order applying where no station order names the item), with whether a station
        /// order sets it. Empty when nothing is kept there. What the station window's Wanted column
        /// shows.</summary>
        public static Dictionary<string, KeyValuePair<long, bool>> WantedAt(FactionState state, SpatialGraph graph,
            string nodeId)
        {
            var result = new Dictionary<string, KeyValuePair<long, bool>>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(nodeId)) return result;
            Dictionary<(string NodeId, string ItemKey), int> ranks;
            Dictionary<(string NodeId, string ItemKey), long> all = Collect(state, graph, false, out ranks);
            if (all == null) return result;
            var byStation = new HashSet<string>(StringComparer.Ordinal);
            foreach (StandingOrder o in state.StandingOrders)
                if (o.Kind == StandingOrderKind.Stock && !o.Paused && !o.AllStations && o.TargetQuantity > 0
                    && string.Equals(o.NodeId, nodeId, StringComparison.Ordinal) && o.ItemKey != null)
                    byStation.Add(o.ItemKey);
            foreach (KeyValuePair<(string NodeId, string ItemKey), long> t in all)
                if (string.Equals(t.Key.NodeId, nodeId, StringComparison.Ordinal))
                    result[t.Key.ItemKey] = new KeyValuePair<long, bool>(t.Value, byStation.Contains(t.Key.ItemKey));
            return result;
        }

        // A metal key names no inventory item, so every per-item consumer (the keeps, the demand
        // rows, the rank claims) sees the concrete items a metal order resolves to instead.
        private static Dictionary<(string NodeId, string ItemKey), long> WithoutMetal(
            Dictionary<(string NodeId, string ItemKey), long> targets, Dictionary<(string NodeId, string ItemKey), int> ranks)
        {
            if (targets == null) return null;
            List<(string NodeId, string ItemKey)> metal = null;
            foreach ((string NodeId, string ItemKey) key in targets.Keys)
                if (MetalYieldTable.IsMetalKey(key.ItemKey)) (metal ?? (metal = new List<(string NodeId, string ItemKey)>())).Add(key);
            if (metal == null) return targets;
            foreach ((string NodeId, string ItemKey) key in metal)
            {
                targets.Remove(key);
                if (ranks != null) ranks.Remove(key);
            }
            return targets.Count > 0 ? targets : null;
        }

        private static Dictionary<(string NodeId, string ItemKey), long> Collect(
            FactionState state, SpatialGraph graph, bool wantRanks,
            out Dictionary<(string NodeId, string ItemKey), int> ranks)
        {
            ranks = null;
            if (state == null || graph == null || state.StandingOrders.Count == 0) return null;
            Dictionary<(string NodeId, string ItemKey), long> targets = null;
            Dictionary<string, long> everyStation = null;
            Dictionary<string, int> everyStationRank = null;
            foreach (StandingOrder o in state.StandingOrders)
            {
                if (o.Kind != StandingOrderKind.Stock || o.Paused || o.TargetQuantity <= 0) continue;
                if (string.IsNullOrEmpty(o.ItemKey)) continue;
                long prior;
                if (o.AllStations)
                {
                    if (everyStation == null) everyStation = new Dictionary<string, long>(StringComparer.Ordinal);
                    everyStation.TryGetValue(o.ItemKey, out prior);
                    everyStation[o.ItemKey] = prior + o.TargetQuantity;
                    if (wantRanks)
                    {
                        if (everyStationRank == null) everyStationRank = new Dictionary<string, int>(StringComparer.Ordinal);
                        int rank;
                        everyStationRank[o.ItemKey] = everyStationRank.TryGetValue(o.ItemKey, out rank)
                            ? Math.Max(rank, o.Priority) : o.Priority;
                    }
                    continue;
                }
                if (string.IsNullOrEmpty(o.NodeId)) continue;
                SpatialNode node;
                if (!graph.Nodes.TryGetValue(o.NodeId, out node)) continue;
                if (!string.Equals(node.OwnerFactionTag, state.Tag, StringComparison.Ordinal)) continue;

                if (targets == null) targets = new Dictionary<(string NodeId, string ItemKey), long>();
                var key = (o.NodeId, o.ItemKey);
                targets.TryGetValue(key, out prior);
                targets[key] = prior + o.TargetQuantity;
                if (wantRanks)
                {
                    if (ranks == null) ranks = new Dictionary<(string NodeId, string ItemKey), int>();
                    int rank;
                    ranks[key] = ranks.TryGetValue(key, out rank) ? Math.Max(rank, o.Priority) : o.Priority;
                }
            }

            if (everyStation != null)
            {
                foreach (SpatialNode node in CoveredStations(state, graph))
                {
                    foreach (KeyValuePair<string, long> item in everyStation)
                    {
                        if (targets == null) targets = new Dictionary<(string NodeId, string ItemKey), long>();
                        var key = (node.Id, item.Key);
                        if (targets.ContainsKey(key)) continue;
                        targets[key] = item.Value;
                        if (wantRanks)
                        {
                            if (ranks == null) ranks = new Dictionary<(string NodeId, string ItemKey), int>();
                            ranks[key] = everyStationRank[item.Key];
                        }
                    }
                }
            }
            return targets;
        }

        /// <summary>The founded stations <paramref name="state"/> owns, which an
        /// <see cref="StandingOrder.AllStations"/> order covers.</summary>
        public static List<SpatialNode> CoveredStations(FactionState state, SpatialGraph graph)
        {
            var stations = new List<SpatialNode>();
            if (state == null || graph == null) return stations;
            foreach (SpatialNode node in graph.Nodes.Values)
                if (Economy.HasPhysicalStation(node)
                    && string.Equals(node.OwnerFactionTag, state.Tag, StringComparison.Ordinal))
                    stations.Add(node);
            return stations;
        }

        /// <summary>The founded stations at which an <see cref="StandingOrder.AllStations"/> order
        /// sets the target — every covered station a per-node order for the item does not override —
        /// and that target in <paramref name="target"/>: the sum of the item's unpaused all-stations
        /// orders, counting <paramref name="order"/> even while paused, so a paused order still reads
        /// what it would ask. Empty for any other order.</summary>
        public static List<SpatialNode> AppliedStations(FactionState state, SpatialGraph graph, StandingOrder order,
                                                        out long target)
        {
            target = 0;
            var applied = new List<SpatialNode>();
            if (state == null || graph == null || order == null || !order.AllStations
                || string.IsNullOrEmpty(order.ItemKey)) return applied;

            var overridden = new HashSet<string>(StringComparer.Ordinal);
            foreach (StandingOrder o in state.StandingOrders)
            {
                if (o.Kind != StandingOrderKind.Stock || o.TargetQuantity <= 0) continue;
                if (!string.Equals(o.ItemKey, order.ItemKey, StringComparison.Ordinal)) continue;
                if (o.AllStations)
                {
                    if (!o.Paused || ReferenceEquals(o, order)) target += o.TargetQuantity;
                }
                else if (!o.Paused && !string.IsNullOrEmpty(o.NodeId)) overridden.Add(o.NodeId);
            }

            foreach (SpatialNode station in CoveredStations(state, graph))
                if (!overridden.Contains(station.Id)) applied.Add(station);
            return applied;
        }

        /// <summary>Recomputes <paramref name="state"/>'s targets and records them on
        /// <paramref name="world"/> as the keeps <see cref="Keep"/> reads. Returns them.</summary>
        public static Dictionary<(string NodeId, string ItemKey), long> Publish(FactionState state, WorldModel world)
        {
            if (state == null || world == null) return null;
            Dictionary<(string NodeId, string ItemKey), long> targets = Targets(state, world.Graph);
            Dictionary<(string NodeId, string ItemKey), long> metal = MetalTargets(state, world.Graph);
            if (metal == null || world.MetalYields == null)
            {
                world.SetStockOrderKeeps(state.Tag, targets);
                world.SetMetalGroups(state.Tag, null);
                return targets;
            }

            var keeps = targets != null
                ? new Dictionary<(string NodeId, string ItemKey), long>(targets)
                : new Dictionary<(string NodeId, string ItemKey), long>();
            var metalKeeps = new Dictionary<(string NodeId, string ItemKey), long>();
            Dictionary<string, List<MetalGroup>> groups = null;
            foreach (KeyValuePair<(string NodeId, string ItemKey), long> t in metal)
            {
                SpatialNode node;
                if (!world.Graph.Nodes.TryGetValue(t.Key.NodeId, out node) || node == null) continue;
                string ingot = MetalYieldTable.IngotOf(t.Key.ItemKey);
                Dictionary<string, double> sources = world.MetalYields.SourcesOf(node, ingot);
                KeepMetal(t.Key.NodeId, t.Value, sources, node.Inventory, metalKeeps);
                if (world.MetalYields.HeldEquivalent(node, ingot, node.Inventory) >= t.Value) continue;

                if (groups == null) groups = new Dictionary<string, List<MetalGroup>>(StringComparer.Ordinal);
                List<MetalGroup> atNode;
                if (!groups.TryGetValue(t.Key.NodeId, out atNode))
                {
                    atNode = new List<MetalGroup>();
                    groups[t.Key.NodeId] = atNode;
                }
                var g = new MetalGroup { NodeId = t.Key.NodeId, IngotKey = ingot };
                foreach (KeyValuePair<string, double> s in sources) g.Yields[s.Key] = s.Value;
                atNode.Add(g);
            }
            foreach (KeyValuePair<(string NodeId, string ItemKey), long> k in metalKeeps)
            {
                long prior;
                keeps.TryGetValue(k.Key, out prior);
                keeps[k.Key] = prior + k.Value;
            }
            world.SetStockOrderKeeps(state.Tag, keeps);
            world.SetMetalGroups(state.Tag, groups);
            return targets;
        }

        /// <summary>What a metal order holds at its node: the ingot first, then the ores by
        /// falling yield, until the held metal-equivalent reaches the target. One unit that
        /// counts toward two metals is held once, for the larger claim.</summary>
        private static void KeepMetal(string nodeId, long target, Dictionary<string, double> sources,
            IDictionary<string, long> inventory, Dictionary<(string NodeId, string ItemKey), long> keeps)
        {
            var order = new List<KeyValuePair<string, double>>(sources);
            order.Sort((a, b) =>
            {
                int c = b.Value.CompareTo(a.Value);
                return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
            });
            double remaining = target;
            foreach (KeyValuePair<string, double> s in order)
            {
                if (remaining <= 0) break;
                long held;
                if (inventory == null || !inventory.TryGetValue(s.Key, out held) || held <= 0) continue;
                long keep = Math.Min(held, (long)Math.Ceiling(remaining / s.Value));
                remaining -= keep * s.Value;
                long prior;
                keeps.TryGetValue((nodeId, s.Key), out prior);
                if (keep > prior) keeps[(nodeId, s.Key)] = keep;
            }
        }

        /// <summary>Units toward <paramref name="itemKey"/> held at <paramref name="node"/>: the
        /// item's own count, or for a metal key the metal-equivalent of every item that refines
        /// to it there (0 before <see cref="WorldModel.MetalYields"/> is built).</summary>
        public static long HaveAt(SpatialNode node, string itemKey, WorldModel world)
        {
            if (node == null || string.IsNullOrEmpty(itemKey)) return 0;
            if (MetalYieldTable.IsMetalKey(itemKey))
            {
                if (world == null || world.MetalYields == null) return 0;
                return (long)Math.Floor(world.MetalYields.HeldEquivalent(node, MetalYieldTable.IngotOf(itemKey), node.Inventory));
            }
            long have;
            node.Inventory.TryGetValue(itemKey, out have);
            return have;
        }

        /// <summary>Units of <paramref name="itemKey"/> the owner's Stock orders keep back at
        /// <paramref name="node"/>.</summary>
        public static long Keep(SpatialNode node, string itemKey, WorldModel world)
        {
            if (node == null || world == null) return 0;
            return world.StockOrderKeep(node.OwnerFactionTag, node.Id, itemKey);
        }

        /// <summary>Posts the gap for every entry in <paramref name="targets"/> and returns how many
        /// (node, item) pairs asked for anything. A node holding its target asks for nothing.
        /// <paramref name="itemRowsByNodeKind"/> is the faction's <c>Item:</c> rows keyed
        /// <c>nodeId|kind</c>: a row already asking for at least the target is left as its poster
        /// wrote it.</summary>
        public static int PostDemands(string factionTag, Dictionary<(string NodeId, string ItemKey), long> targets,
                                      IProductionExecutionContext ctx, DateTime expiresUtc,
                                      IDictionary<string, DemandEntry> itemRowsByNodeKind)
        {
            if (targets == null || ctx == null) return 0;
            int posted = 0;
            foreach (KeyValuePair<(string NodeId, string ItemKey), long> t in targets)
            {
                string nodeId = t.Key.NodeId, itemKey = t.Key.ItemKey;
                long target = t.Value;
                long gap = target - ctx.GetNodeInventory(nodeId, itemKey);
                if (gap <= 0) continue;

                ctx.PostDemand(DemandEntry.ForNeed(factionTag, itemKey, nodeId, expiresUtc, gap, DemandClass.StoreStock));
                string itemKind = DemandRegister.ItemKind(itemKey);
                DemandEntry prior;
                bool covered = itemRowsByNodeKind != null
                               && itemRowsByNodeKind.TryGetValue(nodeId + "|" + itemKind, out prior)
                               && prior.Quantity >= target;
                if (!covered)
                    ctx.PostDemand(new DemandEntry
                    {
                        FactionTag = factionTag,
                        Kind       = itemKind,
                        NodeId     = nodeId,
                        ExpiresUtc = expiresUtc,
                        Quantity   = target,
                        Class      = DemandClass.StoreStock,
                    });
                posted++;
            }
            return posted;
        }

        /// <summary>Posts each metal order's gap as one demand row per candidate item. The gap is
        /// the target less the metal-equivalent held; each candidate's row asks for the whole gap
        /// in its own units (<c>gap / yield</c>), so whichever source is filled closes it. That is
        /// why the matchers fill one sibling at a time (<see cref="MetalOrders"/>). Where one item
        /// is a candidate of two orders at a node, the larger row is posted. An item a plain Stock
        /// order names at the node is left to that order. Returns the rows' (node, item) count.</summary>
        public static int PostMetalDemands(string factionTag, Dictionary<(string NodeId, string ItemKey), long> metalTargets,
            Dictionary<(string NodeId, string ItemKey), long> plainTargets, WorldModel world,
            IProductionExecutionContext ctx, DateTime expiresUtc, IDictionary<string, DemandEntry> itemRowsByNodeKind)
        {
            if (metalTargets == null || ctx == null || world == null || world.MetalYields == null) return 0;
            var need = new Dictionary<(string NodeId, string ItemKey), long>();
            var gross = new Dictionary<(string NodeId, string ItemKey), long>();
            foreach (KeyValuePair<(string NodeId, string ItemKey), long> t in metalTargets)
            {
                SpatialNode node;
                if (!world.Graph.Nodes.TryGetValue(t.Key.NodeId, out node) || node == null) continue;
                Dictionary<string, double> sources = world.MetalYields.SourcesOf(node, MetalYieldTable.IngotOf(t.Key.ItemKey));
                var held = new Dictionary<string, long>(StringComparer.Ordinal);
                double heldEq = 0;
                foreach (KeyValuePair<string, double> s in sources)
                {
                    long units = ctx.GetNodeInventory(t.Key.NodeId, s.Key);
                    held[s.Key] = units;
                    if (units > 0) heldEq += units * s.Value;
                }
                double gap = t.Value - heldEq;
                if (gap <= 0) continue;
                foreach (KeyValuePair<string, double> s in sources)
                {
                    var key = (t.Key.NodeId, s.Key);
                    if (plainTargets != null && plainTargets.ContainsKey(key)) continue;
                    long units = (long)Math.Ceiling(gap / s.Value);
                    long prior;
                    if (!need.TryGetValue(key, out prior) || units > prior)
                    {
                        need[key] = units;
                        gross[key] = held[s.Key] + units;
                    }
                }
            }

            foreach (KeyValuePair<(string NodeId, string ItemKey), long> n in need)
            {
                string nodeId = n.Key.NodeId, itemKey = n.Key.ItemKey;
                ctx.PostDemand(DemandEntry.ForNeed(factionTag, itemKey, nodeId, expiresUtc, n.Value, DemandClass.StoreStock));
                long target = gross[n.Key];
                string itemKind = DemandRegister.ItemKind(itemKey);
                DemandEntry prior;
                bool covered = itemRowsByNodeKind != null
                               && itemRowsByNodeKind.TryGetValue(nodeId + "|" + itemKind, out prior)
                               && prior.Quantity >= target;
                if (!covered)
                    ctx.PostDemand(new DemandEntry
                    {
                        FactionTag = factionTag,
                        Kind       = itemKind,
                        NodeId     = nodeId,
                        ExpiresUtc = expiresUtc,
                        Quantity   = target,
                        Class      = DemandClass.StoreStock,
                    });
            }
            return need.Count;
        }
    }
}
