using System;

namespace Factions.Core
{
    /// <summary>The holding cost: a charge on treasury held above a faction's own reserve, so idle cash
    /// decays instead of accumulating without bound (docs/economy-territory.md, Hoarding). The money
    /// leaves circulation; the central bank's money-supply controller re-issues it to whoever it buys
    /// from or rescues.</summary>
    public static class HoldingCost
    {
        /// <summary>What <paramref name="elapsedHours"/> of holding costs on <paramref name="treasury"/>
        /// above <paramref name="reserve"/>: the excess times <c>1 - 0.5^(dt / half-life)</c>, with dt
        /// capped at <see cref="FactionTuning.HoldingCostMaxStepHours"/>. Time-proportional, so it does not
        /// depend on how often the income pass runs. Never more than the excess, never negative, and 0
        /// when the half-life is 0 or less.</summary>
        public static long ChargeFor(long treasury, long reserve, double elapsedHours, FactionTuning t)
        {
            if (t == null) return 0;
            double halfLife = t.HoldingCostHalfLifeHours;
            if (halfLife <= 0 || elapsedHours <= 0) return 0;
            long excess = treasury - reserve;
            if (excess <= 0) return 0;

            double dt = elapsedHours;
            if (t.HoldingCostMaxStepHours > 0 && dt > t.HoldingCostMaxStepHours) dt = t.HoldingCostMaxStepHours;
            double fraction = 1.0 - Math.Pow(0.5, dt / halfLife);
            long charge = (long)(excess * fraction);
            if (charge > excess) charge = excess;
            return charge > 0 ? charge : 0;
        }
    }

    /// <summary>One holding-cost charge, for the host's log line.</summary>
    public sealed class HoldingCostCharge
    {
        public string Tag;
        public long Excess;
        public long Charged;
        public long Reserve;

        public string LogLine()
        {
            return "HOLDING_COST " + Tag + " excess=" + Excess + " charged=" + Charged + " reserve=" + Reserve;
        }
    }
}
