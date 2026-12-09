using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Ore subtypes that were authored under the wrong name, and the load-time rename that moves
    /// everything already keyed by the wrong one onto the real one.
    ///
    /// <para><b>The one entry today: Life'Tech's deuterium (FAC-643).</b> Life'Tech-Powers
    /// (<c>2558149005</c>) names its asteroid voxel <i>material</i> <c>Deuterium</c>, and that
    /// material's <c>MinedOre</c> is the item <c>Ore/Deuterium1</c> ("Frozen Deuterium"). The world
    /// files authored the far-nest deposits under the material name, so every far-nest node minted
    /// <c>Ore:Deuterium</c>. A feature material is an ore item subtype (<see cref="FeatureMaterial.SubTypeId"/>):
    /// the rock materialiser resolves it against each material's <c>MinedOre</c>, and
    /// <c>Deuterium</c> is no material's <c>MinedOre</c>, so those rocks could not be drawn either.</para>
    ///
    /// <para><c>Ore/Deuterium</c> also exists as a separate Life'Tech physical item, consumed by
    /// Life'Tech's own <c>DeuteriumToGas</c> blueprint. Nothing in the AWL worlds produces it: no
    /// voxel material mines it and the AWL synthesis recipe outputs <c>Ore:Deuterium1</c>
    /// (docs/deuterium-fusion.md). So every <c>Ore:Deuterium</c> a brain holds came from the
    /// mis-authored deposits, and renaming it wherever it is found moves no legitimately held item.</para>
    ///
    /// <para>Idempotent: a second run finds no old key. Where both keys exist the counts are merged.</para>
    /// </summary>
    public static class OreKeyRenames
    {
        private const string OrePrefix = "Ore:";

        /// <summary>Wrong bare ore subtype → the real one.</summary>
        public static readonly IReadOnlyDictionary<string, string> Renamed =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                { "Deuterium", "Deuterium1" },
            };

        /// <summary>The key <paramref name="key"/> should be under: a renamed bare subtype or its
        /// <c>Ore:</c> inventory key maps to the real one; anything else comes back unchanged.
        /// Exact match only, so <c>Gas:Deuterium</c> and <c>Ingot:Deuterium</c> are untouched.</summary>
        public static string Canonical(string key)
        {
            if (string.IsNullOrEmpty(key)) return key;
            string to;
            if (Renamed.TryGetValue(key, out to)) return to;
            if (key.StartsWith(OrePrefix, StringComparison.Ordinal)
                && Renamed.TryGetValue(key.Substring(OrePrefix.Length), out to))
                return OrePrefix + to;
            return key;
        }

        /// <summary>Renames every feature and band material in <paramref name="features"/>; returns
        /// how many it changed. A deployed <c>world_features.json</c> that predates the fix then mints
        /// the real key rather than the old one.</summary>
        public static int CanonicaliseMaterials(IList<WorldFeature> features)
        {
            if (features == null) return 0;
            int changed = 0;
            foreach (WorldFeature f in features)
            {
                if (f == null) continue;
                changed += CanonicaliseMaterials(f.Materials);
                if (f.Bands != null)
                    foreach (FeatureBand b in f.Bands)
                        if (b != null) changed += CanonicaliseMaterials(b.Materials);
            }
            return changed;
        }

        private static int CanonicaliseMaterials(List<FeatureMaterial> materials)
        {
            if (materials == null) return 0;
            int changed = 0;
            foreach (FeatureMaterial m in materials)
            {
                if (m == null) continue;
                string canonical = Canonical(m.SubTypeId);
                if (canonical == m.SubTypeId) continue;
                m.SubTypeId = canonical;
                changed++;
            }
            return changed;
        }

        /// <summary>What one faction's migration moved. All zero when nothing was keyed by an old name.</summary>
        public struct Result
        {
            /// <summary>Owned nodes with at least one renamed key or deposit entry.</summary>
            public int Nodes;
            /// <summary>Keys renamed across every map, deposit entries and item fields included.</summary>
            public int Keys;
            /// <summary>Units moved in node <see cref="SpatialNode.Inventory"/>.</summary>
            public long Stock;
            /// <summary>Deposit entries renamed.</summary>
            public int Deposits;
            /// <summary>In-flight fleets with a renamed key.</summary>
            public int Fleets;
            /// <summary>Standing orders with a renamed key.</summary>
            public int Orders;

            public bool Any { get { return Keys > 0; } }
        }

        /// <summary>
        /// Renames old ore keys in everything <paramref name="st"/> persists: its owned nodes' stock,
        /// reservations, store stock, station loot and munitions, demand/sales/fuel/mined histories,
        /// build-queue and damaged-hull bills, and deposit; its in-flight fleets' cargo, pickup key and
        /// mine weights (stops included); its standing orders' item key and ore weights; its foreign
        /// stockpile limits and central-bank keys. Run after the brain is applied and before
        /// <c>ReclassifyNodes</c>, which re-derives each node's worth from the deposit.
        /// </summary>
        public static Result Apply(FactionState st, SpatialGraph graph)
        {
            var r = new Result();
            if (st == null) return r;

            if (graph != null)
                foreach (SpatialNode n in graph.OwnedBy(st.Tag))
                {
                    int before = r.Keys;
                    long stock;
                    r.Keys += RenameKeys(n.Inventory, out stock);
                    r.Stock += stock;
                    r.Keys += RenameKeys(n.ReservedInventory, out stock);
                    r.Keys += RenameKeys(n.StoreOnlyStock, out stock);
                    r.Keys += RenameKeys(n.StationLoot, out stock);
                    r.Keys += RenameKeys(n.StationMunitions, out stock);
                    r.Keys += RenameKeys(n.DemandHistory);
                    r.Keys += RenameKeys(n.SalesHistory);
                    r.Keys += RenameKeys(n.FuelBurnEma);
                    r.Keys += RenameKeys(n.FuelDrawCarry);
                    r.Keys += RenameKeys(n.MinedEma);
                    foreach (BuildQueueEntry b in n.BuildQueue)
                    {
                        if (b == null) continue;
                        r.Keys += RenameKeys(b.Bom, out stock);
                        r.Keys += RenameKeys(b.Collected, out stock);
                        r.Keys += RenameKeys(b.ReservedInputs, out stock);
                    }
                    foreach (DamagedHull h in n.DamagedHulls)
                    {
                        if (h == null) continue;
                        r.Keys += RenameKeys(h.Bill, out stock);
                        r.Keys += RenameKeys(h.Collected, out stock);
                    }
                    int deposits = RenameDeposit(n.Deposit);
                    r.Deposits += deposits;
                    r.Keys += deposits;
                    if (r.Keys > before) r.Nodes++;
                }

            for (int i = 0; i < st.PendingFleets.Count; i++)
            {
                PendingFleetAction f = st.PendingFleets[i];
                int keys = 0;
                long ignored;
                keys += RenameKeys(f.Cargo, out ignored);
                keys += RenameKeys(f.Munitions, out ignored);
                keys += RenameKeys(f.MineWeights);
                string pickup = Canonical(f.PickupItemKey);
                if (pickup != f.PickupItemKey) { f.PickupItemKey = pickup; keys++; }
                keys += RenameStops(f.RemainingStops);
                keys += RenameStops(f.SuspendedStops);
                if (keys == 0) continue;
                st.PendingFleets[i] = f;   // a struct: the string field is written back
                r.Fleets++;
                r.Keys += keys;
            }

            foreach (StandingOrder o in st.StandingOrders)
            {
                if (o == null) continue;
                int keys = RenameKeys(o.OreWeights);
                string item = Canonical(o.ItemKey);
                if (item != o.ItemKey) { o.ItemKey = item; keys++; }
                if (keys == 0) continue;
                r.Orders++;
                r.Keys += keys;
            }

            long ignoredUnits;
            r.Keys += RenameKeys(st.ForeignStockpileLimits, out ignoredUnits);
            r.Keys += RenameKeys(st.CentralBankTargets, out ignoredUnits);
            r.Keys += RenameSet(st.CentralBankDontSell);
            return r;
        }

        /// <summary>The boot-log line for <paramref name="r"/>, or null when it moved nothing.</summary>
        public static string Describe(string tag, Result r)
        {
            if (!r.Any) return null;
            var pairs = new List<string>();
            foreach (KeyValuePair<string, string> kv in Renamed) pairs.Add(kv.Key + "->" + kv.Value);
            return "ORE_KEY_MIGRATED " + tag + " renames=" + string.Join(",", pairs.ToArray())
                 + " nodes=" + r.Nodes + " keys=" + r.Keys + " stock=" + r.Stock
                 + " deposits=" + r.Deposits + " fleets=" + r.Fleets + " orders=" + r.Orders;
        }

        private static int RenameStops(List<FleetStop> stops)
        {
            if (stops == null) return 0;
            int keys = 0;
            for (int i = 0; i < stops.Count; i++)
            {
                FleetStop s = stops[i];
                int stopKeys = RenameKeys(s.MineWeights);
                string pickup = Canonical(s.PickupItemKey);
                if (pickup != s.PickupItemKey) { s.PickupItemKey = pickup; stopKeys++; }
                if (stopKeys == 0) continue;
                stops[i] = s;
                keys += stopKeys;
            }
            return keys;
        }

        /// <summary>Renames old keys in a count map, merging into an existing new key. Returns the
        /// number of keys renamed; <paramref name="moved"/> is the units they carried.</summary>
        private static int RenameKeys(Dictionary<string, long> d, out long moved)
        {
            moved = 0;
            List<string> old = OldKeys(d);
            if (old == null) return 0;
            foreach (string key in old)
            {
                long value = d[key];
                d.Remove(key);
                string to = Canonical(key);
                long existing;
                d.TryGetValue(to, out existing);
                d[to] = existing + value;
                moved += value;
            }
            return old.Count;
        }

        private static int RenameKeys(Dictionary<string, double> d)
        {
            List<string> old = OldKeys(d);
            if (old == null) return 0;
            foreach (string key in old)
            {
                double value = d[key];
                d.Remove(key);
                string to = Canonical(key);
                double existing;
                d.TryGetValue(to, out existing);
                d[to] = existing + value;
            }
            return old.Count;
        }

        private static int RenameSet(HashSet<string> set)
        {
            if (set == null || set.Count == 0) return 0;
            List<string> old = null;
            foreach (string key in set)
                if (Canonical(key) != key) (old ?? (old = new List<string>())).Add(key);
            if (old == null) return 0;
            foreach (string key in old) { set.Remove(key); set.Add(Canonical(key)); }
            return old.Count;
        }

        /// <summary>Null when <paramref name="d"/> holds no old key — the common case, allocation-free.</summary>
        private static List<string> OldKeys<T>(Dictionary<string, T> d)
        {
            if (d == null || d.Count == 0) return null;
            List<string> old = null;
            foreach (string key in d.Keys)
                if (Canonical(key) != key) (old ?? (old = new List<string>())).Add(key);
            return old;
        }

        /// <summary>Renames deposit entries. One already under the real subtype is merged the way a
        /// survey merges a repeat observation (<see cref="NodeDeposit.Accumulate"/>), which also
        /// restores the weight order.</summary>
        private static int RenameDeposit(NodeDeposit deposit)
        {
            if (deposit == null || deposit.Entries.Count == 0) return 0;
            List<DepositEntry> moved = null;
            for (int i = deposit.Entries.Count - 1; i >= 0; i--)
            {
                DepositEntry e = deposit.Entries[i];
                string to = Canonical(e.SubTypeId);
                if (to == e.SubTypeId) continue;
                e.SubTypeId = to;
                (moved ?? (moved = new List<DepositEntry>())).Add(e);
                deposit.Entries.RemoveAt(i);
            }
            if (moved == null) return 0;
            deposit.Accumulate(moved, 0);
            return moved.Count;
        }
    }
}
