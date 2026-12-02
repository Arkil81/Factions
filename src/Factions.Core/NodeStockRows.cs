using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One key of a node's holdings as the station window lists it: routable and reserved
    /// stock side by side.</summary>
    public struct StockHolding
    {
        public string Key;
        /// <summary>Routable stock, inventory units.</summary>
        public long Quantity;
        /// <summary>Stock a build or an install has claimed, inventory units.</summary>
        public long Reserved;
    }

    /// <summary>
    /// The station window's Stock rows: routable and reserved stock merged per key, largest first.
    ///
    /// <para><b>The whole list, not a head of it.</b> The window counts its tab and its "N of M
    /// item(s) for sale" line from the rows it is sent, so a trimmed list makes both numbers wrong
    /// and hides the tail without saying so. The only bound is the caller's, which is the wire's own
    /// ceiling on one node's stock rows: past that the reader refuses the message.</para>
    /// </summary>
    public static class NodeStockRows
    {
        /// <param name="routable">The node's routable inventory.</param>
        /// <param name="reserved">The node's reserved inventory.</param>
        /// <param name="cap">Most rows returned; the largest holdings are kept.</param>
        /// <returns>Largest holding (routable plus reserved) first, ties by key, so the order does
        /// not move between two snapshots of the same stock.</returns>
        public static List<StockHolding> Merge(
            IDictionary<string, long> routable, IDictionary<string, long> reserved, int cap)
        {
            var merged = new Dictionary<string, StockHolding>(StringComparer.Ordinal);
            if (routable != null)
                foreach (KeyValuePair<string, long> pair in routable)
                {
                    if (pair.Value <= 0 || string.IsNullOrEmpty(pair.Key)) continue;
                    merged[pair.Key] = new StockHolding { Key = pair.Key, Quantity = pair.Value };
                }
            if (reserved != null)
                foreach (KeyValuePair<string, long> pair in reserved)
                {
                    if (pair.Value <= 0 || string.IsNullOrEmpty(pair.Key)) continue;
                    StockHolding existing;
                    merged.TryGetValue(pair.Key, out existing);
                    existing.Key = pair.Key;
                    existing.Reserved = pair.Value;
                    merged[pair.Key] = existing;
                }

            var rows = new List<StockHolding>(merged.Values);
            rows.Sort((a, b) =>
            {
                int bySize = (b.Quantity + b.Reserved).CompareTo(a.Quantity + a.Reserved);
                return bySize != 0 ? bySize : string.CompareOrdinal(a.Key, b.Key);
            });
            if (cap >= 0 && rows.Count > cap) rows.RemoveRange(cap, rows.Count - cap);
            return rows;
        }
    }
}
