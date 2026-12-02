using System;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// What the Services Terminal's Refuel says before and after a fill: litres delivered and where the
    /// buyer's tanks stand, never a count of tanks "filled".
    ///
    /// <para>A plan fills sinks in tank order up to the budget, so a funds- or stock-limited fill
    /// tops up one tank part way and leaves the rest untouched. A tank count reads as a promise that
    /// tanks end up full, and the player checks that by looking at their tanks.</para>
    ///
    /// <para>Provenance: FAC-567. A player paid 74,575 credits for 92,526 L and was told "Filled 1
    /// tank" while every tank still read about half full.</para>
    /// </summary>
    public static class RefuelText
    {
        /// <param name="ship">The ship's display name.</param>
        /// <param name="gasName">Lower case: "hydrogen", "oxygen".</param>
        /// <param name="held">Litres in the tanks the plan can fill, before delivery.</param>
        /// <param name="capacity">Those tanks' total capacity in litres.</param>
        /// <param name="fillsAll">The plan fills every one of those tanks.</param>
        public static string Quote(string ship, string gasName, long litres, long credits,
                                   double held, double capacity, bool fillsAll)
        {
            string head = fillsAll
                ? "Fill the " + gasName + " tanks on " + ship + " with " + Num(litres) + " L for "
                  + Num(credits) + " cr?"
                : "Add " + Num(litres) + " L of " + gasName + " to " + ship + " for " + Num(credits)
                  + " cr?";
            long before = Floor(held, capacity);
            long after = fillsAll ? Floor(capacity, capacity) : Floor(held + litres, capacity);
            return head + Environment.NewLine + Capitalise(gasName) + " in your tanks: " + Num(before)
                   + " L to " + Num(after) + " L of " + Num(Floor(capacity, capacity)) + " L ("
                   + Percent(before, capacity, false) + " to " + Percent(after, capacity, fillsAll) + ").";
        }

        /// <param name="held">Litres in those tanks before delivery, as read for the quote.</param>
        public static string Result(string ship, string gasName, long litres, double held, double capacity,
                                    bool fillsAll)
        {
            string head = fillsAll
                ? "Filled the " + gasName + " tanks on " + ship + " with " + Num(litres) + " L."
                : "Added " + Num(litres) + " L of " + gasName + " to " + ship + ".";
            long after = fillsAll ? Floor(capacity, capacity) : Floor(held + litres, capacity);
            return head + Environment.NewLine + Capitalise(gasName) + " in your tanks: " + Num(after)
                   + " L of " + Num(Floor(capacity, capacity)) + " L (" + Percent(after, capacity, fillsAll) + ").";
        }

        /// <summary>Whole percent, rounded down, and never 100% unless the tanks really are full:
        /// 99.6% printed as 100% is the same false claim this class exists to remove.</summary>
        public static string Percent(long litres, double capacity, bool full)
        {
            if (capacity <= 0) return "0%";
            if (full) return "100%";
            int p = (int)Math.Floor(litres * 100.0 / capacity);
            if (p >= 100) p = 99;
            if (p < 0) p = 0;
            return p.ToString(CultureInfo.InvariantCulture) + "%";
        }

        private static long Floor(double litres, double capacity)
        {
            double v = Math.Min(litres, Math.Max(0, capacity));
            return v <= 0 ? 0 : (long)Math.Floor(v);
        }

        private static string Capitalise(string s)
        {
            return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        private static string Num(long value)
        {
            return value.ToString("N0", CultureInfo.InvariantCulture);
        }
    }
}
