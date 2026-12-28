using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One ore cell of a Resource Radar sector scan, in world metres.</summary>
    public struct RadarPoint
    {
        public readonly double X, Y, Z;
        public readonly string Ore;

        public RadarPoint(double x, double y, double z, string ore)
        {
            X = x; Y = y; Z = z; Ore = ore;
        }
    }

    /// <summary>
    /// The rules of Resource Radar's forward ("sector") space scan on a server (FAC-743): when the planet
    /// scan may hold the cockpit's one scan slot, how often the space scan runs, and which dots it sends.
    /// The mod serialises the dots on the game thread at every scan, so their number is bounded here.
    /// </summary>
    public static class RadarSector
    {
        /// <summary>The planet live scan's longest range (the mod clamps its slider to this).</summary>
        public const double PlanetScanRangeM = 1000;

        /// <summary>Seconds between two space scans for one cockpit. The dots are world positions the client
        /// places every frame, so a moving ship does not need a faster scan.</summary>
        public const double SpaceScanSeconds = 2;

        public const int BlockM = 64;
        public const int MaxDots = 128;

        /// <summary>Whether a planet scan at <paramref name="distanceM"/> from the planet's centre can touch
        /// ground. False leaves the slot to the space scan.</summary>
        public static bool PlanetInReach(double distanceM, double maximumRadiusM)
        {
            return distanceM <= maximumRadiusM + PlanetScanRangeM;
        }

        /// <summary>Whether the mod keeps a live scan result to itself: it takes a session with at most one
        /// player for single-player and does not send. On a dedicated server that player never gets it.</summary>
        public static bool ModWithholds(long players)
        {
            return players <= 1;
        }

        /// <summary>The ores in a scan with their point counts, most first: <c>Ice:20,Iron:3</c>. Empty for none.</summary>
        public static string Tally(List<RadarPoint> points)
        {
            if (points == null || points.Count == 0) return "";
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (RadarPoint p in points)
            {
                string ore = p.Ore ?? "?";
                int n;
                counts.TryGetValue(ore, out n);
                counts[ore] = n + 1;
            }
            var order = new List<KeyValuePair<string, int>>(counts);
            order.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            var parts = new List<string>(order.Count);
            foreach (KeyValuePair<string, int> kv in order) parts.Add(kv.Key + ":" + kv.Value);
            return string.Join(",", parts);
        }

        /// <summary>One point per ore per <see cref="BlockM"/> block, the nearest to the ship, nearest first,
        /// at most <paramref name="max"/>.</summary>
        public static List<RadarPoint> Nearest(List<RadarPoint> points, double cx, double cy, double cz, int max)
        {
            var result = new List<RadarPoint>();
            if (points == null || points.Count == 0 || max <= 0) return result;
            var sorted = new List<KeyValuePair<double, RadarPoint>>(points.Count);
            foreach (RadarPoint p in points)
            {
                double dx = p.X - cx, dy = p.Y - cy, dz = p.Z - cz;
                sorted.Add(new KeyValuePair<double, RadarPoint>(dx * dx + dy * dy + dz * dz, p));
            }
            sorted.Sort((a, b) => a.Key.CompareTo(b.Key));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<double, RadarPoint> kv in sorted)
            {
                RadarPoint p = kv.Value;
                string key = (long)Math.Floor(p.X / BlockM) + "|" + (long)Math.Floor(p.Y / BlockM) + "|" + (long)Math.Floor(p.Z / BlockM) + "|" + p.Ore;
                if (!seen.Add(key)) continue;
                result.Add(p);
                if (result.Count >= max) break;
            }
            return result;
        }
    }
}
