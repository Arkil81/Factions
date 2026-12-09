using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>What the natural shocks read (docs/world-shocks.md, Natural): activity per zone, and where
    /// the farms are. Built on first ask and kept for the beat, so a precondition and its planner read one
    /// answer.</summary>
    public sealed partial class ShockFacts
    {
        /// <summary>One zone's activity.</summary>
        public sealed class ZoneActivity
        {
            /// <summary><see cref="ShockZones.Open"/> or a body id.</summary>
            public string Zone;
            /// <summary>Every node in the zone, owned or not.</summary>
            public int Nodes;
            /// <summary>Nodes in the zone a roster faction owns.</summary>
            public int Owned;
            /// <summary>Owned nodes in the zone with ore ground.</summary>
            public int OreNodes;
            /// <summary>Convoys in flight whose current leg starts or ends in the zone.</summary>
            public int Convoys;
            /// <summary>Mine trips in flight working a deposit in the zone.</summary>
            public int MineTrips;

            /// <summary>What a storm there would touch: owned nodes, convoys and Mine trips.</summary>
            public int Activity { get { return Owned + Convoys + MineTrips; } }
        }

        /// <summary>A scope a blight could fall on: one body's farms, or one crop wherever it grows.</summary>
        public sealed class FarmScope
        {
            /// <summary>The body id, or the crop's item key.</summary>
            public string Key;
            public bool IsBody;
            /// <summary>Farm nodes in the scope.</summary>
            public int Farms;
            /// <summary>Farm levels in the scope, a crop's share of a farm counted as one over the crops it grows.</summary>
            public double Weight;

            public ShockScope Scope { get { return IsBody ? ShockScope.Body(Key) : ShockScope.Item(Key); } }
        }

        private List<ZoneActivity> _zoneActivity;
        private List<FarmScope> _farmScopes;

        /// <summary>Activity per zone, busiest first (activity, then nodes, then the name's ordinal order).
        /// One pass over the nodes and one over the roster's fleets.</summary>
        public List<ZoneActivity> Zones()
        {
            if (_zoneActivity != null) return _zoneActivity;
            var byZone = new Dictionary<string, ZoneActivity>(StringComparer.Ordinal);
            if (World != null && World.Graph != null)
            {
                foreach (KeyValuePair<string, SpatialNode> kv in World.Graph.Nodes)
                {
                    SpatialNode n = kv.Value;
                    if (n == null) continue;
                    ZoneActivity z = ZoneEntry(byZone, ShockZones.Of(n));
                    z.Nodes++;
                    if (n.OwnerFactionTag == null || !_byTag.ContainsKey(n.OwnerFactionTag)) continue;
                    z.Owned++;
                    if (Tuning != null && IsOreGround(n, Tuning)) z.OreNodes++;
                }
                foreach (string tag in _roster)
                {
                    FactionState st = _byTag[tag];
                    if (st.PendingFleets == null) continue;
                    foreach (PendingFleetAction f in st.PendingFleets)
                    {
                        if (f.Resolved || f.Intercepted) continue;
                        if (f.Kind == ActionKind.Mine)
                        {
                            string zone = ZoneOfNodeId(OperationsManager.MineDepositOf(f));
                            if (zone != null) ZoneEntry(byZone, zone).MineTrips++;
                        }
                        else if (FleetTrespass.CatchOf(f) == FleetTrespass.CatchKind.Convoy)
                        {
                            string from = ZoneOfNodeId(f.OriginNodeId), to = ZoneOfNodeId(f.TargetNodeId);
                            if (from != null) ZoneEntry(byZone, from).Convoys++;
                            if (to != null && to != from) ZoneEntry(byZone, to).Convoys++;
                        }
                    }
                }
            }
            var list = new List<ZoneActivity>(byZone.Values);
            list.Sort((a, b) =>
            {
                if (a.Activity != b.Activity) return b.Activity.CompareTo(a.Activity);
                if (a.Nodes != b.Nodes) return b.Nodes.CompareTo(a.Nodes);
                return string.CompareOrdinal(a.Zone, b.Zone);
            });
            _zoneActivity = list;
            return list;
        }

        /// <summary>The busiest zone; null on an empty world.</summary>
        public ZoneActivity BusiestZone()
        {
            List<ZoneActivity> zones = Zones();
            return zones.Count > 0 ? zones[0] : null;
        }

        /// <summary>
        /// Every scope a blight could fall on, largest first: each body holding a farm the roster owns, and
        /// each crop such a farm grows (native to its body, or seeded from its stock; a player faction's farm
        /// grows only what it holds seed for, as <see cref="FarmCrops.Grows"/> rules). A farm growing nothing
        /// counts for neither. Ordered by weight, then farms, a body before a crop, then the key's ordinal order.
        /// </summary>
        public List<FarmScope> FarmScopes()
        {
            if (_farmScopes != null) return _farmScopes;
            var byKey = new Dictionary<string, FarmScope>(StringComparer.Ordinal);
            if (World != null && World.Graph != null)
            {
                var ids = new List<string>(World.Graph.Nodes.Keys);
                ids.Sort(StringComparer.Ordinal);
                foreach (string id in ids)
                {
                    SpatialNode n = World.Graph.Nodes[id];
                    int level;
                    if (n == null || n.OwnerFactionTag == null || !_byTag.ContainsKey(n.OwnerFactionTag)) continue;
                    if (!n.Capabilities.TryGetValue(NodeCapabilityKind.Farm, out level) || level < 1) continue;
                    List<string> crops = CropsAt(n, World.Planets, IsPlayer(n.OwnerFactionTag));
                    if (crops.Count == 0) continue;
                    if (!string.IsNullOrEmpty(n.PlanetId))
                    {
                        FarmScope b = FarmEntry(byKey, n.PlanetId, true);
                        b.Farms++;
                        b.Weight += level;
                    }
                    foreach (string crop in crops)
                    {
                        FarmScope c = FarmEntry(byKey, crop, false);
                        c.Farms++;
                        c.Weight += level / (double)crops.Count;
                    }
                }
            }
            var list = new List<FarmScope>(byKey.Values);
            list.Sort((a, b) =>
            {
                if (a.Weight != b.Weight) return b.Weight.CompareTo(a.Weight);
                if (a.Farms != b.Farms) return b.Farms.CompareTo(a.Farms);
                if (a.IsBody != b.IsBody) return a.IsBody ? -1 : 1;
                return string.CompareOrdinal(a.Key, b.Key);
            });
            _farmScopes = list;
            return list;
        }

        /// <summary>The crops a farm at <paramref name="n"/> grows, in ordinal order: those native to its body
        /// (unless <paramref name="seedsOnly"/>) and those whose seed (<c>Seed:&lt;crop&gt;</c>) it holds. The
        /// crop's name is its item key.</summary>
        public static List<string> CropsAt(SpatialNode n, IPlanetCatalogue planets, bool seedsOnly)
        {
            var crops = new List<string>();
            if (n == null) return crops;
            if (!seedsOnly)
            {
                string[] native = FarmCrops.NativeAt(n, planets);
                if (native != null)
                    foreach (string c in native)
                        if (!string.IsNullOrEmpty(c) && !crops.Contains(c)) crops.Add(c);
            }
            foreach (KeyValuePair<string, long> kv in n.Inventory)
            {
                if (kv.Value <= 0 || kv.Key == null || !kv.Key.StartsWith(InventoryKeyMapper.SeedPrefix, StringComparison.Ordinal)) continue;
                string crop = kv.Key.Substring(InventoryKeyMapper.SeedPrefix.Length);
                if (crop.Length > 0 && !crops.Contains(crop)) crops.Add(crop);
            }
            crops.Sort(StringComparer.Ordinal);
            return crops;
        }

        private string ZoneOfNodeId(string id)
        {
            SpatialNode n;
            return id != null && World != null && World.Graph != null && World.Graph.Nodes.TryGetValue(id, out n) ? ShockZones.Of(n) : null;
        }

        private static ZoneActivity ZoneEntry(Dictionary<string, ZoneActivity> byZone, string zone)
        {
            ZoneActivity z;
            if (!byZone.TryGetValue(zone, out z)) { z = new ZoneActivity { Zone = zone }; byZone[zone] = z; }
            return z;
        }

        private static FarmScope FarmEntry(Dictionary<string, FarmScope> byKey, string key, bool isBody)
        {
            string k = (isBody ? "b|" : "c|") + key;
            FarmScope s;
            if (!byKey.TryGetValue(k, out s)) { s = new FarmScope { Key = key, IsBody = isBody }; byKey[k] = s; }
            return s;
        }
    }
}
