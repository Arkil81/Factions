using System;
using System.Collections.Generic;
using System.Globalization;
using Factions.Core;

namespace Factions.Sim
{
    /// <summary>The values a staged Operations cycle's commit guard compared (v0.766.x,
    /// <see cref="OperationsCycleCommitGuard"/> before FAC-714), captured as one hash per named field so
    /// two captures can say which field differs first and which keys changed.
    ///
    /// <para>Keys come in the guard's own check order: dormancy, the owned-node set and each node's
    /// fields (in node id order, in the order the guard's node snapshot compares them), the faction's
    /// demand rows, its pending fleets, external claims, pending demand-history credits, standing orders.
    /// A row or fleet added or removed shows as the set key (<c>demands</c>, <c>fleets</c>), a changed
    /// one as its own field key.</para>
    ///
    /// <para>The v0.767.0 guard holds only dormancy, the owned-node identity (owner, position, zone,
    /// planet, capabilities) and standing orders: <see cref="IsStructural"/> names those keys.</para>
    /// <para>Provenance: FAC-714.</para></summary>
    internal sealed class OpsReadSet
    {
        private readonly List<string> _keys = new List<string>();
        private readonly Dictionary<string, ulong> _values = new Dictionary<string, ulong>(StringComparer.Ordinal);

        public int DemandRows { get; private set; }
        public int Fleets { get; private set; }
        public int Nodes { get; private set; }
        public IList<string> Keys { get { return _keys; } }

        private void Put(string key, ulong value)
        {
            if (_values.ContainsKey(key)) { _values[key] = value; return; }
            _keys.Add(key);
            _values[key] = value;
        }

        public static OpsReadSet Capture(FactionState state, WorldModel world)
        {
            var r = new OpsReadSet();
            r.Put("dormantUntil", Hash.Of(state.DormantUntilUtc));

            var nodes = new List<SpatialNode>(world.Graph.OwnedBy(state.Tag));
            nodes.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            r.Nodes = nodes.Count;
            var set = new Hash();
            foreach (SpatialNode n in nodes) set.Add(n.Id);
            r.Put("nodes", set.Value);
            foreach (SpatialNode n in nodes)
            {
                string p = "node:" + n.Id + ".";
                r.Put(p + "owner", Hash.Of(n.OwnerFactionTag));
                r.Put(p + "position", new Hash().Add(n.Position.X).Add(n.Position.Y).Add(n.Position.Z).Value);
                r.Put(p + "zone", Hash.Of((long)n.Zone));
                r.Put(p + "planet", Hash.Of(n.PlanetId));
                r.Put(p + "inventory", Hash.OfMap(n.Inventory));
                r.Put(p + "shipStock", Hash.OfMap(n.ShipStock));
                r.Put(p + "listed", Hash.OfMap(n.ListedForSale));
                var caps = new Hash();
                var capKeys = new List<NodeCapabilityKind>(n.Capabilities.Keys);
                capKeys.Sort();
                foreach (NodeCapabilityKind k in capKeys) caps.Add((long)k).Add(n.Capabilities[k]);
                r.Put(p + "capabilities", caps.Value);
                var builds = new List<BuildQueueEntry>(n.BuildQueue);
                builds.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
                var bq = new Hash();
                foreach (BuildQueueEntry e in builds)
                    bq.Add(e.Id).Add(e.Role).Add(e.PrefabId).Add(e.ExpiresUtc).Add(Hash.OfMap(e.Bom)).Add(Hash.OfMap(e.Collected));
                r.Put(p + "buildQueue", bq.Value);
                r.Put(p + "demandHistory", Hash.OfMap(n.DemandHistory));
                r.Put(p + "haulDeparted", Hash.Of(n.LastHaulDepartedUtc));
                r.Put(p + "haulArrived", Hash.Of(n.LastHaulArrivedUtc));
                r.Put(p + "lastMined", Hash.Of(n.LastMinedUtc));
                r.Put(p + "mineCooldown", Hash.Of(n.MineCooldownUntilUtc));
            }

            List<DemandEntry> demands = world.Demand.SnapshotFactionDemands(state.Tag);
            r.DemandRows = demands.Count;
            var keyed = new List<KeyValuePair<string, DemandEntry>>(demands.Count);
            foreach (DemandEntry d in demands)
                keyed.Add(new KeyValuePair<string, DemandEntry>(d.Kind + "@" + d.NodeId + ">" + d.DestNodeId, d));
            keyed.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            var dset = new Hash();
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var dkeys = new List<string>(keyed.Count);
            foreach (KeyValuePair<string, DemandEntry> kv in keyed)
            {
                int i; seen.TryGetValue(kv.Key, out i); seen[kv.Key] = i + 1;
                string k = "demand:" + kv.Key + (i > 0 ? "#" + i.ToString(CultureInfo.InvariantCulture) : "");
                dkeys.Add(k);
                dset.Add(k);
            }
            r.Put("demands", dset.Value);
            for (int i = 0; i < keyed.Count; i++)
            {
                DemandEntry d = keyed[i].Value;
                string p = dkeys[i] + ".";
                r.Put(p + "quantity", Hash.Of(d.Quantity));
                r.Put(p + "expires", Hash.Of(d.ExpiresUtc));
                r.Put(p + "minCargo", new Hash().Add(d.MinCargoLiters).Value);
                r.Put(p + "planet", Hash.Of(d.RequiredPlanetId));
                r.Put(p + "zone", Hash.Of(d.RequiredZone.HasValue ? (long)d.RequiredZone.Value : -1L));
            }

            r.Fleets = state.PendingFleets.Count;
            var fset = new Hash();
            var fkeys = new List<string>(state.PendingFleets.Count);
            for (int i = 0; i < state.PendingFleets.Count; i++)
            {
                PendingFleetAction f = state.PendingFleets[i];
                string k = "fleet:" + (f.FleetId ?? ("#" + i.ToString(CultureInfo.InvariantCulture)));
                fkeys.Add(k);
                fset.Add(k);
            }
            r.Put("fleets", fset.Value);
            for (int i = 0; i < state.PendingFleets.Count; i++)
            {
                PendingFleetAction f = state.PendingFleets[i];
                string p = fkeys[i] + ".";
                r.Put(p + "kind", Hash.Of((long)f.Kind));
                r.Put(p + "resolved", Hash.Of(f.Resolved ? 1 : 0));
                r.Put(p + "intercepted", Hash.Of(f.Intercepted ? 1 : 0));
                r.Put(p + "target", Hash.Of(f.TargetNodeId));
                r.Put(p + "cargo", Hash.OfMap(f.Cargo));
                r.Put(p + "stopKind", Hash.Of((long)f.CurrentStopKind));
                r.Put(p + "pickupItem", Hash.Of(f.PickupItemKey));
                r.Put(p + "relocationRole", Hash.Of(f.RelocationRole));
                r.Put(p + "pickupQuantity", Hash.Of(f.PickupQuantity));
                r.Put(p + "mineWeights", Hash.OfMap(f.MineWeights));
                r.Put(p + "mineTarget", new Hash().Add(f.MineTargetLiters).Value);
                var stops = new Hash();
                if (f.RemainingStops != null)
                    foreach (FleetStop s in f.RemainingStops)
                        stops.Add(s.NodeId).Add((long)s.Kind).Add(s.PositionKm.X).Add(s.PositionKm.Y).Add(s.PositionKm.Z)
                             .Add(s.HasPosition ? 1 : 0).Add(s.PickupItemKey).Add(s.PickupQuantity).Add(s.DurationSeconds)
                             .Add(Hash.OfMap(s.MineWeights)).Add(s.MineTargetLiters);
                r.Put(p + "stops", stops.Value);
            }

            var claims = new List<string>();
            foreach (var c in state.ExternalHaulClaims) claims.Add(c.NodeId + "|" + c.ItemKey);
            claims.Sort(StringComparer.Ordinal);
            var ch = new Hash();
            foreach (string c in claims) ch.Add(c);
            r.Put("claims", ch.Value);

            foreach (SpatialNode n in nodes)
                r.Put("credit:" + n.Id, Hash.OfMap(world.SnapshotPendingDemandHistory(n.Id)));

            var so = new Hash();
            foreach (StandingOrder o in state.StandingOrdersByRank())
            {
                so.Add(o.Id).Add(o.Kind.ToString()).Add(o.Priority).Add(o.Paused ? 1 : 0).Add(o.HubNodeId).Add(o.PeriodSeconds)
                  .Add(Hash.OfMap(o.OreWeights));
            }
            r.Put("standingOrders", so.Value);
            return r;
        }

        /// <summary>The first key, in this capture's order and then the other's, whose value differs
        /// (absent on one side counts), among keys <paramref name="consider"/> accepts; null when none.</summary>
        public string FirstDifference(OpsReadSet now, Func<string, bool> consider = null)
        {
            foreach (string k in _keys)
            {
                if (consider != null && !consider(k)) continue;
                ulong b;
                if (!now._values.TryGetValue(k, out b) || b != _values[k]) return k;
            }
            foreach (string k in now._keys)
            {
                if (consider != null && !consider(k)) continue;
                if (!_values.ContainsKey(k)) return k;
            }
            return null;
        }

        /// <summary>Every key whose value differs between the two captures, in this capture's order.</summary>
        public List<string> Changed(OpsReadSet now)
        {
            var result = new List<string>();
            foreach (string k in _keys)
            {
                ulong b;
                if (!now._values.TryGetValue(k, out b) || b != _values[k]) result.Add(k);
            }
            foreach (string k in now._keys)
                if (!_values.ContainsKey(k)) result.Add(k);
            return result;
        }

        /// <summary>A key the v0.767.0 guard still compares.</summary>
        public static bool IsStructural(string key)
        {
            if (key == "dormantUntil" || key == "nodes" || key == "standingOrders") return true;
            if (!key.StartsWith("node:", StringComparison.Ordinal)) return false;
            return key.EndsWith(".owner", StringComparison.Ordinal) || key.EndsWith(".position", StringComparison.Ordinal)
                || key.EndsWith(".zone", StringComparison.Ordinal) || key.EndsWith(".planet", StringComparison.Ordinal)
                || key.EndsWith(".capabilities", StringComparison.Ordinal);
        }

        /// <summary>A key with its node, row or fleet identity removed, for counting: <c>node.inventory</c>,
        /// <c>demand.expires</c>, <c>fleet.stops</c>, <c>demands</c>.</summary>
        public static string FieldClass(string key)
        {
            if (key == null) return "none";
            int colon = key.IndexOf(':');
            if (colon < 0) return key;
            string head = key.Substring(0, colon);
            int dot = key.LastIndexOf('.');
            return dot > colon ? head + key.Substring(dot) : head;
        }

        /// <summary>FNV-1a, 64-bit. Order-independent over maps by sorting their keys first.</summary>
        internal sealed class Hash
        {
            private ulong _h = 14695981039346656037UL;
            public ulong Value { get { return _h; } }

            private void Mix(ulong v)
            {
                for (int i = 0; i < 8; i++) { _h ^= (v >> (8 * i)) & 0xFF; _h *= 1099511628211UL; }
            }
            public Hash Add(string s)
            {
                if (s == null) { Mix(0xFFFFFFFFFFFFFFFFUL); return this; }
                foreach (char c in s) Mix(c);
                Mix(0xFEUL);
                return this;
            }
            public Hash Add(long v) { Mix(unchecked((ulong)v)); return this; }
            public Hash Add(double v) { Mix(unchecked((ulong)BitConverter.DoubleToInt64Bits(v))); return this; }
            public Hash Add(DateTime v) { Mix(unchecked((ulong)v.Ticks)); return this; }
            public Hash Add(ulong v) { Mix(v); return this; }

            public static ulong Of(string s) { return new Hash().Add(s).Value; }
            public static ulong Of(long v) { return new Hash().Add(v).Value; }
            public static ulong Of(DateTime v) { return new Hash().Add(v).Value; }

            public static ulong OfMap<T>(Dictionary<string, T> map)
            {
                var h = new Hash();
                if (map == null || map.Count == 0) return h.Value;
                var keys = new List<string>(map.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string k in keys)
                {
                    h.Add(k);
                    object v = map[k];
                    if (v is long) h.Add((long)v);
                    else if (v is int) h.Add((long)(int)v);
                    else if (v is double) h.Add((double)v);
                    else h.Add(Convert.ToString(v, CultureInfo.InvariantCulture));
                }
                return h.Value;
            }
        }
    }
}
