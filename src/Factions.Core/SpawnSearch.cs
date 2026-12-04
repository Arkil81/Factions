using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Where a fleet hull is tried when it spawns: one candidate per frame, each a little farther out
    /// than the last, and near a planet only above the fleet, away from the planet's centre.
    ///
    /// <para><b>Why one per frame.</b> SE's free-space test (<c>MyEntities.FindFreePlaceCustom</c>) is a
    /// Havok sphere query plus a voxel overlap test per probe, and near a planet each probe also reads
    /// voxels to push the point to the surface (<c>MyPlanet.CorrectSpawnLocation</c>). A blocked
    /// candidate runs SE's whole ring of further probes, and on a planet that ring cannot succeed. Ten
    /// candidates in one frame, half of them in the ground beside a surface station, were frames of
    /// 117-778 ms on production Main (2026-12-04, FAC-589). The spawn is polled every frame anyway, so
    /// a blocked candidate now costs one probe ring and the next frame tries the next.</para>
    ///
    /// <para><b>Why upward.</b> A uniformly random direction from a fleet beside a surface station
    /// points into the planet half the time.</para>
    ///
    /// <para><b>Why outside the safe zone.</b> SE refuses a free place inside a safe zone, and a station's
    /// is a 500 m sphere around the fleet's own position. Starting at 300 m, a third of all spawns on
    /// production Main needed 7-10 candidates, each a 100-240 ms frame (2026-12-04 22:11-22:26Z). The
    /// search starts past every safe zone the fleet is in (<see cref="StartDistanceM"/>).</para>
    /// </summary>
    public static class SpawnSearch
    {
        public const int MaxAttempts = 10;
        public const double MinDistanceM = 300.0;
        public const double MaxDistanceM = 600.0;
        /// <summary>The least a candidate's direction may point along the planet's up: a level one
        /// meets the hills around a surface station.</summary>
        public const double MinElevation = 0.25;
        /// <summary>Clear space past a safe zone's edge and the clearance sphere.</summary>
        public const double ZoneMarginM = 20.0;
        /// <summary>The farthest a search starts, whatever zones the fleet is in.</summary>
        public const double MaxStartM = 2000.0;

        /// <summary>A safe zone as the search sees it: a sphere, centre and radius in metres.</summary>
        public struct Zone
        {
            public Vec3 Center;
            public double RadiusM;
        }

        /// <summary>A search not asked about for this long belongs to a fleet that stopped asking.</summary>
        public const double StaleSeconds = 5.0;

        /// <summary>Distance of attempt <paramref name="attempt"/>: <see cref="MinDistanceM"/> for the
        /// first, <see cref="MaxDistanceM"/> for the last, evenly between.</summary>
        public static double DistanceM(int attempt)
        {
            return DistanceM(attempt, MinDistanceM);
        }

        /// <summary>Distance of attempt <paramref name="attempt"/> for a search starting at
        /// <paramref name="startM"/>: the start for the first, evenly out over the same span.</summary>
        public static double DistanceM(int attempt, double startM)
        {
            int a = Math.Max(0, Math.Min(MaxAttempts - 1, attempt));
            return startM + (MaxDistanceM - MinDistanceM) * a / (MaxAttempts - 1);
        }

        /// <summary>Where the search around <paramref name="at"/> (metres) starts: past every zone that a
        /// sphere of <paramref name="clearanceM"/> at <paramref name="at"/> would touch, whichever way the
        /// candidate points, and never nearer than <see cref="MinDistanceM"/> or farther than
        /// <see cref="MaxStartM"/>.</summary>
        public static double StartDistanceM(Vec3 at, IList<Zone> zones, double clearanceM)
        {
            double start = MinDistanceM;
            if (zones != null)
                for (int i = 0; i < zones.Count; i++)
                {
                    double reach = zones[i].RadiusM + clearanceM;
                    double d = at.DistanceTo(zones[i].Center);
                    if (d < reach) start = Math.Max(start, d + reach + ZoneMarginM);
                }
            return Math.Min(start, MaxStartM);
        }

        /// <summary>The unit direction of attempt <paramref name="attempt"/> for the fleet seeded
        /// <paramref name="seed"/>: random on the sphere, the same every time it is asked. With
        /// <paramref name="up"/> (unit, away from the planet's centre) it is turned into the upper
        /// hemisphere and lifted to at least <see cref="MinElevation"/>.</summary>
        public static Vec3 Direction(int seed, int attempt, Vec3? up)
        {
            var rng = new Random(unchecked(seed * 31 + attempt));
            double cosP = rng.NextDouble() * 2.0 - 1.0;
            double sinP = Math.Sqrt(1.0 - cosP * cosP);
            double theta = rng.NextDouble() * Math.PI * 2.0;
            var d = new Vec3(sinP * Math.Cos(theta), sinP * Math.Sin(theta), cosP);
            if (!up.HasValue) return d;
            Vec3 u = up.Value;
            double along = Dot(d, u);
            if (along < 0) { d = Sub(d, Scale(u, 2 * along)); along = -along; }
            if (along < MinElevation)
            {
                // Keep the bearing, raise the elevation: horizontal part scaled, up part set.
                Vec3 flat = Sub(d, Scale(u, along));
                double flatLen = Math.Sqrt(Dot(flat, flat));
                double horizontal = Math.Sqrt(1.0 - MinElevation * MinElevation);
                d = flatLen > 1e-9
                    ? Add(Scale(flat, horizontal / flatLen), Scale(u, MinElevation))
                    : u;
            }
            return d;
        }

        private static double Dot(Vec3 a, Vec3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        private static Vec3 Add(Vec3 a, Vec3 b) { return new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        private static Vec3 Sub(Vec3 a, Vec3 b) { return new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        private static Vec3 Scale(Vec3 a, double s) { return new Vec3(a.X * s, a.Y * s, a.Z * s); }
    }

    /// <summary>Each fleet's spawn search in progress: the next attempt, and when it was last asked
    /// about. Game thread only.</summary>
    public sealed class SpawnSearchBook
    {
        private sealed class Entry { public int Next; public DateTime Asked; public double Waited; }

        private readonly Dictionary<string, Entry> _byKey = new Dictionary<string, Entry>(StringComparer.Ordinal);
        private readonly List<string> _scratch = new List<string>();

        public int Count { get { return _byKey.Count; } }

        public bool IsSearching(string key) { return key != null && _byKey.ContainsKey(key); }

        /// <summary>Starts a search for <paramref name="key"/>, or keeps the one it has.
        /// <paramref name="waitedSeconds"/> is how long it queued for its spawn slot.</summary>
        public void Start(string key, DateTime now, double waitedSeconds)
        {
            if (key == null || _byKey.ContainsKey(key)) return;
            _byKey[key] = new Entry { Next = 0, Asked = now, Waited = waitedSeconds };
        }

        /// <summary>How long the search's spawn queued for its slot; 0 with no search.</summary>
        public double Waited(string key)
        {
            Entry e;
            return key != null && _byKey.TryGetValue(key, out e) ? e.Waited : 0;
        }

        /// <summary>The attempt to try now for <paramref name="key"/>, counting it; -1 when it has
        /// none left or no search.</summary>
        public int TakeAttempt(string key, DateTime now)
        {
            Entry e;
            if (key == null || !_byKey.TryGetValue(key, out e)) return -1;
            e.Asked = now;
            if (e.Next >= SpawnSearch.MaxAttempts) return -1;
            return e.Next++;
        }

        public void Finish(string key)
        {
            if (key != null) _byKey.Remove(key);
        }

        /// <summary>Takes out and returns every search not asked about for
        /// <see cref="SpawnSearch.StaleSeconds"/>; the caller releases what each held.</summary>
        public List<string> TakeStale(DateTime now)
        {
            _scratch.Clear();
            foreach (KeyValuePair<string, Entry> kv in _byKey)
                if ((now - kv.Value.Asked).TotalSeconds >= SpawnSearch.StaleSeconds) _scratch.Add(kv.Key);
            for (int i = 0; i < _scratch.Count; i++) _byKey.Remove(_scratch[i]);
            return _scratch;
        }
    }
}
