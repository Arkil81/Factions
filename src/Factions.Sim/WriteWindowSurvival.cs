using System;
using System.Collections.Generic;

namespace Factions.Sim
{
    /// <summary>How likely a window of a given length is to pass with no write in it, read off a
    /// measured list of write times rather than an assumed rate: the fraction of window starts, on a
    /// regular stride over the observed span, whose window holds no write. A cycle that commits only
    /// if nothing it read changed while it ran commits with about this probability.
    /// <para>Provenance: FAC-714.</para></summary>
    internal static class WriteWindowSurvival
    {
        /// <summary>The fraction of starts s in [from, to - window], every <paramref name="stride"/>
        /// seconds, with no time t in <paramref name="sortedTimes"/> such that s &lt; t &lt;= s + window.
        /// NaN when the span is shorter than the window.</summary>
        public static double Survival(IList<double> sortedTimes, double from, double to, double window, double stride)
        {
            if (to - window < from || stride <= 0) return double.NaN;
            int starts = 0, clear = 0, j = 0;
            for (double s = from; s <= to - window + 1e-9; s += stride)
            {
                starts++;
                while (j < sortedTimes.Count && sortedTimes[j] <= s) j++;
                if (j >= sortedTimes.Count || sortedTimes[j] > s + window) clear++;
            }
            return starts == 0 ? double.NaN : (double)clear / starts;
        }

        /// <summary>The shortest window, on a <paramref name="resolution"/>-second grid up to
        /// <paramref name="maxWindow"/>, whose survival falls to or below <paramref name="target"/>;
        /// <paramref name="maxWindow"/> when none does.</summary>
        public static double WindowAt(IList<double> sortedTimes, double from, double to, double target,
            double stride, double resolution, double maxWindow)
        {
            for (double w = resolution; w <= maxWindow + 1e-9; w += resolution)
            {
                double s = Survival(sortedTimes, from, to, w, stride);
                if (double.IsNaN(s)) return w;
                if (s <= target) return w;
            }
            return maxWindow;
        }
    }
}
