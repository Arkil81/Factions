using System;

namespace Factions.Core
{
    /// <summary>
    /// Where a thruster's flame does damage, in the terms SE uses (<c>MyThrust.GetDamageCapsuleLine</c>,
    /// <c>DamageGrid</c>): a capsule that starts at the flame dummy and runs along its direction. SE
    /// damages every block of the thruster's own grid inside it except the thruster itself, so a block
    /// added to a hull must not be put there (FAC-583: an RC injected behind the Rhino miner's main
    /// engines burned out within seconds of every launch).
    ///
    /// <para>The capsule is sized at full thrust, the longest flame the thruster can make:
    /// <c>ThrustLengthRand</c> peaks at <c>10 × FlameLengthScale</c>.</para>
    /// </summary>
    public static class ThrustExhaust
    {
        /// <summary>SE's <c>ThrustLengthRand</c> at full strength, before the definition's scale.</summary>
        public const double FullThrustLength = 10.0;

        /// <summary>Length of the damage capsule's axis at full thrust. SE takes
        /// <c>h = ThrustLengthRand × r × 0.5 × FlameDamageLengthScale</c> and runs the axis
        /// <c>2h − r</c> when <c>h &gt; r</c>; otherwise the capsule is a sphere at the flame.</summary>
        public static double DamageLength(double flameRadius, double flameLengthScale, double damageLengthScale)
        {
            double h = FullThrustLength * flameLengthScale * flameRadius * 0.5 * damageLengthScale;
            return h > flameRadius ? 2 * h - flameRadius : 0;
        }

        /// <summary>The capsule's radius: SE's <c>Radius × FlameDamageLengthScale</c>.</summary>
        public static double DamageRadius(double flameRadius, double damageLengthScale)
        {
            return flameRadius * damageLengthScale;
        }

        /// <summary>Whether the capsule from <paramref name="from"/> along unit <paramref name="dir"/>
        /// for <paramref name="length"/>, of <paramref name="radius"/>, reaches the axis-aligned cube
        /// centred on <paramref name="center"/> with half-side <paramref name="half"/>. Exact: the
        /// distance from a point on the axis to the cube is convex along the axis, so its minimum is
        /// found by ternary search.</summary>
        public static bool TouchesCube(Vec3 from, Vec3 dir, double length, double radius, Vec3 center, double half)
        {
            if (length <= 0) return DistanceToCube(from, center, half) <= radius;
            double lo = 0, hi = length;
            for (int i = 0; i < 60 && hi - lo > 1e-6; i++)
            {
                double a = lo + (hi - lo) / 3, b = hi - (hi - lo) / 3;
                if (DistanceToCube(At(from, dir, a), center, half) <= DistanceToCube(At(from, dir, b), center, half)) hi = b;
                else lo = a;
            }
            return DistanceToCube(At(from, dir, (lo + hi) / 2), center, half) <= radius;
        }

        private static Vec3 At(Vec3 from, Vec3 dir, double t)
        {
            return new Vec3(from.X + dir.X * t, from.Y + dir.Y * t, from.Z + dir.Z * t);
        }

        private static double DistanceToCube(Vec3 p, Vec3 c, double half)
        {
            double dx = Math.Max(0, Math.Abs(p.X - c.X) - half);
            double dy = Math.Max(0, Math.Abs(p.Y - c.Y) - half);
            double dz = Math.Max(0, Math.Abs(p.Z - c.Z) - half);
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
