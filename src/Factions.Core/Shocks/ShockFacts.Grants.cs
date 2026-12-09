using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>What a grant is sized against (docs/world-shocks.md, Grants): treasuries and the money
    /// supply for a cash windfall, and the recipient's own combat hulls for a fleet windfall with no
    /// hull pool.</summary>
    public sealed partial class ShockFacts
    {
        /// <summary>The median treasury over <see cref="AwakeNpcs"/>.</summary>
        public double MedianTreasury()
        {
            var v = new List<double>();
            if (World != null)
                foreach (string tag in AwakeNpcs()) v.Add(World.GetTreasury(tag));
            return Median(v);
        }

        /// <summary>
        /// The most credits a cash grant may pay <paramref name="tag"/>: up to the roster's median
        /// treasury and never past it, and at most <see cref="FactionTuning.ShockCashGrantSupplyShare"/>
        /// of the money supply. 0 when the recipient is already at or above the median, or the supply is
        /// not positive.
        /// </summary>
        public long CashGrantCeiling(string tag, out long have, out double median)
        {
            have = World != null ? World.GetTreasury(tag) : 0;
            median = MedianTreasury();
            if (World == null || Tuning == null) return 0;
            long supply = World.GetCurrentMoneySupply();
            if (supply <= 0) return 0;
            long cap = (long)Math.Floor(supply * Math.Max(0.0, Tuning.ShockCashGrantSupplyShare));
            double room = Math.Floor(median) - have;
            if (room <= 0 || cap <= 0) return 0;
            return Math.Min(cap, (long)room);
        }

        /// <summary>Where a faction holding <paramref name="treasury"/> would rank by treasury among the
        /// awake NPCs (1 = richest), <paramref name="tag"/> itself counted at that value.</summary>
        public int TreasuryRank(string tag, long treasury)
        {
            int rank = 1;
            if (World == null) return rank;
            foreach (string other in AwakeNpcs())
                if (other != tag && World.GetTreasury(other) > treasury) rank++;
            return rank;
        }

        /// <summary>The combat hulls <paramref name="tag"/> already fields, most held first (ordinal among
        /// equals): the pool a fleet grant draws from when the host supplies none. A prefab counts when the
        /// catalogue calls it combat-suitable, or every prefab when there is no catalogue.</summary>
        public List<string> OwnCombatHulls(string tag)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            if (World != null && World.Graph != null && tag != null)
            {
                IPrefabCatalogue cat = World.PrefabCatalogue;
                foreach (SpatialNode n in World.Graph.Nodes.Values)
                {
                    if (n == null || !string.Equals(n.OwnerFactionTag, tag, StringComparison.Ordinal)) continue;
                    foreach (KeyValuePair<string, int> kv in n.ShipStock)
                    {
                        if (kv.Value <= 0 || string.IsNullOrEmpty(kv.Key)) continue;
                        if (cat != null && !ShipPool.IsCombatSuitable(cat, kv.Key)) continue;
                        int c;
                        counts.TryGetValue(kv.Key, out c);
                        counts[kv.Key] = c + kv.Value;
                    }
                }
            }
            var list = new List<string>(counts.Keys);
            list.Sort((a, b) =>
            {
                int byCount = counts[b].CompareTo(counts[a]);
                return byCount != 0 ? byCount : string.CompareOrdinal(a, b);
            });
            return list;
        }
    }
}
