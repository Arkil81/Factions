using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Where a planet Salvage contract's wreck lands and what it pays, kept SE-free so it can be tested.
    ///
    /// <para>SE's own generator (<c>MyContractTypeSalvageStrategy</c>, the branch taken when the
    /// definition sets <c>MaxPlanetRange</c>) picks any planet whose centre is within that range of the
    /// station — vanilla content says 3,500 km — and then a random flat point anywhere on that planet's
    /// surface. A station on one body posts wrecks on its neighbours and on its own far side. For a
    /// Factions faction the wreck instead lands on the body whose gravity well holds the station, at a
    /// ground distance of <see cref="FactionTuning.PlanetSalvageMinDistanceKm"/>..<see
    /// cref="FactionTuning.PlanetSalvageMaxDistanceKm"/> from the point below it. A station in no
    /// gravity well posts no planet Salvage; SE's space Salvage types are untouched, so an orbital
    /// station offers both.</para>
    /// </summary>
    public static class PlanetSalvagePolicy
    {
        /// <summary>Nearest a wreck lands, km of ground from the point below the station.</summary>
        public const double DefaultMinDistanceKm = 3.0;

        /// <summary>Farthest a wreck lands, km of ground from the point below the station.</summary>
        public const double DefaultMaxDistanceKm = 15.0;

        /// <summary>Credits per metre of straight-line distance from the station to the wreck: the
        /// rate the "Economy - Same Planet Salvage Contracts" workshop mod (3722462565) ships, against
        /// vanilla content's 0.15.</summary>
        public const double DefaultRewardPerMetre = 3.0;

        /// <summary>Whether the near-station placement replaces SE's. A maximum of zero or less, or a
        /// band that is empty or not finite, leaves SE's own generation in place.</summary>
        public static bool IsEnabled(double minKm, double maxKm)
        {
            return maxKm > 0 && minKm >= 0 && maxKm >= minKm
                && !double.IsNaN(minKm) && !double.IsNaN(maxKm) && !double.IsInfinity(maxKm);
        }

        /// <summary>The body whose gravity well holds <paramref name="stationKm"/>: the one with the
        /// nearest centre among those whose <see cref="PlanetRecord.GravityRadius"/> contains it, so a
        /// station on a moon inside its parent's well gets the moon. Null when no well holds the
        /// station, and bodies refusing surface stations (a gas giant's core) are skipped. Unlike
        /// <see cref="PlanetGeometry.GravityWellPlanet"/> there is no nearest-body fallback: a station
        /// in deep space has no planet under it.</summary>
        public static PlanetRecord HostBody(IEnumerable<PlanetRecord> planets, Vec3 stationKm)
        {
            if (planets == null) return null;
            PlanetRecord best = null;
            double bestDist = double.MaxValue;
            foreach (PlanetRecord p in planets)
            {
                if (p == null || p.GravityRadius <= 0 || p.SurfaceRadius <= 0 || !p.AllowsSurfaceStations) continue;
                double d = stationKm.DistanceTo(p.Center);
                if (d >= p.GravityRadius) continue;
                if (d < bestDist) { best = p; bestDist = d; }
            }
            return best;
        }

        /// <summary>A unit vector from the body's centre to a candidate wreck site: a ground distance
        /// between <paramref name="minKm"/> and <paramref name="maxKm"/> from the point directly below
        /// <paramref name="stationKm"/>, drawn uniformly over that ring's area, at a uniform bearing.
        /// <paramref name="u1"/> and <paramref name="u2"/> are uniform draws in [0, 1). The host scales
        /// it to the body's radius and snaps it to the terrain. On a body too small for the ring the
        /// arc stops at the antipode.</summary>
        public static Vec3 SiteDirection(Vec3 centreKm, double radiusKm, Vec3 stationKm,
                                         double minKm, double maxKm, double u1, double u2)
        {
            Vec3 up = Unit(stationKm.X - centreKm.X, stationKm.Y - centreKm.Y, stationKm.Z - centreKm.Z, new Vec3(1, 0, 0));
            Vec3 east = Unit(Cross(Math.Abs(up.Z) < 0.9 ? new Vec3(0, 0, 1) : new Vec3(0, 1, 0), up), new Vec3(0, 1, 0));
            Vec3 north = Cross(up, east);

            double ground = GroundDistanceKm(minKm, maxKm, u1);
            double angle = radiusKm > 0 ? Math.Min(Math.PI, ground / radiusKm) : 0;
            double bearing = 2 * Math.PI * u2;
            double tx = east.X * Math.Cos(bearing) + north.X * Math.Sin(bearing);
            double ty = east.Y * Math.Cos(bearing) + north.Y * Math.Sin(bearing);
            double tz = east.Z * Math.Cos(bearing) + north.Z * Math.Sin(bearing);
            double c = Math.Cos(angle), s = Math.Sin(angle);
            return Unit(up.X * c + tx * s, up.Y * c + ty * s, up.Z * c + tz * s, up);
        }

        /// <summary>Km of ground on a sphere of <paramref name="radiusKm"/> between the points below
        /// <paramref name="aKm"/> and <paramref name="bKm"/>: the arc their radials subtend.</summary>
        public static double GroundDistanceBetweenKm(Vec3 centreKm, double radiusKm, Vec3 aKm, Vec3 bKm)
        {
            Vec3 a = Unit(aKm.X - centreKm.X, aKm.Y - centreKm.Y, aKm.Z - centreKm.Z, new Vec3(1, 0, 0));
            Vec3 b = Unit(bKm.X - centreKm.X, bKm.Y - centreKm.Y, bKm.Z - centreKm.Z, new Vec3(1, 0, 0));
            double dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z;
            if (dot > 1) dot = 1;
            if (dot < -1) dot = -1;
            return Math.Acos(dot) * radiusKm;
        }

        /// <summary>The ground distance a draw <paramref name="u"/> in [0, 1) maps to: uniform over the
        /// ring's area, so the outer kilometres are not under-sampled.</summary>
        public static double GroundDistanceKm(double minKm, double maxKm, double u)
        {
            if (u < 0) u = 0;
            if (u > 1) u = 1;
            return Math.Sqrt(minKm * minKm + u * (maxKm * maxKm - minKm * minKm));
        }

        /// <summary>SE's planet-Salvage reward with Factions' distance rate:
        /// <c>minimumMoney + distance x perMetre</c>, rounded down to a thousand as SE rounds it.</summary>
        public static long Reward(long minimumMoney, double distanceM, double perMetre)
        {
            if (distanceM < 0 || double.IsNaN(distanceM)) distanceM = 0;
            if (perMetre < 0 || double.IsNaN(perMetre)) perMetre = 0;
            long raw = (long)(minimumMoney + distanceM * perMetre);
            return raw / 1000 * 1000;
        }

        private static Vec3 Cross(Vec3 a, Vec3 b)
        {
            return new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }

        private static Vec3 Unit(Vec3 v, Vec3 fallback)
        {
            return Unit(v.X, v.Y, v.Z, fallback);
        }

        private static Vec3 Unit(double x, double y, double z, Vec3 fallback)
        {
            double len = Math.Sqrt(x * x + y * y + z * z);
            return len < 1e-12 ? fallback : new Vec3(x / len, y / len, z / len);
        }
    }
}
