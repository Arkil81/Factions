using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// A player faction's rules for paying to mine other factions' deposits, beyond the leader's ban and
    /// fee-to-value limit (<see cref="ForeignTripPolicy"/>):
    /// <list type="bullet">
    /// <item>The fee budget: foreign mining fees over the trailing window may not exceed a share of what
    /// the faction EARNED in the same hours. Both sums come from the faction's own money ledger, so the
    /// budget survives a restart and reads the same numbers the treasury window shows.</item>
    /// <item>The stockpile limit: a foreign trip is skipped when most of its load is ore the
    /// destination already holds at or over the leader's limit.</item>
    /// </list>
    /// NPC miners have neither; their foreign trips answer to <see cref="ForeignTripPolicy.TripRefusal"/>.
    /// </summary>
    public static class ForeignFeeBudget
    {
        /// <summary>Ledger causes that count as earned income when positive. Rescue money (grants,
        /// loans, the insolvency floor, restoration, resurgence), members' own money, operator
        /// adjustments, refunds and gifts are not earnings and never fund foreign fees.</summary>
        private static readonly HashSet<MoneyCause> Earned = new HashSet<MoneyCause>
        {
            MoneyCause.TradeSettlement,
            MoneyCause.Procurement,
            MoneyCause.BankPurchase,
            MoneyCause.StoreSale,
            MoneyCause.StorePurchase,
            MoneyCause.MiningFee,
            MoneyCause.RaidLoot,
            MoneyCause.Salvage,
            MoneyCause.Repair,
            MoneyCause.Expedite,
            MoneyCause.Refuel,
            MoneyCause.Rearm,
            MoneyCause.Gear,
            MoneyCause.ShipSale,
            MoneyCause.DesignFee,
            MoneyCause.NodeSale,
            MoneyCause.Contract,
            MoneyCause.Bounty,
            MoneyCause.Toll,
        };

        /// <summary>Whether a positive row of <paramref name="cause"/> is earned income.</summary>
        public static bool IsEarned(MoneyCause cause) { return Earned.Contains(cause); }

        /// <summary>The share of earned income this faction may spend on foreign fees.</summary>
        public static double FractionFor(FactionState st, FactionTuning t)
        {
            if (st != null && st.ForeignFeeIncomeFraction.HasValue) return Math.Max(0, st.ForeignFeeIncomeFraction.Value);
            return t != null ? Math.Max(0, t.ForeignFeeIncomeFraction) : 0.5;
        }

        /// <summary>Start of the oldest UTC hour inside the window ending at <paramref name="nowUtc"/>.</summary>
        public static DateTime WindowStart(DateTime nowUtc, FactionTuning t)
        {
            int hours = t != null && t.ForeignFeeBudgetWindowHours > 0 ? t.ForeignFeeBudgetWindowHours : 6;
            return MoneyLedger.HourOf(nowUtc).AddHours(-(hours - 1));
        }

        /// <summary>Earned income in the ledger from <paramref name="fromUtc"/> on: every positive bucket
        /// of an earned cause. A negative bucket of the same cause is a spend, not negative income.</summary>
        public static long EarnedSince(IList<MoneyEntry> ledger, DateTime fromUtc)
        {
            if (ledger == null) return 0;
            long sum = 0;
            for (int i = 0; i < ledger.Count; i++)
            {
                MoneyEntry e = ledger[i];
                if (e.HourUtc < fromUtc || e.Amount <= 0 || !Earned.Contains(e.Cause)) continue;
                sum += e.Amount;
            }
            return sum;
        }

        /// <summary>Foreign mining fees paid from <paramref name="fromUtc"/> on: the negative
        /// <see cref="MoneyCause.MiningFee"/> buckets, as a positive number.</summary>
        public static long FeesPaidSince(IList<MoneyEntry> ledger, DateTime fromUtc)
        {
            if (ledger == null) return 0;
            long sum = 0;
            for (int i = 0; i < ledger.Count; i++)
            {
                MoneyEntry e = ledger[i];
                if (e.HourUtc < fromUtc || e.Cause != MoneyCause.MiningFee || e.Amount >= 0) continue;
                sum -= e.Amount;
            }
            return sum;
        }

        /// <summary>What a new foreign trip may still owe: the share of earned income over the window,
        /// less the fees paid in it and <paramref name="owedInFlight"/>, the fees this faction's
        /// dispatched foreign trips have not paid yet. Negative when already over.</summary>
        public static long Remaining(FactionState st, DateTime nowUtc, long owedInFlight, FactionTuning t)
        {
            if (st == null) return 0;
            DateTime from = WindowStart(nowUtc, t);
            double allowed = FractionFor(st, t) * EarnedSince(st.MoneyLedger, from);
            long cap = allowed >= long.MaxValue ? long.MaxValue : (long)allowed;
            return cap - FeesPaidSince(st.MoneyLedger, from) - Math.Max(0, owedInFlight);
        }

        /// <summary>True when ore keys the leader limited, held at <paramref name="dest"/> at or over
        /// their limit, make up at least half of <paramref name="weights"/> by volume share. Off (false)
        /// when the faction set no limit.</summary>
        public static bool Stockpiled(FactionState st, SpatialNode dest, IDictionary<string, double> weights)
        {
            if (st == null || dest == null || weights == null || st.ForeignStockpileLimits.Count == 0) return false;
            double total = 0, over = 0;
            foreach (KeyValuePair<string, double> kv in weights)
            {
                if (kv.Value <= 0) continue;
                total += kv.Value;
                long limit;
                if (!st.ForeignStockpileLimits.TryGetValue(kv.Key, out limit)) continue;
                long held;
                dest.Inventory.TryGetValue(kv.Key, out held);
                if (held >= limit) over += kv.Value;
            }
            return total > 0 && over * 2 >= total;
        }
    }
}
