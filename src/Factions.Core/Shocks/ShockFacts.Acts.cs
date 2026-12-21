using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>What the acts read (docs/world-shocks.md, Acts): which backwater nodes a secession hands to
    /// UNKN, which node a defector takes to which weaker neighbour, and which stations mutiny to whom.</summary>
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

        /// <summary>
        /// The faction a mass mutiny goes to: the first of <see cref="FactionTuning.ResurgentTags"/> that is
        /// awake, not a player faction and below full strength (<see cref="Resurgence.BeatDown"/> above 0).
        /// Null when none.
        /// </summary>
        public string MutinyClaimant()
        {
            if (Tuning == null || Tuning.ResurgentTags == null) return null;
            foreach (string r in Tuning.ResurgentTags)
                foreach (string tag in _roster)
                    if (string.Equals(tag, r, StringComparison.OrdinalIgnoreCase)
                        && !IsPlayer(tag) && !IsDormant(tag) && Resurgence.BeatDown(Nodes(tag), Tuning) > 0) return tag;
            return null;
        }

        /// <summary>
        /// <paramref name="tag"/>'s stations that may join a mass mutiny: <see cref="Resurgence.MayTurn"/> to
        /// <see cref="MutinyClaimant"/>, no Guard squadron standing on them, not a capital. Garrisoned
        /// stations first, then the lowest hold, then by id. Empty with no claimant.
        /// </summary>
        public List<SpatialNode> MutinyNodes(string tag)
        {
            if (_mutiny == null) BuildMutiny();
            List<SpatialNode> list;
            return tag != null && _mutiny.TryGetValue(tag, out list) ? list : new List<SpatialNode>();
        }

        private Dictionary<string, List<SpatialNode>> _mutiny;

        private void BuildMutiny()
        {
            _mutiny = new Dictionary<string, List<SpatialNode>>(StringComparer.Ordinal);
            string to = MutinyClaimant();
            if (to == null || World == null || World.Graph == null) return;
            var roster = new List<FactionState>();
            foreach (string t in _roster) roster.Add(_byTag[t]);
            MutinyWatch watch = MutinyWatch.Build(roster, World, Tuning, Now, to);
            foreach (SpatialNode n in World.Graph.Nodes.Values)
            {
                if (n == null || !Resurgence.MayTurn(n, to, roster, World, Tuning, Now)) continue;
                if (watch.Guarded.Contains(n.Id) || IsCapital(n)) continue;
                List<SpatialNode> list;
                if (!_mutiny.TryGetValue(n.OwnerFactionTag, out list)) _mutiny[n.OwnerFactionTag] = list = new List<SpatialNode>();
                list.Add(n);
            }
            foreach (List<SpatialNode> list in _mutiny.Values)
            {
                var armed = new HashSet<string>(StringComparer.Ordinal);
                foreach (SpatialNode n in list) if (Garrison(new[] { n }).Hulls > 0) armed.Add(n.Id);
                list.Sort((a, b) =>
                {
                    int c = armed.Contains(b.Id).CompareTo(armed.Contains(a.Id));
                    if (c == 0) c = a.HoldStrength.CompareTo(b.HoldStrength);
                    return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
                });
            }
        }

        /// <summary>The combat hulls parked on <paramref name="nodes"/>, their firepower, and the magazines
        /// in store there that those hulls fire.</summary>
        public ShockGarrison Garrison(IEnumerable<SpatialNode> nodes)
        {
            var g = new ShockGarrison();
            IPrefabCatalogue cat = World != null ? World.PrefabCatalogue : null;
            var munitions = cat as IMunitionPrefabCatalogue;
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpatialNode n in nodes)
                foreach (KeyValuePair<string, int> kv in n.ShipStock)
                {
                    if (kv.Value <= 0 || string.IsNullOrEmpty(kv.Key) || (cat != null && !ShipPool.IsCombatSuitable(cat, kv.Key))) continue;
                    g.Hulls += kv.Value;
                    if (cat != null) g.Dps += kv.Value * ShipPool.TotalDps(cat.WeaponBands(kv.Key));
                    IReadOnlyList<MunitionSlot> slots = munitions != null ? munitions.MunitionSlots(kv.Key) : null;
                    if (slots == null) continue;
                    foreach (MunitionSlot s in slots) if (!string.IsNullOrEmpty(s.MagazineKey)) keys.Add(s.MagazineKey);
                }
            foreach (SpatialNode n in nodes)
                foreach (string key in keys)
                {
                    long have;
                    if (n.Inventory.TryGetValue(key, out have) && have > 0) g.Magazines += have;
                }
            return g;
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

    /// <summary>What a set of stations brings along when it changes sides.</summary>
    public struct ShockGarrison
    {
        public int Hulls;
        public double Dps;
        public long Magazines;
    }
}
