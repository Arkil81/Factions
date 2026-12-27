using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One ore sample in a voxel map's own voxel coordinates.</summary>
    public struct RadarSample
    {
        public int X, Y, Z;
        public byte Material;

        public RadarSample(int x, int y, int z, byte material) { X = x; Y = y; Z = z; Material = material; }
    }

    /// <summary>
    /// How finely Resource Radar samples an asteroid, and how its samples become deposits (FAC-738).
    ///
    /// <para>The mod's grids are 32 m (ping) and 16 m (live scan). The ring's rocks are 20-90 m across, so on
    /// those grids a rock is one or two samples, or none. Each asteroid is sampled on a grid sized to
    /// itself instead, and the samples of one ore within one <see cref="BlockM"/> block become a single
    /// deposit, so a finer grid does not mean more dots.</para>
    /// </summary>
    public static class RadarDeposits
    {
        public const int BlockM = 64;

        /// <summary>The level of detail an asteroid whose storage is <paramref name="sizeM"/> a side is
        /// sampled at (cells of 2^lod metres, at most 32 a side), or -1 when it is larger than 512 m and the
        /// scan's own grid already resolves it.</summary>
        public static int RockLod(int sizeM)
        {
            if (sizeM <= 128) return 2;
            if (sizeM <= 256) return 3;
            if (sizeM <= 512) return 4;
            return -1;
        }

        /// <summary>One sample per ore per <paramref name="blockM"/> block: the one nearest that ore's mean
        /// position in the block, so it lies on the ore.</summary>
        public static List<RadarSample> Fold(List<RadarSample> samples, int blockM)
        {
            var result = new List<RadarSample>();
            if (samples == null || samples.Count == 0 || blockM <= 0) return result;
            var groups = new Dictionary<long, List<RadarSample>>();
            var order = new List<long>();
            foreach (RadarSample s in samples)
            {
                long key = (((long)(s.X / blockM) * 4096 + s.Y / blockM) * 4096 + s.Z / blockM) * 256 + s.Material;
                List<RadarSample> g;
                if (!groups.TryGetValue(key, out g)) { groups[key] = g = new List<RadarSample>(); order.Add(key); }
                g.Add(s);
            }
            foreach (long key in order)
            {
                List<RadarSample> g = groups[key];
                double mx = 0, my = 0, mz = 0;
                foreach (RadarSample s in g) { mx += s.X; my += s.Y; mz += s.Z; }
                mx /= g.Count; my /= g.Count; mz /= g.Count;
                RadarSample best = g[0];
                double bestD = double.MaxValue;
                foreach (RadarSample s in g)
                {
                    double dx = s.X - mx, dy = s.Y - my, dz = s.Z - mz, d = dx * dx + dy * dy + dz * dz;
                    if (d < bestD) { bestD = d; best = s; }
                }
                result.Add(best);
            }
            return result;
        }
    }
}
