using System;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// The shock engine's rolls (docs/world-shocks.md, Trigger model): a uniform 0..1 value fixed by the
    /// engine's seed, a beat index and a purpose string, hashed with <see cref="WorldRecipe.StableHash"/>
    /// and finished with a 32-bit avalanche mix, as <see cref="Resurgence"/> hashes a node and the clock.
    /// Nothing is drawn from the world's or any brain's random stream.
    /// </summary>
    public static class ShockRoll
    {
        /// <summary>A value in [0, 1) fixed by the three arguments; the same in every process.</summary>
        public static double Unit(int seed, long beat, string purpose)
        {
            int h = WorldRecipe.StableHash(seed.ToString(CultureInfo.InvariantCulture) + "|"
                                           + beat.ToString(CultureInfo.InvariantCulture) + "|" + (purpose ?? ""));
            unchecked
            {
                uint x = (uint)h;
                x ^= x >> 16; x *= 0x85ebca6bU;
                x ^= x >> 13; x *= 0xc2b2ae35U;
                x ^= x >> 16;
                return x / 4294967296.0;
            }
        }

        /// <summary>The beat index of <paramref name="now"/>: whole beats since the epoch.</summary>
        public static long BeatIndex(DateTime now, FactionTuning t)
        {
            long beatTicks = TimeSpan.FromMinutes(Math.Max(1.0, t != null ? t.ShockBeatMinutes : 30.0)).Ticks;
            return now.Ticks / beatTicks;
        }

        /// <summary>A value in [<paramref name="lo"/>, <paramref name="hi"/>] at position
        /// <paramref name="u"/>.</summary>
        public static double Between(double lo, double hi, double u)
        {
            if (hi < lo) { double s = lo; lo = hi; hi = s; }
            return lo + (hi - lo) * u;
        }
    }
}
