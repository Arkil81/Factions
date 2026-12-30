using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// What a mod's machines on a spawned grid need to run, and the exchange with that mod: the
    /// message's keys, its answers read back, and the load drawn from a node for them
    /// (docs/mod-compatibility.md, "Machines run by a mod").
    ///
    /// <para>The mod names items as SE does (<c>Ingot/Uranium</c>); node stock is keyed as
    /// <see cref="InventoryKeyMapper"/> writes it (<c>Ingot:Uranium</c>). Quantities are kilograms, or
    /// litres for a gas.</para>
    ///
    /// <para>An item is loaded for two top-up intervals, so a machine still has fuel when one top-up
    /// is late, and is topped up during the visit. A gas is given once, when the grid stands: the
    /// machine turns it into plasma and makes more from the grid's own tanks.</para>
    /// </summary>
    public static class MachineSupplies
    {
        /// <summary>The mod-message channel every step goes over.</summary>
        public const long Channel = 7420136105530L;

        public const string StepBuilding = "building";
        public const string StepComplete = "complete";
        public const string StepSupplied = "supplied";
        public const string StepAlert = "alert";
        public const string StepReading = "reading";
        public const string StepLeaving = "leaving";

        private const string ItemPrefix = "Ingot:";
        private const double IntervalsAboard = 2.0;

        /// <summary>A new message for one step, naming the grids it is about.</summary>
        public static Dictionary<string, object> Message(string step, long[] grids)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal) { { "step", step }, { "grids", grids } };
        }

        /// <summary>Whether a stock key is a machine supply rather than a magazine: magazine keys
        /// carry no prefix.</summary>
        public static bool IsSupply(string key)
        {
            return key != null && (key.StartsWith(ItemPrefix, StringComparison.Ordinal) || InventoryKeyMapper.IsGasKey(key));
        }

        /// <summary><c>Ingot/Uranium</c> to <c>Ingot:Uranium</c>; null for a name that is neither an
        /// ingot nor a gas.</summary>
        public static string ToStockKey(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            int slash = itemId.IndexOf('/');
            if (slash <= 0 || slash == itemId.Length - 1) return null;
            string type = itemId.Substring(0, slash);
            if (!type.StartsWith("MyObjectBuilder_", StringComparison.Ordinal)) type = "MyObjectBuilder_" + type;
            string key = InventoryKeyMapper.FromTypeIdAndSubtype(type, itemId.Substring(slash + 1));
            return IsSupply(key) ? key : null;
        }

        /// <summary>The reverse of <see cref="ToStockKey"/>; null for a key that is not a supply.</summary>
        public static string ToItemId(string stockKey)
        {
            if (!IsSupply(stockKey)) return null;
            string subtype = stockKey.Substring(stockKey.IndexOf(':') + 1);
            return (InventoryKeyMapper.IsGasKey(stockKey) ? "GasProperties/" : "Ingot/") + subtype;
        }

        /// <summary>A quantity map from an answer, by stock key. Accepts any number type; drops what
        /// is not a supply, not finite or not positive. Empty when the answer has none.</summary>
        public static Dictionary<string, double> Quantities(IDictionary<string, object> answer, string field)
        {
            var result = new Dictionary<string, double>(StringComparer.Ordinal);
            object raw;
            if (answer == null || !answer.TryGetValue(field, out raw) || raw == null) return result;
            var map = raw as System.Collections.IDictionary;
            if (map == null) return result;
            foreach (System.Collections.DictionaryEntry e in map)
            {
                string key = ToStockKey(e.Key as string);
                double value;
                if (key == null || !TryNumber(e.Value, out value) || value <= 0) continue;
                double prior;
                result.TryGetValue(key, out prior);
                result[key] = prior + value;
            }
            return result;
        }

        /// <summary>An id list from an answer; empty when it has none.</summary>
        public static List<long> Ids(IDictionary<string, object> answer, string field)
        {
            var result = new List<long>();
            object raw;
            if (answer == null || !answer.TryGetValue(field, out raw)) return result;
            var ids = raw as IEnumerable<long>;
            if (ids != null) result.AddRange(ids);
            return result;
        }

        public static string Text(IDictionary<string, object> answer, string field)
        {
            object raw;
            return answer != null && answer.TryGetValue(field, out raw) ? raw as string : null;
        }

        /// <summary>The load drawn when the grid stands: enough to be ready now, and for an item
        /// enough to run two top-up intervals, in whole units.</summary>
        public static Dictionary<string, long> Load(IDictionary<string, double> needs, IDictionary<string, double> perHour,
                                                    double topUpSeconds)
        {
            var load = new Dictionary<string, long>(StringComparer.Ordinal);
            if (needs != null)
                foreach (KeyValuePair<string, double> kv in needs)
                    if (kv.Value > 0) load[kv.Key] = Whole(kv.Value);
            if (perHour != null)
                foreach (KeyValuePair<string, double> kv in perHour)
                {
                    if (kv.Value <= 0 || InventoryKeyMapper.IsGasKey(kv.Key)) continue;
                    long running = Whole(kv.Value * Math.Max(0, topUpSeconds) / 3600.0 * IntervalsAboard);
                    long now;
                    load.TryGetValue(kv.Key, out now);
                    if (running > now) load[kv.Key] = running;
                }
            return load;
        }

        /// <summary>A station's whole load: its magazines and its machines' supplies. After the first
        /// draw (<paramref name="topUp"/>) gas is left out.</summary>
        public static Dictionary<string, long> With(IDictionary<string, long> magazines, IDictionary<string, long> supplies, bool topUp)
        {
            var load = magazines != null ? new Dictionary<string, long>(magazines, StringComparer.Ordinal)
                                         : new Dictionary<string, long>(StringComparer.Ordinal);
            if (supplies != null)
                foreach (KeyValuePair<string, long> kv in supplies)
                    if (kv.Value > 0 && !(topUp && InventoryKeyMapper.IsGasKey(kv.Key))) load[kv.Key] = kv.Value;
            return load;
        }

        /// <summary>What was placed, for the mod: item ids and quantities.</summary>
        public static Dictionary<string, double> Given(IDictionary<string, long> placed)
        {
            var given = new Dictionary<string, double>(StringComparer.Ordinal);
            if (placed != null)
                foreach (KeyValuePair<string, long> kv in placed)
                {
                    string id = ToItemId(kv.Key);
                    if (id != null && kv.Value > 0) given[id] = kv.Value;
                }
            return given;
        }

        /// <summary>The magazines in a load, summed; a machine's kilograms and litres are not counted.</summary>
        public static long Magazines(IDictionary<string, long> load)
        {
            long total = 0;
            if (load != null)
                foreach (KeyValuePair<string, long> kv in load)
                    if (kv.Value > 0 && !IsSupply(kv.Key)) total += kv.Value;
            return total;
        }

        /// <summary>Asks for the fuel a draw went without, so it is hauled to the node: a node that has
        /// none hands none out, and consumption alone would never show the need. Returns how many keys
        /// were asked for.</summary>
        public static int PostShortfall(WorldModel world, SpatialNode node, IDictionary<string, long> target,
                                        IDictionary<string, long> aboard, IDictionary<string, long> drawn)
        {
            if (world == null || node == null || target == null || world.Tuning == null
                || world.Tuning.FuelShortfallDemandMinutes <= 0) return 0;
            int posted = 0;
            foreach (KeyValuePair<string, long> want in target)
            {
                if (!IsSupply(want.Key) || InventoryKeyMapper.IsGasKey(want.Key)) continue;
                long have = 0, got = 0;
                if (aboard != null) aboard.TryGetValue(want.Key, out have);
                if (drawn != null) drawn.TryGetValue(want.Key, out got);
                long missing = want.Value - Math.Max(0, have) - got;
                if (missing > 0 && ShortfallDemand.Post(world.Demand, node.OwnerFactionTag, node.Id, want.Key, want.Value, missing,
                                                        world.UtcNow.AddMinutes(world.Tuning.FuelShortfallDemandMinutes)))
                    posted++;
            }
            return posted;
        }

        private static long Whole(double quantity)
        {
            // A float from the mod may sit a hair over the whole number it stands for.
            return (long)Math.Min(1e15, Math.Ceiling(quantity - 1e-6));
        }

        private static bool TryNumber(object value, out double number)
        {
            number = 0;
            if (value is double) number = (double)value;
            else if (value is float) number = (float)value;
            else if (value is int) number = (int)value;
            else if (value is long) number = (long)value;
            else if (value is decimal) number = (double)(decimal)value;
            else return false;
            return !double.IsNaN(number) && !double.IsInfinity(number);
        }
    }
}
