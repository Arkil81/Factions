using Factions.Core;
using Sandbox.Game.Entities;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Whether a cell of a grid lies in the flame-damage capsule of one of that grid's own thrusters
    /// (<see cref="ThrustExhaust"/>), at full thrust. SE's flame damages every block of its own grid in
    /// the capsule except the thruster itself, so a block placed there burns out the first time the
    /// thruster fires (FAC-583).
    ///
    /// <para>The capsule is SE's own: each flame dummy's position, direction and radius from
    /// <c>MyThrust.Flames</c>, scaled by the definition's <c>FlameLengthScale</c> and
    /// <c>FlameDamageLengthScale</c>, in grid-local metres through the block's local matrix. A
    /// thruster whose flames are not loaded is taken as firing along its own forward vector, a cell
    /// wide and three cells long, so an unknown flame still keeps the cell out.</para>
    ///
    /// <para>Game thread only.</para>
    /// </summary>
    internal static class ThrusterExhaustCells
    {
        private const int FallbackCells = 3;

        internal static bool InAnyExhaust(MyCubeGrid grid, Vector3I cell)
        {
            double size = grid.GridSize;
            double half = size * 0.5;
            var center = new Vec3(cell.X * size, cell.Y * size, cell.Z * size);

            foreach (MyThrust thrust in grid.GetFatBlocks<MyThrust>())
            {
                if (thrust == null || thrust.Closed) continue;
                Matrix local = thrust.PositionComp.LocalMatrixRef;
                if (BurnsWithFlames(thrust, ref local, center, half)) return true;
            }
            return false;
        }

        /// <summary>Tests the thruster's own flames, or its forward axis when it has none loaded.</summary>
        private static bool BurnsWithFlames(MyThrust thrust, ref Matrix local, Vec3 center, double half)
        {
            var def = thrust.BlockDefinition;
            int flames = 0;
            // Flames reads an empty list when the model's dummies never loaded.
            foreach (var flame in thrust.Flames)
            {
                flames++;
                if (!flame.HasDamage || def == null) continue;
                Vector3 from = Vector3.Transform(flame.Position, local);
                Vector3 dir = Vector3.TransformNormal(flame.Direction, local);
                if (dir.LengthSquared() < 1e-9f) continue;
                dir.Normalize();
                double length = ThrustExhaust.DamageLength(flame.Radius, def.FlameLengthScale, def.FlameDamageLengthScale);
                double radius = ThrustExhaust.DamageRadius(flame.Radius, def.FlameDamageLengthScale);
                if (ThrustExhaust.TouchesCube(ToVec3(from), ToVec3(dir), length, radius, center, half)) return true;
            }
            if (flames > 0) return false;

            // No flame data: the thruster's forward vector is its exhaust direction.
            Vector3 axis = Base6Directions.GetVector(thrust.Orientation.Forward);
            Vector3 origin = local.Translation;
            double size = thrust.CubeGrid.GridSize;
            return ThrustExhaust.TouchesCube(ToVec3(origin), ToVec3(axis), FallbackCells * size, 0.4 * size, center, half);
        }

        private static Vec3 ToVec3(Vector3 v) { return new Vec3(v.X, v.Y, v.Z); }
    }
}
