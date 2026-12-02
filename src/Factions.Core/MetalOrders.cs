using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// How much of each metal one unit of an item refines to, read from the world's own refinery
    /// recipes. Backs a metal Stock order (<c>Metal:Iron</c>): "a source of iron", satisfied by the
    /// ingot or by any ore that refines to it, counted in metal-equivalent units.
    ///
    /// <para><b>Which recipes count.</b> One positive input, an ore, and at least one ingot output.
    /// Every ingot output is a yield, so a co-product counts: <c>[CM] Taenite (Fe,Ni)</c> is 0.35 Fe
    /// and 0.20 Ni per unit. Non-ingot outputs (the ice several Cauldron+ minerals give back) are
    /// not metal. <c>Ore:Stone</c> and its gravel are excluded: <c>StoneOreToIngot</c> is
    /// opportunistic supply, not a route (docs/demand-chains.md Q1), and at its yields an order
    /// would ask for millions of units of rock.</para>
    ///
    /// <para><b>Which tier.</b> Yield is recipe output times the machine's
    /// <see cref="MachineModel.OutputScale"/> over its input divisor — the same arithmetic
    /// <see cref="MachinePhysics"/> refines by. At a node with a refining capability that runs the
    /// ore, the best of those capabilities. Otherwise the best tier in the catalogue that is not a
    /// prototech refinery, because a player refines in their own blocks and a prototech
    /// refinery's doubled efficiency is not what an ordinary refinery gives them.</para>
    ///
    /// <para>Provenance: operator, 2026-11-28 (docs/economy-territory.md, Metal orders).</para>
    /// </summary>
    public sealed class MetalYieldTable
    {
        /// <summary>Item-key prefix of a metal Stock order.</summary>
        public const string Prefix = "Metal:";
        private const string OrePrefix = "Ore:";
        private const string IngotPrefix = "Ingot:";
        private const string Stone = "Stone";

        // cap -> ore key -> ingot key -> yield per unit of ore
        private readonly Dictionary<NodeCapabilityKind, Dictionary<string, Dictionary<string, double>>> _byCap;
        // ore key -> ingot key -> yield, best non-prototech tier
        private readonly Dictionary<string, Dictionary<string, double>> _fallback;
        private readonly List<string> _ingots;

        private MetalYieldTable(Dictionary<NodeCapabilityKind, Dictionary<string, Dictionary<string, double>>> byCap,
            Dictionary<string, Dictionary<string, double>> fallback, List<string> ingots)
        {
            _byCap = byCap;
            _fallback = fallback;
            _ingots = ingots;
        }

        /// <summary>Every ingot key at least one ore refines to, in ordinal order.</summary>
        public IList<string> Ingots { get { return _ingots; } }

        public static bool IsMetalKey(string key)
        {
            return key != null && key.Length > Prefix.Length && key.StartsWith(Prefix, StringComparison.Ordinal);
        }

        /// <summary><c>Metal:Iron</c> -> <c>Ingot:Iron</c>; null for anything else.</summary>
        public static string IngotOf(string metalKey)
        {
            return IsMetalKey(metalKey) ? IngotPrefix + metalKey.Substring(Prefix.Length) : null;
        }

        /// <summary><c>Ingot:Iron</c> -> <c>Metal:Iron</c>; null for anything else.</summary>
        public static string MetalKeyOf(string ingotKey)
        {
            if (ingotKey == null || !ingotKey.StartsWith(IngotPrefix, StringComparison.Ordinal)
                || ingotKey.Length == IngotPrefix.Length) return null;
            return Prefix + ingotKey.Substring(IngotPrefix.Length);
        }

        /// <summary>Resolves a typed metal, case forgiven: <c>metal:iron</c> -> <c>Metal:Iron</c>.
        /// False when no ore in this world refines to it.</summary>
        public bool TryResolveMetal(string typed, out string metalKey)
        {
            metalKey = null;
            if (typed == null || !typed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
            string sub = typed.Substring(Prefix.Length).Trim();
            if (sub.Length == 0) return false;
            foreach (string ingot in _ingots)
                if (string.Equals(ingot.Substring(IngotPrefix.Length), sub, StringComparison.OrdinalIgnoreCase))
                {
                    metalKey = MetalKeyOf(ingot);
                    return true;
                }
            return false;
        }

        /// <summary>Every item that counts toward <paramref name="ingotKey"/> at
        /// <paramref name="node"/>, with its yield: the ingot itself at 1, then every ore that
        /// refines to it there.</summary>
        public Dictionary<string, double> SourcesOf(SpatialNode node, string ingotKey)
        {
            var sources = new Dictionary<string, double>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(ingotKey)) return sources;
            sources[ingotKey] = 1.0;
            foreach (string ore in OreKeys())
            {
                Dictionary<string, double> yields = OreYieldsAt(node, ore);
                double y;
                if (yields != null && yields.TryGetValue(ingotKey, out y) && y > 0) sources[ore] = y;
            }
            return sources;
        }

        /// <summary>Metal-equivalent units of <paramref name="ingotKey"/> held in
        /// <paramref name="inventory"/> at <paramref name="node"/>.</summary>
        public double HeldEquivalent(SpatialNode node, string ingotKey, IDictionary<string, long> inventory)
        {
            if (inventory == null) return 0;
            double held = 0;
            foreach (KeyValuePair<string, double> s in SourcesOf(node, ingotKey))
            {
                long units;
                if (inventory.TryGetValue(s.Key, out units) && units > 0) held += units * s.Value;
            }
            return held;
        }

        private IEnumerable<string> OreKeys()
        {
            return _fallback.Keys;
        }

        private Dictionary<string, double> OreYieldsAt(SpatialNode node, string ore)
        {
            Dictionary<string, double> best = null;
            if (node != null)
                foreach (KeyValuePair<NodeCapabilityKind, int> cap in node.Capabilities)
                {
                    if (cap.Value <= 0) continue;
                    Dictionary<string, Dictionary<string, double>> table;
                    Dictionary<string, double> yields;
                    if (!_byCap.TryGetValue(cap.Key, out table) || !table.TryGetValue(ore, out yields)) continue;
                    best = MaxMerge(best, yields);
                }
            if (best != null) return best;
            Dictionary<string, double> fallback;
            return _fallback.TryGetValue(ore, out fallback) ? fallback : null;
        }

        private static Dictionary<string, double> MaxMerge(Dictionary<string, double> into, Dictionary<string, double> from)
        {
            if (into == null) into = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, double> kv in from)
            {
                double prior;
                if (!into.TryGetValue(kv.Key, out prior) || kv.Value > prior) into[kv.Key] = kv.Value;
            }
            return into;
        }

        public static MetalYieldTable Build(IDictionary<NodeCapabilityKind, List<ConversionRecipe>> capRecipes,
            MachineModel[] models)
        {
            var byCap = new Dictionary<NodeCapabilityKind, Dictionary<string, Dictionary<string, double>>>();
            var fallback = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
            var ingots = new SortedSet<string>(StringComparer.Ordinal);
            if (capRecipes != null)
                foreach (KeyValuePair<NodeCapabilityKind, List<ConversionRecipe>> entry in capRecipes)
                {
                    if (entry.Value == null) continue;
                    MachineModel model = ModelFor(models, entry.Key);
                    foreach (ConversionRecipe recipe in entry.Value)
                    {
                        string ore;
                        double oreAmount;
                        if (!TrySingleOreInput(recipe, out ore, out oreAmount)) continue;
                        double input = MachinePhysics.InputAmount(oreAmount, model, recipe.IgnoresEfficiencyMultiplier);
                        if (input <= 0) continue;
                        double scale = model.OutputScale > 0 ? model.OutputScale : 1.0;
                        foreach (RecipeItem output in recipe.Outputs)
                        {
                            if (output.Amount <= 0) continue;
                            string key = InventoryKeyMapper.FromTypeIdAndSubtype(output.TypeId, output.SubTypeId);
                            if (key == null || !key.StartsWith(IngotPrefix, StringComparison.Ordinal)
                                || key == IngotPrefix + Stone) continue;
                            double y = output.Amount * scale / input;
                            Record(byCap, entry.Key, ore, key, y);
                            if (entry.Key != NodeCapabilityKind.PrototechRefinery) Record(fallback, ore, key, y);
                            ingots.Add(key);
                        }
                    }
                }
            // An ore only a prototech refinery runs still needs a fallback yield: use that one.
            foreach (KeyValuePair<NodeCapabilityKind, Dictionary<string, Dictionary<string, double>>> cap in byCap)
                foreach (KeyValuePair<string, Dictionary<string, double>> ore in cap.Value)
                    if (!fallback.ContainsKey(ore.Key))
                        foreach (KeyValuePair<string, double> y in ore.Value) Record(fallback, ore.Key, y.Key, y.Value);
            return new MetalYieldTable(byCap, fallback, new List<string>(ingots));
        }

        private static bool TrySingleOreInput(ConversionRecipe recipe, out string ore, out double amount)
        {
            ore = null;
            amount = 0;
            if (recipe == null || recipe.Inputs == null || recipe.Outputs == null) return false;
            foreach (RecipeItem input in recipe.Inputs)
            {
                if (input.Amount <= 0) continue;
                if (ore != null) return false;
                ore = InventoryKeyMapper.FromTypeIdAndSubtype(input.TypeId, input.SubTypeId);
                amount = input.Amount;
                if (ore == null) return false;
            }
            return ore != null && ore.StartsWith(OrePrefix, StringComparison.Ordinal) && ore != OrePrefix + Stone;
        }

        private static void Record(Dictionary<NodeCapabilityKind, Dictionary<string, Dictionary<string, double>>> byCap,
            NodeCapabilityKind cap, string ore, string ingot, double y)
        {
            Dictionary<string, Dictionary<string, double>> table;
            if (!byCap.TryGetValue(cap, out table))
            {
                table = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
                byCap[cap] = table;
            }
            Record(table, ore, ingot, y);
        }

        private static void Record(Dictionary<string, Dictionary<string, double>> table, string ore, string ingot, double y)
        {
            Dictionary<string, double> yields;
            if (!table.TryGetValue(ore, out yields))
            {
                yields = new Dictionary<string, double>(StringComparer.Ordinal);
                table[ore] = yields;
            }
            double prior;
            if (!yields.TryGetValue(ingot, out prior) || y > prior) yields[ingot] = y;
        }

        private static MachineModel ModelFor(MachineModel[] models, NodeCapabilityKind cap)
        {
            int idx = (int)cap;
            if (models == null || idx < 0 || idx >= models.Length)
                return new MachineModel { Speed = 1.0, OutputScale = 1.0, InputDivisor = 1.0 };
            return models[idx];
        }
    }

    /// <summary>One open metal Stock order's candidate set at one node: every item that counts
    /// toward <see cref="IngotKey"/> there, with its yield. Published per faction by
    /// <see cref="StockOrders.Publish"/> (<see cref="WorldModel.SetMetalGroups"/>) for the matchers
    /// to read.</summary>
    public sealed class MetalGroup
    {
        public string NodeId;
        public string IngotKey;
        public Dictionary<string, double> Yields = new Dictionary<string, double>(StringComparer.Ordinal);
    }

    /// <summary>
    /// What the trade and haul matchers do with a metal order's sibling rows. A metal order posts
    /// one demand row per candidate item, every row sized to close the whole gap on its own, so
    /// two of them must never be filled at once.
    ///
    /// <para><b>One delivery at a time per group</b>, the same rule a single item's row already
    /// keeps through the in-flight claim: <see cref="SiblingClaimed"/> is true while a delivery of
    /// any other member is in flight to that node. The next production pass recomputes the gap
    /// from what arrived.</para>
    ///
    /// <para><b>The cheapest source per unit of open metal goes first</b>
    /// (<see cref="CostPerMetal"/>): price over the summed value of every open metal the item
    /// yields there, a co-product included. Each pass that weighs sibling rows keeps only its best
    /// one (<see cref="DropSiblingVectors"/>, <see cref="OrderRows"/>). Across sellers the first to
    /// dispatch wins.</para>
    /// </summary>
    public static class MetalOrders
    {
        public static bool SiblingClaimed(WorldModel world, string nodeId, string itemKey,
            HashSet<(string NodeId, string ItemKey)> claims)
        {
            if (world == null || claims == null || claims.Count == 0) return false;
            List<MetalGroup> groups = world.MetalGroupsAt(nodeId);
            if (groups == null) return false;
            foreach (MetalGroup g in groups)
            {
                if (!g.Yields.ContainsKey(itemKey)) continue;
                foreach (string member in g.Yields.Keys)
                    if (!string.Equals(member, itemKey, StringComparison.Ordinal) && claims.Contains((nodeId, member)))
                        return true;
            }
            return false;
        }

        /// <summary>Whether <paramref name="itemKey"/> at <paramref name="nodeId"/> is a member of
        /// any open metal group there.</summary>
        public static bool IsMember(WorldModel world, string nodeId, string itemKey)
        {
            List<MetalGroup> groups = world != null ? world.MetalGroupsAt(nodeId) : null;
            if (groups == null) return false;
            foreach (MetalGroup g in groups) if (g.Yields.ContainsKey(itemKey)) return true;
            return false;
        }

        /// <summary>Credits per unit of open metal <paramref name="itemKey"/> delivers to
        /// <paramref name="nodeId"/>, priced at <paramref name="scarcity"/> times its base price.
        /// Lower is better; <see cref="double.MaxValue"/> when it is no member.</summary>
        public static double CostPerMetal(WorldModel world, string nodeId, string itemKey, double scarcity)
        {
            List<MetalGroup> groups = world != null ? world.MetalGroupsAt(nodeId) : null;
            if (groups == null) return double.MaxValue;
            double value = 0;
            foreach (MetalGroup g in groups)
            {
                double y;
                if (g.Yields.TryGetValue(itemKey, out y) && y > 0) value += y * Math.Max(1L, BasePrice(world, g.IngotKey));
            }
            if (value <= 0) return double.MaxValue;
            double s = scarcity > 0 ? scarcity : 1.0;
            return Math.Max(1L, BasePrice(world, itemKey)) * s / value;
        }

        private static long BasePrice(WorldModel world, string key)
        {
            return world.PriceCatalogue != null ? world.PriceCatalogue.BasePrice(key) : 1L;
        }

        /// <summary>Keeps, of the vectors that deliver metal-group members to one node, only the
        /// cheapest per unit of open metal at its source; a vector sharing a group with one already
        /// kept is dropped. Vectors outside any group pass unchanged, in their order.</summary>
        public static List<MaterialVector> DropSiblingVectors(WorldModel world, List<MaterialVector> vectors,
            IPriceOracle oracle, List<MaterialVector> dropped = null)
        {
            if (world == null || vectors == null || vectors.Count < 2 || !world.HasMetalGroups) return vectors;
            var members = new List<int>();
            for (int i = 0; i < vectors.Count; i++)
                if (IsMember(world, vectors[i].DeliverNodeId ?? vectors[i].NeedNodeId, vectors[i].ItemKey)) members.Add(i);
            if (members.Count < 2) return vectors;

            var cost = new Dictionary<int, double>();
            foreach (int i in members)
            {
                MaterialVector v = vectors[i];
                double scarcity = oracle != null && v.SourceNodeId != null ? oracle.ScarcityMultiplier(v.SourceNodeId, v.ItemKey) : 1.0;
                cost[i] = CostPerMetal(world, v.DeliverNodeId ?? v.NeedNodeId, v.ItemKey, scarcity);
            }
            members.Sort((a, b) =>
            {
                int c = cost[a].CompareTo(cost[b]);
                return c != 0 ? c : a.CompareTo(b);
            });

            var kept = new HashSet<(string NodeId, string ItemKey)>();
            var drop = new HashSet<int>();
            foreach (int i in members)
            {
                MaterialVector v = vectors[i];
                string node = v.DeliverNodeId ?? v.NeedNodeId;
                if (kept.Contains((node, v.ItemKey))) continue;      // a second source of the kept item
                if (SiblingClaimed(world, node, v.ItemKey, kept)) { drop.Add(i); continue; }
                kept.Add((node, v.ItemKey));
            }
            if (drop.Count == 0) return vectors;
            var result = new List<MaterialVector>(vectors.Count - drop.Count);
            for (int i = 0; i < vectors.Count; i++)
            {
                if (!drop.Contains(i)) result.Add(vectors[i]);
                else if (dropped != null) dropped.Add(vectors[i]);
            }
            return result;
        }

        /// <summary>Reorders <paramref name="rows"/> so a metal group's members come cheapest first
        /// at base price, in the slots group members already held; other rows keep their place.</summary>
        public static void OrderRows(WorldModel world, List<UnservedDemand> rows)
        {
            if (world == null || rows == null || rows.Count < 2 || !world.HasMetalGroups) return;
            var slots = new List<int>();
            for (int i = 0; i < rows.Count; i++) if (IsMember(world, rows[i].NodeId, rows[i].ItemKey)) slots.Add(i);
            if (slots.Count < 2) return;
            var members = new List<UnservedDemand>(slots.Count);
            foreach (int i in slots) members.Add(rows[i]);
            var order = new List<int>();
            for (int i = 0; i < members.Count; i++) order.Add(i);
            order.Sort((a, b) =>
            {
                int c = CostPerMetal(world, members[a].NodeId, members[a].ItemKey, 1.0)
                    .CompareTo(CostPerMetal(world, members[b].NodeId, members[b].ItemKey, 1.0));
                return c != 0 ? c : a.CompareTo(b);
            });
            for (int i = 0; i < slots.Count; i++) rows[slots[i]] = members[order[i]];
        }
    }
}
