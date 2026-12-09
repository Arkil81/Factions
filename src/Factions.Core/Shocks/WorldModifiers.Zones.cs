using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Zone reads (docs/world-shocks.md, Natural). A node's zone is matched against a node-to-zone set
    /// the engine builds once per beat (<see cref="SetNodeZones"/>) and only while some entry names a
    /// zone, so a seam pays one dictionary lookup per node and nothing at all with no zone shock live.
    /// </summary>
    public sealed partial class WorldModifiers
    {
        /// <summary>Node id to zone name, for the nodes inside a zone some entry of the table names. Null
        /// when none does.</summary>
        private Dictionary<string, string> _nodeZones;

        /// <summary>True when the table holds any entry on <paramref name="channel"/> and reads are live.</summary>
        public bool Has(ShockChannel channel)
        {
            if (!_live) return false;
            foreach (KeyValuePair<Key, double> kv in _table)
                if (kv.Key.Channel == channel) return true;
            return false;
        }

        /// <summary>The zone names any entry of the table names, armed or not, in ordinal order. Empty when
        /// none does.</summary>
        public List<string> ZonesNamed()
        {
            var zones = new List<string>();
            foreach (KeyValuePair<Key, double> kv in _table)
                if (kv.Key.Scope.Kind == ShockScopeKind.Zone && kv.Key.Scope.A != null && !zones.Contains(kv.Key.Scope.A))
                    zones.Add(kv.Key.Scope.A);
            zones.Sort(StringComparer.Ordinal);
            return zones;
        }

        /// <summary>Replaces the node-to-zone set; null clears it.</summary>
        public void SetNodeZones(Dictionary<string, string> nodeZones)
        {
            if (_frozen) return;
            _nodeZones = nodeZones != null && nodeZones.Count > 0 ? nodeZones : null;
        }

        /// <summary>True when a node-to-zone set is held.</summary>
        public bool HasNodeZones { get { return _nodeZones != null; } }

        /// <summary>The zone <paramref name="nodeId"/> was matched to on the last beat, or null when it is in
        /// no zone a live entry names.</summary>
        public string ZoneOfNode(string nodeId)
        {
            string z;
            return nodeId != null && _nodeZones != null && _nodeZones.TryGetValue(nodeId, out z) ? z : null;
        }

        /// <summary>
        /// The value in force for <paramref name="channel"/> at <paramref name="n"/>: the values at its
        /// owner's faction scope, its body and its zone, stacked as <see cref="Combined"/> stacks them and
        /// clamped to the channel's band. <see cref="ShockChannels.Identity"/> when nothing applies.
        /// </summary>
        public double AtNode(ShockChannel channel, SpatialNode n)
        {
            double id = ShockChannels.Identity(channel);
            if (!_live || n == null) return id;
            bool additive = ShockChannels.IsAdditive(channel);
            double v = id, x;
            int hits = 0;
            if (n.OwnerFactionTag != null && _table.TryGetValue(new Key(channel, ShockScope.Faction(n.OwnerFactionTag)), out x))
            { v = additive ? v + x : v * x; hits++; }
            if (n.PlanetId != null && _table.TryGetValue(new Key(channel, ShockScope.Body(n.PlanetId)), out x))
            { v = additive ? v + x : v * x; hits++; }
            string z = ZoneOfNode(n.Id);
            if (z != null && _table.TryGetValue(new Key(channel, ShockScope.Zone(z)), out x))
            { v = additive ? v + x : v * x; hits++; }
            return hits == 0 ? id : ShockChannels.Clamp(channel, v);
        }
    }
}
