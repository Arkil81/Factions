using System;

namespace Factions.Core
{
    /// <summary>
    /// The word bands a headline may carry in place of a figure. A broadcast never contains a number
    /// (docs/news-broadcasts.md, Disclosure); these are the only resolutions it speaks at.
    /// </summary>
    public static class NewsWords
    {
        /// <summary>A story's age: <c>days</c>, <c>over a week</c>, <c>weeks</c>, <c>months</c>.</summary>
        public static string AgeBand(TimeSpan age)
        {
            double days = age.TotalDays;
            if (days < 7.0) return "days";
            if (days < 14.0) return "over a week";
            if (days < 60.0) return "weeks";
            return "months";
        }

        /// <summary>A share of the world's money on a three-word scale. Below
        /// <paramref name="floor"/> there is no word: such a share is not a story.</summary>
        public static string ShareWord(double share, double floor, double full)
        {
            if (share < floor) return null;
            double mid = (floor + full) / 2.0;
            if (share < mid) return "a large share";
            if (share < full) return "a commanding share";
            return "the lion's share";
        }

        /// <summary>How fast a side is moving: past <see cref="FactionTuning.NewsMomentumStrong"/>
        /// the adverb strengthens.</summary>
        public static string Adverb(bool strong)
        {
            return strong ? "swiftly" : "slowly";
        }

        /// <summary>How many occurrences one queued story stands for, as a word: <c>two</c> to
        /// <c>six</c>, then <c>several</c>.</summary>
        public static string Count(int n)
        {
            switch (n)
            {
                case 1: return "one";
                case 2: return "two";
                case 3: return "three";
                case 4: return "four";
                case 5: return "five";
                case 6: return "six";
                default: return n < 1 ? null : "several";
            }
        }

        private static readonly string[] Tallies =
            { "no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve" };

        /// <summary>A digest's count as a word: exact to <c>twelve</c>, then <c>more than a dozen</c>.</summary>
        public static string Tally(int n)
        {
            return n < 0 ? Tallies[0] : n < Tallies.Length ? Tallies[n] : "more than a dozen";
        }

        /// <summary><c>A</c>, <c>A and B</c>, <c>A, B and C</c>.</summary>
        public static string List(System.Collections.Generic.IList<string> parts)
        {
            if (parts.Count == 0) return "";
            var sb = new System.Text.StringBuilder(parts[0]);
            for (int i = 1; i < parts.Count; i++) sb.Append(i == parts.Count - 1 ? " and " : ", ").Append(parts[i]);
            return sb.ToString();
        }
    }
}
