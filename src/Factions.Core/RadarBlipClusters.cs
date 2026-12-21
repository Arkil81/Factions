using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One dot of a Resource Radar 360 screen: the ore name, its screen offset in the mod's UI
    /// units (the disc is <see cref="RadarBlipClusters.UiRadius"/> units across its radius), its flat
    /// distance in metres and how many sampled cells it stands for.</summary>
    public struct RadarBlip
    {
        public string Name;
        public float X;
        public float Y;
        public double Distance;
        public int Count;

        public RadarBlip(string name, float x, float y, double distance)
        {
            Name = name;
            X = x;
            Y = y;
            Distance = distance;
            Count = 1;
        }
    }

    /// <summary>
    /// Folds a 360 ping's sampled ore cells into the dots its screen can show (FAC-717).
    ///
    /// <para>The mod sends one dot per ore cell it found, with no limit, as one XML document serialised
    /// on the game thread and sent to every player. On ore-rich ground that is the 80 s hang. Cells of one
    /// ore whose dots touch on screen are one deposit as far as the player can see, so they become one
    /// dot: the cell nearest the ship, which is where the player would fly to. The mod already did this for
    /// ice alone, as one "Ice Lake" dot once 50 cells were found; that name is kept for an ice deposit of
    /// that size.</para>
    /// </summary>
    public static class RadarBlipClusters
    {
        /// <summary>The mod's screen radius in UI units (<c>UiRadius = 100f</c>).</summary>
        public const float UiRadius = 100f;

        /// <summary>One dot's width in UI units on the largest stock surface: the client draws 9 px dots
        /// on a disc of radius 0.42 x 512 px = 215 px, which is 100 units, so a dot is 4.2 units.</summary>
        public const float DotUnits = 9f * UiRadius / (0.42f * 512f);

        /// <summary>The mod's own ice threshold: 50 or more ice cells became one "Ice Lake".</summary>
        public const int IceLakeCells = 50;
        public const string IceLakeName = "Ice Lake";

        /// <summary>The most dots one ping sends, nearest first. A 360 screen with this many dots on it is
        /// already solid colour; the bound is on the packet, not on what the ground holds.</summary>
        public const int MaxDots = 256;

        /// <summary>Clusters <paramref name="raw"/> per ore, by touching <paramref name="dotUnits"/>
        /// squares, and returns at most <paramref name="maxDots"/> dots, nearest first. With
        /// <paramref name="iceLakes"/>, a cluster of an ice ore of at least <see cref="IceLakeCells"/>
        /// cells is named <see cref="IceLakeName"/>, as the mod's planet ping names it.</summary>
        public static List<RadarBlip> Cluster(IList<RadarBlip> raw, float dotUnits, int maxDots, bool iceLakes)
        {
            var result = new List<RadarBlip>();
            if (raw == null || raw.Count == 0 || maxDots <= 0) return result;
            if (!(dotUnits > 0)) dotUnits = DotUnits;
            var byName = new Dictionary<string, Dictionary<long, Cell>>(StringComparer.Ordinal);
            for (int i = 0; i < raw.Count; i++)
            {
                RadarBlip b = raw[i];
                string name = b.Name ?? "";
                Dictionary<long, Cell> cells;
                if (!byName.TryGetValue(name, out cells)) byName[name] = cells = new Dictionary<long, Cell>();
                int cx = (int)Math.Floor(b.X / dotUnits), cy = (int)Math.Floor(b.Y / dotUnits);
                long key = Key(cx, cy);
                Cell cell;
                int count = b.Count > 0 ? b.Count : 1;
                if (cells.TryGetValue(key, out cell))
                {
                    cell.Count += count;
                    if (b.Distance < cell.Nearest.Distance) cell.Nearest = b;
                    cells[key] = cell;
                }
                else cells[key] = new Cell { X = cx, Y = cy, Count = count, Nearest = b };
            }
            var names = new List<string>(byName.Keys);
            names.Sort(StringComparer.Ordinal);
            var stack = new Stack<long>();
            var visited = new HashSet<long>();
            foreach (string name in names)
            {
                Dictionary<long, Cell> cells = byName[name];
                var keys = new List<long>(cells.Keys);
                keys.Sort();
                visited.Clear();
                foreach (long seed in keys)
                {
                    if (!visited.Add(seed)) continue;
                    stack.Push(seed);
                    RadarBlip best = cells[seed].Nearest;
                    int total = 0;
                    while (stack.Count > 0)
                    {
                        Cell c = cells[stack.Pop()];
                        total += c.Count;
                        if (c.Nearest.Distance < best.Distance) best = c.Nearest;
                        for (int dx = -1; dx <= 1; dx++)
                            for (int dy = -1; dy <= 1; dy++)
                            {
                                if (dx == 0 && dy == 0) continue;
                                long nk = Key(c.X + dx, c.Y + dy);
                                if (cells.ContainsKey(nk) && visited.Add(nk)) stack.Push(nk);
                            }
                    }
                    best.Name = name;
                    best.Count = total;
                    if (iceLakes && total >= IceLakeCells && name.IndexOf("Ice", StringComparison.Ordinal) >= 0)
                        best.Name = IceLakeName;
                    result.Add(best);
                }
            }
            result.Sort((a, b) =>
            {
                int d = a.Distance.CompareTo(b.Distance);
                return d != 0 ? d : string.CompareOrdinal(a.Name, b.Name);
            });
            if (result.Count > maxDots) result.RemoveRange(maxDots, result.Count - maxDots);
            return result;
        }

        private struct Cell
        {
            public int X;
            public int Y;
            public int Count;
            public RadarBlip Nearest;
        }

        private static long Key(int x, int y)
        {
            return ((long)x << 32) | (uint)y;
        }
    }
}
