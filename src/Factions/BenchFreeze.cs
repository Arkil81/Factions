using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Factions
{
    /// <summary>
    /// <c>factions bench freeze &lt;seconds&gt; [spin]</c>: holds the game thread for that long, asleep or in a
    /// busy loop, so the stall watchdog's <c>FACTIONS_STALL</c> and <c>FACTIONS_STALL_STACK</c> lines can be
    /// checked against a stall whose frame is known (FAC-688). The server is frozen for every player for
    /// the whole time. Capped below Torch's own 60 s tick timeout. Test server only.
    /// </summary>
    internal static class BenchFreeze
    {
        internal const int MaxSeconds = 45;

        internal const string Usage = "bench freeze: usage 'factions bench freeze <1..45 seconds> [spin]'"
                                      + " (holds the game thread; every player sees the freeze)";

        private static int _sink;

        internal static string Run(string[] t)
        {
            int seconds;
            if (t.Length < 4 || !int.TryParse(t[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds)
                || seconds < 1 || seconds > MaxSeconds)
                return Usage;
            bool spin = t.Length > 4 && t[4] == "spin";

            long t0 = Stopwatch.GetTimestamp();
            if (spin)
            {
                long end = t0 + seconds * Stopwatch.Frequency;
                while (Stopwatch.GetTimestamp() < end) _sink = SpinStep(_sink);
            }
            else
            {
                Thread.Sleep(seconds * 1000);
            }
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            return "bench freeze: held the game thread " + ms.ToString("F0", CultureInfo.InvariantCulture) + " ms ("
                   + (spin ? "spin" : "sleep") + ").";
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int SpinStep(int x)
        {
            for (int i = 0; i < 1000; i++) x = x * 31 + i;
            return x;
        }
    }
}
