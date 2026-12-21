using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// What a staged Operations cycle (Slice 3) must still find true when it commits — the Operations
    /// counterpart to <see cref="ProductionCycleCommitGuard"/>, narrowed to the inputs whose change
    /// makes the cycle's plan wrong rather than merely a few frames old. Never mutates the world.
    /// <see cref="CapturedUtc"/> is the cycle's frozen semantic time; staged TTL and elapsed-time
    /// calculations must use it, never a later wall-clock read.
    ///
    /// <para><b>Held exactly</b> (<see cref="IsStillValid"/>): the faction's tag and dormancy; the set
    /// of nodes it owns, and each one's owner, position, zone, planet and capabilities; its standing
    /// orders in rank order. These change on a capture, a lifecycle event or a player's edit — rarely,
    /// and each changes what the plan is for.</para>
    ///
    /// <para><b>Not held.</b> Node inventories and ship stock, demand rows, the faction's pending
    /// fleets, its external haul claims and the pending demand-history credits all change on other
    /// actors' cadences: every arrival, every production pass, every re-post of a row. A cycle spans
    /// many frames, so a guard that held them exactly failed whenever any of them moved while the
    /// cycle ran; the cycle restarted from the top, the restarted cycle took as long, and once one
    /// faction's cycle outlasted the interval between such changes it never committed and the sweep
    /// stalled on it (FAC-714). <see cref="OperationsStagedWorldEffects.TryCommit"/> publishes each
    /// step's change rather than the values the cycle left, so another actor's write survives the
    /// commit, and drops only the steps whose effects no longer fit: a draw the stock no longer
    /// covers, a hull no longer drawable, a fleet id now taken, or a fleet landing on a (node, item)
    /// pair claimed since capture (<see cref="CollectAddedClaimPairs"/>).</para>
    ///
    /// <para>Deliberately does <b>not</b> guard <see cref="InvestmentRequest"/>s: Operations only ever
    /// writes investments (<see cref="ShipPool.MaybePostLocalShipyardInvestment"/>'s local-Shipyard
    /// trigger), it never reads them for a matching/dispatch decision. Nor tuning or catalogue
    /// (<see cref="IPrefabCatalogue"/>/<see cref="IItemVolumeCatalogue"/>/<see cref="IItemMassCatalogue"/>/
    /// <see cref="IPlanetCatalogue"/>) inputs — an accepted gap shared with the Production precedent;
    /// these change only on a plugin config reload.</para>
    /// </summary>
    public sealed class OperationsCycleCommitGuard
    {
        private readonly string _factionTag;
        private readonly DateTime _dormantUntilUtc;
        private readonly List<NodeSnapshot> _ownedNodes;
        // Every (delivery node, item) pair the faction's fleets and external claims held at capture.
        private HashSet<(string NodeId, string ItemKey)> _claimedPairs;
        // One fingerprint of the whole standing-order list, in rank order. Player-supplied config
        // only -- NextScanUtc is a manager-owned cursor written directly by ScanStandingMineOrder,
        // not staged, so it's deliberately excluded (see that method's doc comment). This is what
        // detects "player changed, re-ranked, paused or removed a standing order while a cycle was
        // mid-flight" and invalidates the stale cycle. A single ordered string rather than a
        // per-order dictionary because RANK now decides which order wins a contested deposit, so a
        // pure reordering with identical contents is a real change the guard must catch.
        private readonly string _standingOrders;

        private OperationsCycleCommitGuard(
            FactionState state,
            DateTime capturedUtc,
            List<NodeSnapshot> ownedNodes,
            HashSet<(string NodeId, string ItemKey)> claimedPairs,
            string standingOrders)
        {
            _factionTag = state.Tag;
            _dormantUntilUtc = state.DormantUntilUtc;
            CapturedUtc = capturedUtc;
            _ownedNodes = ownedNodes;
            _claimedPairs = claimedPairs;
            _standingOrders = standingOrders;
        }

        public DateTime CapturedUtc { get; private set; }

        public static OperationsCycleCommitGuard Capture(FactionState state, WorldModel world)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (string.IsNullOrEmpty(state.Tag)) throw new ArgumentException("Faction tag is required.", nameof(state));
            if (world == null) throw new ArgumentNullException(nameof(world));

            var nodes = new List<NodeSnapshot>();
            foreach (SpatialNode node in world.Graph.OwnedBy(state.Tag))
                nodes.Add(new NodeSnapshot(node));
            nodes.Sort(NodeSnapshot.CompareById);

            var claims = new HashSet<(string NodeId, string ItemKey)>();
            OperationsManager.IndexInFlightHaulPairs(state, claims);

            return new OperationsCycleCommitGuard(state, world.UtcNow, nodes, claims,
                StandingOrdersFingerprint(state));
        }

        /// <summary>
        /// Returns false when the faction's lifecycle, the nodes it owns (or any one's identity), or
        /// its standing orders changed since capture. The caller must discard and rebuild staged work
        /// rather than publishing a plan made for a different faction footprint.
        /// </summary>
        public bool IsStillValid(FactionState state, WorldModel world)
        {
            if (state == null || world == null) return false;
            if (!StringEquals(_factionTag, state.Tag) || _dormantUntilUtc != state.DormantUntilUtc) return false;

            var currentNodes = new List<NodeSnapshot>();
            foreach (SpatialNode node in world.Graph.OwnedBy(_factionTag))
                currentNodes.Add(new NodeSnapshot(node));
            currentNodes.Sort(NodeSnapshot.CompareById);
            if (currentNodes.Count != _ownedNodes.Count) return false;
            for (int i = 0; i < currentNodes.Count; i++)
                if (!_ownedNodes[i].Equals(currentNodes[i])) return false;

            if (!StringEquals(StandingOrdersFingerprint(state), _standingOrders)) return false;

            return true;
        }

        /// <summary>Replaces the claim baseline with a copy of <paramref name="inFlight"/>: the
        /// in-flight index the cycle matches against, built after capture. Until this is called the
        /// baseline is the index as it stood at capture.</summary>
        public void SetClaimBaseline(HashSet<(string NodeId, string ItemKey)> inFlight)
        {
            if (inFlight != null) _claimedPairs = new HashSet<(string NodeId, string ItemKey)>(inFlight);
        }

        /// <summary>The (delivery node, item) pairs claimed now that were not in the baseline (the
        /// cycle's in-flight index; see <see cref="SetClaimBaseline"/>), by any pending fleet or
        /// external haul claim. Built by the same index the cycle's own
        /// in-flight set is (<c>OperationsManager.IndexInFlightHaulPairs</c>), so a pair in here is one
        /// the cycle would have treated as already served had it seen the claim. Compared by pair, not
        /// by fleet: a fleet added on a pair already claimed at capture changes nothing the cycle
        /// decided, and a fleet without an id is seen like any other.</summary>
        public void CollectAddedClaimPairs(FactionState state, HashSet<(string NodeId, string ItemKey)> into)
        {
            if (state == null || into == null) return;
            var now = new HashSet<(string NodeId, string ItemKey)>();
            OperationsManager.IndexInFlightHaulPairs(state, now);
            foreach (var pair in now)
                if (!_claimedPairs.Contains(pair)) into.Add(pair);
        }

        /// <summary>Stable string fingerprint of a faction's standing orders IN RANK ORDER, covering
        /// only player-supplied config -- what detects "the player changed the list while a cycle was
        /// mid-flight." Deliberately excludes <see cref="StandingOrder.NextScanUtc"/> and
        /// <see cref="StandingOrder.LastScanLogSignature"/>, both manager-owned cursors, same
        /// reasoning as <see cref="SpatialNode.LastMinedUtc"/>/<see cref="SpatialNode.MineCooldownUntilUtc"/>
        /// not needing guard coverage. Mine is the only kind left on this list: fleet composition is
        /// kept by rosters, which this guard does not cover.</summary>
        private static string StandingOrdersFingerprint(FactionState state)
        {
            var sb = new System.Text.StringBuilder();
            foreach (StandingOrder order in state.StandingOrdersByRank())
            {
                if (sb.Length > 0) sb.Append('|');
                sb.Append(order.Id).Append(':').Append(order.Kind)
                  .Append(':').Append(order.Priority.ToString(System.Globalization.CultureInfo.InvariantCulture))
                  .Append(':').Append(order.Paused ? '1' : '0')
                  .Append(':').Append(order.HubNodeId)
                  .Append(':').Append(order.PeriodSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                if (order.OreWeights != null && order.OreWeights.Count > 0)
                {
                    var keys = new List<string>(order.OreWeights.Keys);
                    keys.Sort(StringComparer.Ordinal);
                    foreach (string k in keys)
                        sb.Append(';').Append(k).Append('=')
                          .Append(order.OreWeights[k].ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            return sb.ToString();
        }

        private static bool StringEquals(string a, string b)
        {
            return string.Equals(a, b, StringComparison.Ordinal);
        }

        /// <summary>A node's identity as the plan saw it: who owns it, where it is, and what it can
        /// do. Its stock, ship stock, build queue and demand history are not part of it -- see the
        /// class summary.</summary>
        private sealed class NodeSnapshot
        {
            internal readonly string Id;
            private readonly string _owner;
            private readonly Vec3 _position;
            private readonly NodeZone _zone;
            private readonly string _planetId;
            private readonly List<KeyValuePair<NodeCapabilityKind, int>> _capabilities;

            public NodeSnapshot(SpatialNode node)
            {
                Id = node.Id;
                _owner = node.OwnerFactionTag;
                _position = node.Position;
                _zone = node.Zone;
                _planetId = node.PlanetId;
                _capabilities = new List<KeyValuePair<NodeCapabilityKind, int>>(node.Capabilities);
                _capabilities.Sort((a, b) => ((int)a.Key).CompareTo((int)b.Key));
            }

            public static int CompareById(NodeSnapshot a, NodeSnapshot b)
            {
                return StringComparer.Ordinal.Compare(a.Id, b.Id);
            }

            public bool Equals(NodeSnapshot other)
            {
                if (other == null
                    || !StringEquals(Id, other.Id)
                    || !StringEquals(_owner, other._owner)
                    || _position.X != other._position.X || _position.Y != other._position.Y || _position.Z != other._position.Z
                    || _zone != other._zone
                    || !StringEquals(_planetId, other._planetId)
                    || _capabilities.Count != other._capabilities.Count)
                    return false;
                for (int i = 0; i < _capabilities.Count; i++)
                    if (_capabilities[i].Key != other._capabilities[i].Key || _capabilities[i].Value != other._capabilities[i].Value)
                        return false;
                return true;
            }
        }
    }
}
