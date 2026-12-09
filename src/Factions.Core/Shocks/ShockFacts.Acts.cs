using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>What the acts read (docs/world-shocks.md, Acts): which backwater nodes a secession hands to
    /// UNKN, and which node a defector takes to which weaker neighbour.</summary>
    public sealed partial class ShockFacts
    {
        private NodeStages _stages;

        /// <summary>True when <paramref name="n"/> is its owner's capital (<see cref="NodeStage.Capital"/>):
        /// never handed over by an act.</summary>
        public bool IsCapital(SpatialNode n)
        {
            if (n == null || World == null || World.Graph == null) return false;
            if (_stages == null) _stages = NodeStages.Build(World.Graph, Tuning);
            return _stages.Of(n) == NodeStage.Capital;
        }

        /// <summary>How many nodes an act may take from <paramref name="tag"/> without leaving it at or below
        /// <see cref="FactionTuning.ShockMinNodes"/>; 0 when none.</summary>
        public int NodesAboveFloor(string tag)
        {
            int floor = Tuning != null ? Math.Max(0, Tuning.ShockMinNodes) : 3;
            return Math.Max(0, Nodes(tag) - floor);
        }

        /// <summary><paramref name="tag"/>'s backwater nodes an act may hand over: not a capital, the lowest
        /// hold first, then by id.</summary>
        public List<SpatialNode> ActNodes(string tag)
        {
            var list = new List<SpatialNode>();
            foreach (SpatialNode n in Backwater(tag)) if (!IsCapital(n)) list.Add(n);
            list.Sort((a, b) =>
            {
                int c = a.HoldStrength.CompareTo(b.HoldStrength);
                return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
            });
            return list;
        }

        /// <summary>
        /// The weaker neighbour a defection from <paramref name="tag"/> goes to: a faction sharing a graph edge
        /// with it (<see cref="Borders(string)"/>) that may be named as a further party
        /// (<see cref="IsPartner"/>: an awake NPC, never a player, never implacable) and is weaker by
        /// <see cref="Dominance"/>. One that touches one of <paramref name="tag"/>'s act nodes first, then the
        /// weakest, then by tag. Null when none.
        /// </summary>
        public string DefectorRecipient(string tag)
        {
            List<SpatialNode> nodes = ActNodes(tag);
            string best = null;
            bool bestTouches = false;
            double bestDom = 0;
            foreach (string b in Borders(tag))
            {
                if (b == tag || !IsPartner(b) || Dominance(b) >= Dominance(tag)) continue;
                bool touches = TouchesAny(nodes, b);
                double dom = Dominance(b);
                if (best == null || (touches && !bestTouches) || (touches == bestTouches && dom < bestDom))
                {
                    best = b;
                    bestTouches = touches;
                    bestDom = dom;
                }
            }
            return best;
        }

        /// <summary>The node a defection from <paramref name="tag"/> to <paramref name="recipient"/> takes: the
        /// first act node with an edge to the recipient's ground, else the first act node. Null when none.</summary>
        public SpatialNode DefectorNode(string tag, string recipient)
        {
            List<SpatialNode> nodes = ActNodes(tag);
            foreach (SpatialNode n in nodes) if (Touches(n, recipient)) return n;
            return nodes.Count > 0 ? nodes[0] : null;
        }

        private bool TouchesAny(List<SpatialNode> nodes, string other)
        {
            foreach (SpatialNode n in nodes) if (Touches(n, other)) return true;
            return false;
        }

        private bool Touches(SpatialNode n, string other)
        {
            if (n == null || other == null || World == null || World.Graph == null) return false;
            foreach (string nb in n.Neighbors)
            {
                SpatialNode m;
                if (nb != null && World.Graph.Nodes.TryGetValue(nb, out m) && m != null
                    && string.Equals(m.OwnerFactionTag, other, StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }
}
