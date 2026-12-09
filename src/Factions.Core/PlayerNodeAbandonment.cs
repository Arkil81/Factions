using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>What abandoning one node would do, read before anything changes: the refusal when it
    /// cannot go, else what leaves with the faction and what stays on the node.</summary>
    public sealed class NodeAbandonPlan
    {
        /// <summary>Why the node cannot be abandoned; null when it can.</summary>
        public string Refusal;
        public SpatialNode Node;
        /// <summary>Whole hulls standing at the node (<see cref="SpatialNode.ShipStock"/>).</summary>
        public int Hulls;
        /// <summary><see cref="SpatialNode.DamagedHulls"/> entries.</summary>
        public int DamagedHulls;
        /// <summary>Nodes the faction holds besides this one.</summary>
        public int OtherNodes;
        /// <summary>Units of <see cref="SpatialNode.Inventory"/> and <see cref="SpatialNode.ReservedInventory"/>.</summary>
        public long StockUnits;
        /// <summary>Every stock key with its units, routable and earmarked together, largest first.</summary>
        public readonly List<KeyValuePair<string, long>> Stock = new List<KeyValuePair<string, long>>();
        /// <summary>Installed capabilities with their level, in enum order.</summary>
        public readonly List<KeyValuePair<NodeCapabilityKind, int>> Capabilities = new List<KeyValuePair<NodeCapabilityKind, int>>();
        /// <summary><see cref="SpatialNode.BuildQueue"/> entries.</summary>
        public int Builds;

        public bool Ok { get { return Refusal == null; } }
    }

    /// <summary>
    /// A player faction giving up a node it owns. Not a second way to abandon: the commit is
    /// <see cref="WorldModel.Withdraw(FactionState, string)"/>, the brain's own Withdraw, so the node
    /// goes to UNKN through <c>AbandonNode</c> exactly as the brain, the insolvency shed and decay
    /// hand one over — hulls flown off (<see cref="HullRelocation.Evacuate"/>), stock, capabilities
    /// and build queue left on it, <see cref="SpatialNode.AbandonedByTag"/> cleared so it is never
    /// bought back, and any raid on it reset. The host renames the station and logs the evacuations
    /// afterwards, as it does for the brain. Design: docs/economy-territory.md → Abandoning a node.
    ///
    /// <para><b>No siege refusal.</b> A player raid on the node is reset with the ownership, and the
    /// host's siege manager tells the raider the ground was given up (<c>SIEGE_ENDED ... why=abandoned</c>);
    /// an NPC contest window (<see cref="SpatialNode.ContestedUntilUtc"/>) survives the hand-over, so
    /// the derelict stays reserved for the besieger (<see cref="NeutralFaction.IsClaimableBy"/>).
    /// Abandoning under attack hands the attacker the node; it does not deny it to them.</para>
    /// </summary>
    public static class PlayerNodeAbandonment
    {
        /// <summary>Reads what abandoning <paramref name="nodeId"/> would do for
        /// <paramref name="owner"/>. Changes nothing.</summary>
        public static NodeAbandonPlan Plan(WorldModel world, FactionState owner, string nodeId)
        {
            var plan = new NodeAbandonPlan();
            if (world == null || owner == null) { plan.Refusal = "Factions is not ready."; return plan; }
            if (string.IsNullOrEmpty(nodeId)) { plan.Refusal = "Name the node to abandon."; return plan; }

            SpatialNode node = Find(world, nodeId);
            if (node == null) { plan.Refusal = "There is no node " + nodeId + "."; return plan; }
            if (!string.Equals(node.OwnerFactionTag, owner.Tag, StringComparison.Ordinal))
            {
                plan.Refusal = node.Id + " is not your faction's node.";
                return plan;
            }

            plan.Node = node;
            foreach (KeyValuePair<string, int> ship in node.ShipStock)
                if (ship.Value > 0) plan.Hulls += ship.Value;
            plan.DamagedHulls = node.DamagedHulls.Count;
            plan.Builds = node.BuildQueue.Count;

            var stock = new Dictionary<string, long>(StringComparer.Ordinal);
            Add(stock, node.Inventory);
            Add(stock, node.ReservedInventory);
            foreach (KeyValuePair<string, long> kv in stock)
            {
                plan.StockUnits += kv.Value;
                plan.Stock.Add(kv);
            }
            plan.Stock.Sort((a, b) =>
            {
                int byUnits = b.Value.CompareTo(a.Value);
                return byUnits != 0 ? byUnits : string.CompareOrdinal(a.Key, b.Key);
            });

            foreach (KeyValuePair<NodeCapabilityKind, int> cap in node.Capabilities)
                if (cap.Value > 0) plan.Capabilities.Add(cap);
            plan.Capabilities.Sort((a, b) => ((int)a.Key).CompareTo((int)b.Key));

            foreach (SpatialNode n in world.Graph.OwnedBy(owner.Tag))
                if (!ReferenceEquals(n, node)) plan.OtherNodes++;
            return plan;
        }

        /// <summary>Abandons <paramref name="nodeId"/> for <paramref name="owner"/> when
        /// <see cref="Plan"/> allows it, and returns that plan — what the node held the moment before.
        /// A refused plan changes nothing. The evacuations land in
        /// <see cref="WorldModel.ShipEvacuations"/> for the caller to drain.</summary>
        public static NodeAbandonPlan Commit(WorldModel world, FactionState owner, string nodeId)
        {
            NodeAbandonPlan plan = Plan(world, owner, nodeId);
            if (!plan.Ok) return plan;
            world.Withdraw(owner, plan.Node.Id);
            return plan;
        }

        /// <summary>The node by id, exactly or ignoring case: chat players type ids by hand.</summary>
        private static SpatialNode Find(WorldModel world, string nodeId)
        {
            SpatialNode node;
            if (world.Graph.Nodes.TryGetValue(nodeId, out node)) return node;
            foreach (SpatialNode n in world.Graph.Nodes.Values)
                if (string.Equals(n.Id, nodeId, StringComparison.OrdinalIgnoreCase)) return n;
            return null;
        }

        private static void Add(Dictionary<string, long> into, Dictionary<string, long> from)
        {
            foreach (KeyValuePair<string, long> kv in from)
            {
                if (kv.Value <= 0) continue;
                long have;
                into.TryGetValue(kv.Key, out have);
                into[kv.Key] = have + kv.Value;
            }
        }
    }
}
