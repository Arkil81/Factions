using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>What the political shocks read (docs/world-shocks.md, Political): each faction's
    /// backwater, as <see cref="Resurgence.IsMutinyCandidate"/> defines it.</summary>
    public sealed partial class ShockFacts
    {
        private Dictionary<string, List<SpatialNode>> _backwater;

        /// <summary>The stagnation index the facts were built with; null when none.</summary>
        public StagnationIndex Index { get { return _index; } }

        /// <summary>
        /// <paramref name="tag"/>'s backwater nodes, ordinal by id: owned nodes that could mutiny to a
        /// claimant other than their owner (<see cref="Resurgence.IsMutinyCandidate"/> read with UNKN as
        /// the claimant, so every faction's patrols count). Undefended, unpatrolled, no player near, not
        /// scan-backed, not recently taken, not in a domain any faction holds. Built for the whole roster
        /// on first use, one pass over the nodes.
        /// </summary>
        public List<SpatialNode> Backwater(string tag)
        {
            if (_backwater == null) BuildBackwater();
            List<SpatialNode> list;
            return tag != null && _backwater.TryGetValue(tag, out list) ? list : new List<SpatialNode>();
        }

        private void BuildBackwater()
        {
            _backwater = new Dictionary<string, List<SpatialNode>>(StringComparer.Ordinal);
            if (World == null || World.Graph == null || Tuning == null) return;
            var roster = new List<FactionState>();
            foreach (string t in _roster) roster.Add(_byTag[t]);
            MutinyWatch watch = MutinyWatch.Build(roster, World, Tuning, Now, NeutralFaction.Tag);
            var ids = new List<string>(World.Graph.Nodes.Keys);
            ids.Sort(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                SpatialNode n = World.Graph.Nodes[id];
                if (n == null || n.OwnerFactionTag == null || !_byTag.ContainsKey(n.OwnerFactionTag)) continue;
                if (!Resurgence.IsMutinyCandidate(n, NeutralFaction.Tag, roster, World, Tuning, Now, watch)) continue;
                List<SpatialNode> list;
                if (!_backwater.TryGetValue(n.OwnerFactionTag, out list))
                {
                    list = new List<SpatialNode>();
                    _backwater[n.OwnerFactionTag] = list;
                }
                list.Add(n);
            }
        }
    }
}
