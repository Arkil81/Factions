using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Which processing step an item's sale pays for.</summary>
    public enum MarginStage { None = 0, Refining = 1, Assembly = 2 }

    /// <summary>
    /// What a faction charges on top of base value for goods it has processed, how an NPC faction's
    /// charge moves over time, and what a cutthroat charge costs it in standing. See
    /// docs/economy-territory.md → Processing margins and foreign-mining policy.
    ///
    /// <para><b>Where the margin applies.</b> At the seller's sale only: NPC-to-NPC Trade and
    /// Procurement settlement, and a station's store offers. Never in the base price, which is
    /// what the foreign-mining fee is a rate on, and never on a buy order.</para>
    ///
    /// <para><b>Who sets it.</b> A player faction's leader sets one margin per stage; unset reads
    /// <see cref="FactionTuning.ProcessingMarginDefault"/>. An NPC faction runs a pricing policy
    /// (<see cref="Review"/>): one margin for both stages, reviewed on a jittered interval, pulled
    /// toward a personality anchor, nudged by a bounded deterministic jitter and by how its money
    /// and sales are doing.</para>
    /// </summary>
    public static class ProcessingMargins
    {
        /// <summary>Ingots pay for refining; processed goods (components and the rest) pay for
        /// assembly; ore, rare ore and gas carry no margin.</summary>
        public static MarginStage StageOf(ItemKind kind)
        {
            switch (kind)
            {
                case ItemKind.Ingot: return MarginStage.Refining;
                case ItemKind.ProcessedGood: return MarginStage.Assembly;
                default: return MarginStage.None;
            }
        }

        /// <summary>The stage of an inventory key, <see cref="MarginStage.None"/> when its kind is
        /// unknown.</summary>
        public static MarginStage StageOf(string invKey, WorldModel world)
        {
            ItemKind kind;
            if (world == null || string.IsNullOrEmpty(invKey) || !world.TryGetInventoryItemKind(invKey, out kind))
                return MarginStage.None;
            return StageOf(kind);
        }

        /// <summary>The margin <paramref name="seller"/> charges for <paramref name="stage"/>, 0..1.</summary>
        public static double MarginFor(FactionState seller, MarginStage stage, FactionTuning t)
        {
            if (seller == null || stage == MarginStage.None || t == null) return 0;
            double? m;
            if (seller.IsPlayerFaction)
                m = stage == MarginStage.Refining ? seller.RefiningMarginOverride : seller.AssemblyMarginOverride;
            else
                m = seller.PolicyMargin;
            return Clamp01(m.HasValue ? m.Value : t.ProcessingMarginDefault);
        }

        /// <summary>The margin <paramref name="seller"/> charges on <paramref name="invKey"/>.</summary>
        public static double MarginFor(FactionState seller, string invKey, WorldModel world, FactionTuning t)
        {
            return MarginFor(seller, StageOf(invKey, world), t);
        }

        /// <summary><paramref name="unitPrice"/> with <paramref name="margin"/> on top, never below
        /// the unmargined price.</summary>
        public static long Apply(long unitPrice, double margin)
        {
            if (unitPrice <= 0 || margin <= 0) return unitPrice;
            long priced = (long)Math.Round(unitPrice * (1.0 + margin), MidpointRounding.AwayFromZero);
            return priced > unitPrice ? priced : unitPrice;
        }

        /// <summary>The standing a buyer loses toward a seller per settled sale at
        /// <paramref name="margin"/>: nothing up to <see cref="FactionTuning.CutthroatMarginThreshold"/>,
        /// rising in a straight line to <see cref="FactionTuning.CutthroatRelationHit"/> at 100%.</summary>
        public static double CutthroatPenalty(double margin, FactionTuning t)
        {
            if (t == null || t.CutthroatRelationHit <= 0) return 0;
            double threshold = t.CutthroatMarginThreshold;
            if (margin <= threshold || threshold >= 1) return 0;
            return t.CutthroatRelationHit * (Math.Min(1.0, margin) - threshold) / (1.0 - threshold);
        }

        /// <summary>Charges <see cref="CutthroatPenalty"/> to <paramref name="buyer"/>'s conduct
        /// ledger toward <paramref name="sellerTag"/>. Returns the amount charged.</summary>
        public static double ChargeCutthroat(FactionState buyer, string sellerTag, double margin, FactionTuning t)
        {
            if (buyer == null || string.IsNullOrEmpty(sellerTag)) return 0;
            double penalty = CutthroatPenalty(margin, t);
            if (penalty > 0) Diplomacy.HitRelation(buyer, sellerTag, penalty);
            return penalty;
        }

        /// <summary>Where an NPC faction's policy margin settles without jitter or trend:
        /// <c>default + weight x (Aggression - Mercantilism)</c>. Merchants sell volume cheap;
        /// aggressive factions price high.</summary>
        public static double Anchor(Personality p, FactionTuning t)
        {
            double aggression = p != null && p.Traits != null ? p.Traits.Aggression : 0;
            double mercantilism = p != null && p.Traits != null ? p.Traits.Mercantilism : 0;
            return Clamp01(t.ProcessingMarginDefault + t.MarginPolicyTraitWeight * (aggression - mercantilism));
        }

        /// <summary>Runs an NPC faction's pricing review when it is due, and seeds the policy on
        /// first sight. Returns the log line for a review that ran, null otherwise. A player faction
        /// has no policy: its leader sets its margins.
        ///
        /// <para><c>m' = clamp01(m + reversion x (anchor - m) + jitter + trend)</c>. The jitter is
        /// uniform in ±<see cref="FactionTuning.MarginPolicyStep"/>, hashed from the faction tag and
        /// the review time so the world's random stream is untouched and a replay is identical. The
        /// trend is +<see cref="FactionTuning.MarginPolicyTrend"/> while the treasury is under
        /// <see cref="FactionTuning.ComfortTreasury"/>, and -<see cref="FactionTuning.MarginPolicyTrend"/>
        /// when none of its processed goods sold since the last review; both can apply.</para></summary>
        public static string Review(FactionState st, Personality p, WorldModel world, FactionTuning t)
        {
            if (st == null || world == null || t == null || st.IsPlayerFaction) return null;
            if (t.MarginPolicyReviewHours <= 0) return null;
            DateTime now = world.UtcNow;
            p = EffectivePersonality.Resolve(p, st.Tag, world.Modifiers);
            double anchor = Anchor(p, t);

            if (!st.PolicyMargin.HasValue || st.MarginReviewUtc == default(DateTime))
            {
                if (!st.PolicyMargin.HasValue) st.PolicyMargin = anchor;
                st.MarginReviewUtc = NextReview(st.Tag, now, t);
                return null;
            }
            if (now < st.MarginReviewUtc) return null;

            double old = Clamp01(st.PolicyMargin.Value);
            double jitter = (Hash01(st.Tag, st.MarginReviewUtc.Ticks) * 2.0 - 1.0) * t.MarginPolicyStep;
            double trend = 0;
            bool shortOfMoney = world.GetTreasury(st.Tag) < t.ComfortTreasury;
            bool unsold = st.ProcessedUnitsSoldSinceReview <= 0;
            if (shortOfMoney) trend += t.MarginPolicyTrend;
            if (unsold) trend -= t.MarginPolicyTrend;
            double next = Clamp01(old + t.MarginPolicyReversion * (anchor - old) + jitter + trend);

            long sold = st.ProcessedUnitsSoldSinceReview;
            st.PolicyMargin = next;
            st.ProcessedUnitsSoldSinceReview = 0;
            st.MarginReviewUtc = NextReview(st.Tag, now, t);

            return "MARGIN_POLICY " + st.Tag + " " + Pct(old) + " -> " + Pct(next)
                   + " anchor=" + Pct(anchor)
                   + " trend=" + trend.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture)
                   + " sold=" + sold.ToString(CultureInfo.InvariantCulture)
                   + (shortOfMoney ? " short_of_money" : "");
        }

        /// <summary>The next review: <see cref="FactionTuning.MarginPolicyReviewHours"/> from now,
        /// jittered by up to ±<see cref="FactionTuning.MarginPolicyJitterHours"/> so factions do not
        /// review in step.</summary>
        public static DateTime NextReview(string tag, DateTime now, FactionTuning t)
        {
            double jitter = (Hash01(tag, now.Ticks ^ 0x5bd1e995L) * 2.0 - 1.0) * Math.Max(0, t.MarginPolicyJitterHours);
            double hours = Math.Max(0.1, t.MarginPolicyReviewHours + jitter);
            return now.AddHours(hours);
        }

        /// <summary>Records <paramref name="units"/> of processed goods sold by
        /// <paramref name="seller"/>; read and reset by <see cref="Review"/>.</summary>
        public static void RecordProcessedSale(FactionState seller, long units)
        {
            if (seller == null || units <= 0) return;
            seller.ProcessedUnitsSoldSinceReview += units;
        }

        /// <summary>A margin as a whole percentage, for log lines and command replies.</summary>
        public static string Pct(double m)
        {
            return Math.Round(m * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        private static double Clamp01(double v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }

        /// <summary>A uniform value in [0, 1) from a string and a number, stable across processes
        /// and runtimes (no <see cref="string.GetHashCode"/>).</summary>
        private static double Hash01(string s, long n)
        {
            ulong h = 1469598103934665603UL;
            if (s != null)
                for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
            h ^= (ulong)n;
            h ^= h >> 33; h *= 0xff51afd7ed558ccdUL;
            h ^= h >> 33; h *= 0xc4ceb9fe1a85ec53UL;
            h ^= h >> 33;
            return (h >> 11) * (1.0 / 9007199254740992.0);
        }
    }

    /// <summary>Whether a Mine trip to another faction's deposit should fly, by the miner's own
    /// rules: the leader's ban, the leader's fee-to-value limit, and for an NPC miner the rule that
    /// the fee plus the trip's fuel must not exceed what the ore is worth where it is delivered. The
    /// fee is the owner's price: the rate on the ore's base value times the owner's scarcity of it at
    /// the deposit (<see cref="OwnerScarcity"/>). Ice bound for a faction whose gas is under its fuel
    /// reserve ignores the value rules, never the ban.</summary>
    public static class ForeignTripPolicy
    {
        /// <summary>The owner's scarcity of <paramref name="invKey"/> at its deposit
        /// <paramref name="source"/>, the multiplier on the fee: above 1 where the owner is short of
        /// that ore there, 1.0 where the node has no use for it.</summary>
        public static double OwnerScarcity(SpatialNode source, string invKey, WorldModel world)
        {
            if (source == null || world == null || world.PriceOracle == null) return 1.0;
            double s = world.PriceOracle.ScarcityMultiplier(source.Id, invKey);
            return s > 0 ? s : 1.0;
        }

        /// <summary>The fee as a fraction of the ore's value at <paramref name="dest"/>, for a mix
        /// whose <paramref name="weights"/> are volume shares, before fuel. See
        /// <see cref="CostToValue"/>.</summary>
        public static double FeeToValue(double feeRate, IDictionary<string, double> weights, SpatialNode source,
            SpatialNode dest, WorldModel world, FactionTuning t)
        {
            return CostToValue(feeRate, weights, 1.0, 0, source, dest, world, t);
        }

        /// <summary>What a trip of <paramref name="liters"/> costs against what it delivers:
        /// <c>(rate x sum(units x base x ownerScarcity) + fuelCredits) / sum(units x base x
        /// scarcity(dest))</c>, units being each ore's volume share of the load over its litres per
        /// unit. 0 when nothing is charged; positive infinity when the load has no value at
        /// <paramref name="dest"/>.</summary>
        public static double CostToValue(double feeRate, IDictionary<string, double> weights, double liters,
            double fuelCredits, SpatialNode source, SpatialNode dest, WorldModel world, FactionTuning t)
        {
            if (feeRate <= 0 && fuelCredits <= 0) return 0;
            if (weights == null || weights.Count == 0 || liters <= 0) return double.PositiveInfinity;
            IItemVolumeCatalogue volumes = world != null ? world.ItemVolumes : null;
            double value = 0;
            foreach (KeyValuePair<string, double> kv in weights)
            {
                if (kv.Value <= 0) continue;
                long unit = OreUnitPrice(kv.Key, world, t);
                if (unit <= 0) continue;
                double atDest = world != null && world.PriceOracle != null && dest != null
                    ? world.PriceOracle.ScarcityMultiplier(dest.Id, kv.Key) : 1.0;
                value += UnitsOf(kv.Key, kv.Value, liters, volumes) * unit * atDest;
            }
            double fee = feeRate > 0 ? feeRate * OwnerValue(weights, liters, source, world, t) : 0;
            double cost = fee + Math.Max(0, fuelCredits);
            if (value <= 0) return cost > 0 ? double.PositiveInfinity : 0;
            return cost / value;
        }

        /// <summary>The fee a trip of <paramref name="liters"/> of <paramref name="weights"/>'s mix owes
        /// the owner of <paramref name="source"/> at <paramref name="feeRate"/>: the owner's price of the
        /// load (<see cref="OwnerValue"/>) through <see cref="ForeignMining.Fee"/>, as the Mine stop
        /// charges it. 0 when nothing is charged.</summary>
        public static long TripFee(double feeRate, IDictionary<string, double> weights, double liters,
            SpatialNode source, WorldModel world, FactionTuning t)
        {
            if (feeRate <= 0 || weights == null || liters <= 0) return 0;
            return ForeignMining.Fee((long)OwnerValue(weights, liters, source, world, t), feeRate);
        }

        /// <summary>sum(units x base x ownerScarcity) over the load, units being each ore's volume share
        /// of <paramref name="liters"/> over its litres per unit.</summary>
        private static double OwnerValue(IDictionary<string, double> weights, double liters, SpatialNode source,
            WorldModel world, FactionTuning t)
        {
            IItemVolumeCatalogue volumes = world != null ? world.ItemVolumes : null;
            double value = 0;
            foreach (KeyValuePair<string, double> kv in weights)
            {
                if (kv.Value <= 0) continue;
                long unit = OreUnitPrice(kv.Key, world, t);
                if (unit <= 0) continue;
                value += UnitsOf(kv.Key, kv.Value, liters, volumes) * unit * OwnerScarcity(source, kv.Key, world);
            }
            return value;
        }

        private static double UnitsOf(string invKey, double share, double liters, IItemVolumeCatalogue volumes)
        {
            double litersPerUnit = volumes != null ? volumes.VolumeLitersPerUnit(invKey) : 0;
            return liters * share / (litersPerUnit > 0 ? litersPerUnit : 1.0);
        }

        /// <summary>True when the mix holds ice and <paramref name="dest"/> is under its reserve
        /// target for any gas the faction keeps a fuel reserve of.</summary>
        public static bool IceForFuel(IDictionary<string, double> weights, SpatialNode dest, string factionTag,
            WorldModel world, FactionTuning t)
        {
            if (weights == null || dest == null || world == null) return false;
            bool ice = false;
            foreach (KeyValuePair<string, double> kv in weights)
                if (kv.Value > 0 && FuelMarket.IsIceKey(kv.Key, t)) { ice = true; break; }
            if (!ice) return false;
            foreach (string key in world.FuelReserveKeys(factionTag))
            {
                ItemKind kind;
                if (!world.TryGetInventoryItemKind(key, out kind)
                    || (kind != ItemKind.Hydrogen && kind != ItemKind.Oxygen)) continue;
                long held;
                dest.Inventory.TryGetValue(key, out held);
                if (held < FuelReserve.TargetStock(dest, key, world.UtcNow, t)) return true;
            }
            return false;
        }

        /// <summary>Why <paramref name="miner"/> will not send a trip to <paramref name="source"/>,
        /// judged before a hull is chosen, or null when it may. <c>banned</c>, <c>over_limit</c> (player:
        /// fee to value above the leader's limit) or <c>unprofitable</c> (NPC: the fee alone at or above
        /// the ore's value at the destination). <paramref name="ratio"/> is the fee-to-value ratio it
        /// judged, NaN when not computed.</summary>
        public static string Refusal(FactionState miner, FactionState owner, SpatialNode source, SpatialNode dest,
            IDictionary<string, double> weights, WorldModel world, FactionTuning t, out double ratio)
        {
            ratio = double.NaN;
            if (miner == null || source == null || !ForeignMining.IsForeign(source, miner.Tag)) return null;
            if (miner.ForeignDepositsBanned) return "banned";
            if (owner == null) return null;   // closed or unknown owner is the extraction gate's call
            double rate = ForeignMining.FeeRate(owner, miner.Tag, t);
            ratio = FeeToValue(rate, weights, source, dest, world, t);
            if (IceForFuel(weights, dest, miner.Tag, world, t)) return null;
            if (miner.IsPlayerFaction)
                return miner.ForeignFeeToValueLimit.HasValue && ratio > miner.ForeignFeeToValueLimit.Value
                    ? "over_limit" : null;
            return ratio >= 1.0 ? "unprofitable" : null;
        }

        /// <summary>The NPC test once the hull and load are known: <c>unprofitable</c> when the fee on
        /// <paramref name="liters"/> plus <paramref name="fuelCredits"/> plus <paramref name="timeCredits"/>
        /// (the trip's hours at what the hull earns on the faction's own deposits,
        /// <see cref="MineYield.TimeCredits"/>) is at or above the load's value at
        /// <paramref name="dest"/>, otherwise null. A player miner, a ban (judged earlier by
        /// <see cref="Refusal"/>) and ice for fuel are never refused here.</summary>
        public static string TripRefusal(FactionState miner, FactionState owner, SpatialNode source, SpatialNode dest,
            IDictionary<string, double> weights, double liters, double fuelCredits, WorldModel world, FactionTuning t,
            out double ratio, double timeCredits = 0)
        {
            ratio = double.NaN;
            if (miner == null || owner == null || miner.IsPlayerFaction) return null;
            if (source == null || !ForeignMining.IsForeign(source, miner.Tag)) return null;
            double rate = ForeignMining.FeeRate(owner, miner.Tag, t);
            ratio = CostToValue(rate, weights, liters, Math.Max(0, fuelCredits) + Math.Max(0, timeCredits),
                source, dest, world, t);
            if (IceForFuel(weights, dest, miner.Tag, world, t)) return null;
            return ratio >= 1.0 ? "unprofitable" : null;
        }

        /// <summary>Base value of one unit of an ore key, falling back to its kind.</summary>
        public static long OreUnitPrice(string invKey, WorldModel world, FactionTuning t)
        {
            long unit = world != null && world.PriceCatalogue != null ? world.PriceCatalogue.BasePrice(invKey) : 0;
            ItemKind kind;
            if (unit <= 0 && world != null && t != null && world.TryGetInventoryItemKind(invKey, out kind))
                unit = t.FallbackFor(kind);
            return unit;
        }
    }

    /// <summary>What a Mine hull's time is worth to its faction: the value its trips to the faction's
    /// own deposits deliver per hull-hour, measured at each delivery as value at the destination
    /// (base x scarcity there, before the load lands) over the hours since dispatch, and kept as a
    /// moving average on <see cref="FactionState.MineYieldPerHullHour"/>. A foreign trip has to beat
    /// it (<see cref="ForeignTripPolicy.TripRefusal"/>).</summary>
    public static class MineYield
    {
        /// <summary>Folds one delivery into the faction's average. Ignored when nothing of value
        /// arrived or the trip's start is unknown (reloaded after a restart).</summary>
        public static void Record(FactionState st, double deliveredValue, double hours, FactionTuning t)
        {
            if (st == null || t == null || deliveredValue <= 0 || hours <= 0) return;
            double sample = deliveredValue / Math.Max(hours, 1.0 / 60.0);
            double w = t.MineYieldEmaWeight > 0 && t.MineYieldEmaWeight <= 1 ? t.MineYieldEmaWeight : 0.2;
            st.MineYieldPerHullHour = st.MineYieldPerHullHour <= 0
                ? sample
                : st.MineYieldPerHullHour + w * (sample - st.MineYieldPerHullHour);
        }

        /// <summary>Value at <paramref name="dest"/> of <paramref name="cargo"/> scaled by
        /// <paramref name="ratio"/>, read before it is added to the node.</summary>
        public static double ValueAt(SpatialNode dest, IDictionary<string, long> cargo, double ratio,
            WorldModel world, FactionTuning t)
        {
            if (dest == null || cargo == null || world == null) return 0;
            double value = 0;
            foreach (KeyValuePair<string, long> kv in cargo)
            {
                long qty = (long)(kv.Value * ratio);
                if (qty <= 0) continue;
                long unit = ForeignTripPolicy.OreUnitPrice(kv.Key, world, t);
                if (unit <= 0) continue;
                double s = world.PriceOracle != null ? world.PriceOracle.ScarcityMultiplier(dest.Id, kv.Key) : 1.0;
                value += (double)ItemCredits.For(kv.Key, qty, unit) * (s > 0 ? s : 1.0);
            }
            return value;
        }

        /// <summary>Credits a trip of <paramref name="hours"/> costs the faction in hull time; 0 until
        /// it has measured a delivery.</summary>
        public static double TimeCredits(FactionState st, double hours)
        {
            if (st == null || hours <= 0 || st.MineYieldPerHullHour <= 0) return 0;
            return hours * st.MineYieldPerHullHour;
        }

        /// <summary>A Mine trip's hours, estimated at dispatch: the dwell plus the flight from where the
        /// hull stands through the deposit to the destination (<see cref="FactionTuning.TransitTimeMins"/>).</summary>
        public static double TripHours(double dwellSeconds, double flightKm, FactionTuning t)
        {
            double flightSeconds = t != null && t.FleetSpeedKmPerMin > 0 ? t.TransitTimeMins(flightKm) * 60.0 : 0;
            return Math.Max(0, dwellSeconds + flightSeconds) / 3600.0;
        }
    }
}
