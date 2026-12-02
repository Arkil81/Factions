using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Goods a station makes for players and nobody else: minted into
    /// <see cref="SpatialNode.StoreOnlyStock"/> at every founded station and sold only through its
    /// store. Kelp Crisp is the one item: SE's Basic Food Processor turns four Algae into one, and an
    /// Algae Farm grows algae from sunlight with no seed, so any station could make it.
    ///
    /// <para><b>Kept out of <see cref="SpatialNode.Inventory"/> on purpose.</b> Every NPC system walks
    /// that dictionary: hauling, demand netting, wealth, reference stock, worker food, loot. A separate
    /// stock is invisible to all of them by construction, where a key in Inventory would need an
    /// exclusion in each. Workers in particular eat the lowest-nutrition food first, so Kelp Crisp in
    /// Inventory would be the first thing eaten.</para>
    ///
    /// <para>The mint runs on the station's own clock, not persisted: the first pass after a load only
    /// stamps it, so downtime mints nothing, and a pass charges at most
    /// <see cref="MaxHoursPerPass"/>. Whole units only; the clock advances by the time the units minted
    /// are worth, so the fraction carries to the next pass. A full shelf stops the clock.</para>
    ///
    /// <para>Provenance: operator, 2026-11-29 — "Crisps are for players, not workers."</para>
    /// </summary>
    public static class StoreOnlyStock
    {
        public const string KelpCrispKey = "MealPack_KelpCrisp";
        public const double MaxHoursPerPass = 1.0;

        /// <summary>Mints Kelp Crisp at every founded, owned station for the time since its last pass.
        /// Returns the units minted.</summary>
        public static long MintAll(IEnumerable<SpatialNode> nodes, FactionTuning t, DateTime now)
        {
            long minted = 0;
            if (nodes == null || t == null) return 0;
            foreach (SpatialNode n in nodes) minted += Mint(n, t, now);
            return minted;
        }

        /// <summary>One station's pass. See the class summary for the clock.</summary>
        public static long Mint(SpatialNode n, FactionTuning t, DateTime now)
        {
            if (n == null || t == null) return 0;
            double perHour = t.KelpCrispPerHour;
            long cap = t.KelpCrispShelfCap;
            if (n.StableStationId == 0 || string.IsNullOrEmpty(n.OwnerFactionTag) || perHour <= 0 || cap <= 0)
            {
                n.StoreOnlyStockAtUtc = default(DateTime);
                return 0;
            }

            long have = Held(n, KelpCrispKey);
            if (n.StoreOnlyStockAtUtc == default(DateTime) || have >= cap || now <= n.StoreOnlyStockAtUtc)
            {
                if (n.StoreOnlyStockAtUtc == default(DateTime) || have >= cap) n.StoreOnlyStockAtUtc = now;
                return 0;
            }

            double hours = Math.Min(MaxHoursPerPass, (now - n.StoreOnlyStockAtUtc).TotalHours);
            DateTime from = now - TimeSpan.FromHours(hours);
            long units = (long)Math.Floor(hours * perHour + 1e-9);
            if (units <= 0)
            {
                n.StoreOnlyStockAtUtc = from;   // keep the time owed when a pass was capped
                return 0;
            }
            units = Math.Min(units, cap - have);
            n.StoreOnlyStock[KelpCrispKey] = have + units;
            n.StoreOnlyStockAtUtc = have + units >= cap ? now : from + TimeSpan.FromHours(units / perHour);
            return units;
        }

        /// <summary>Units of <paramref name="invKey"/> on the store-only shelf.</summary>
        public static long Held(SpatialNode n, string invKey)
        {
            long have;
            return n != null && invKey != null && n.StoreOnlyStock.TryGetValue(invKey, out have) ? Math.Max(0L, have) : 0L;
        }

        /// <summary>A player bought <paramref name="amount"/> of <paramref name="invKey"/>: the
        /// store-only shelf goes first, and what it could not cover is returned for the caller to take
        /// from <see cref="SpatialNode.Inventory"/>, where a row for the same key shares the sale.</summary>
        public static long TakeSold(SpatialNode n, string invKey, long amount)
        {
            if (n == null || amount <= 0) return Math.Max(0L, amount);
            long have = Held(n, invKey);
            if (have <= 0) return amount;
            long taken = Math.Min(have, amount);
            if (have - taken > 0) n.StoreOnlyStock[invKey] = have - taken;
            else n.StoreOnlyStock.Remove(invKey);
            return amount - taken;
        }

        /// <summary>Adds the store-only shelf to a station's offer rows. A key the station also
        /// offers from its own stock joins that row at its price; otherwise it gets a row of its own at
        /// the base price, which carries no scarcity because nothing in the economy needs it.</summary>
        internal static void AppendOffers(SpatialNode node, IItemPriceCatalogue prices,
            IStationListingPolicy policy, List<StationListing> into, long minBasePrice)
        {
            if (node == null || node.StoreOnlyStock.Count == 0) return;
            foreach (KeyValuePair<string, long> kv in node.StoreOnlyStock)
            {
                if (kv.Value <= 0 || !policy.CanList(kv.Key)) continue;
                int existing = -1;
                for (int i = 0; i < into.Count; i++)
                    if (into[i].Side == StationListingSide.Offer && string.Equals(into[i].InvKey, kv.Key, StringComparison.Ordinal))
                    { existing = i; break; }
                long cap = policy.ListingCap(kv.Key);
                if (existing >= 0)
                {
                    StationListing row = into[existing];
                    row.Quantity = Math.Min(cap, row.Quantity + kv.Value);
                    into[existing] = row;
                    continue;
                }
                long basePrice = prices.BasePrice(kv.Key);
                if (basePrice < minBasePrice) continue;
                into.Add(new StationListing
                {
                    InvKey = kv.Key,
                    Side = StationListingSide.Offer,
                    UnitPrice = Math.Max(1L, basePrice),
                    Quantity = Math.Min(cap, kv.Value),
                });
            }
        }
    }
}
