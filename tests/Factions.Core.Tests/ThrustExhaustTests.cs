using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Covers <see cref="ThrustExhaust"/>: SE's flame-damage capsule and whether a grid cell
    /// lies in it. The geometry is the Rhino miner's (FAC-583): large grid, 2.5 m cells, a main
    /// thruster at cell (0,1,4) firing +Z through the z=5 row where an RC was being injected.</summary>
    public class ThrustExhaustTests
    {
        private const double Cell = 2.5, Half = Cell / 2;
        private static Vec3 CellCenter(int x, int y, int z) => new Vec3(x * Cell, y * Cell, z * Cell);

        // Flame dummy on the thruster's exhaust face, pointing +Z.
        private static readonly Vec3 Nozzle = new Vec3(0, 1 * Cell, 4 * Cell + Half);
        private static readonly Vec3 PlusZ = new Vec3(0, 0, 1);
        private const double FlameRadius = 0.9;

        private static bool Burns(Vec3 cell, double lengthScale = 1.0, double damageScale = 0.6)
        {
            return ThrustExhaust.TouchesCube(Nozzle, PlusZ,
                ThrustExhaust.DamageLength(FlameRadius, lengthScale, damageScale),
                ThrustExhaust.DamageRadius(FlameRadius, damageScale), cell, Half);
        }

        [Fact]
        public void TheCellDirectlyBehindTheNozzleIsInTheExhaust()
        {
            Assert.True(Burns(CellCenter(0, 1, 5)));
        }

        [Fact]
        public void TheFullThrustFlameReachesSeveralCellsBack()
        {
            // 10 × 1.0 × 0.9 × 0.5 × 0.6 = 2.7 m half-length, axis 2·2.7 − 0.9 = 4.5 m from the nozzle.
            Assert.Equal(4.5, ThrustExhaust.DamageLength(FlameRadius, 1.0, 0.6), 6);
            Assert.True(Burns(CellCenter(0, 1, 6)));
            Assert.False(Burns(CellCenter(0, 1, 8)));
        }

        [Fact]
        public void CellsBesideOrAheadOfTheNozzleAreClear()
        {
            Assert.False(Burns(CellCenter(1, 1, 5)));   // the neighbouring column: 1.25 m off the axis's reach
            Assert.False(Burns(CellCenter(2, 1, 5)));
            Assert.False(Burns(CellCenter(0, 1, 3)));   // in front of the thruster
            Assert.False(Burns(CellCenter(0, 2, 5)));
        }

        [Fact]
        public void AWideFlameReachesTheNeighbouringColumn()
        {
            // Radius 0.9 × 2.0 = 1.8 m clears the 1.25 m gap to the next column.
            Assert.True(Burns(CellCenter(1, 1, 5), 1.0, 2.0));
        }

        [Fact]
        public void AShortFlameIsASphereAtTheNozzle()
        {
            // h = 10 × 0.1 × 0.9 × 0.5 × 0.6 = 0.27 m <= r, so SE uses no axis at all.
            Assert.Equal(0.0, ThrustExhaust.DamageLength(FlameRadius, 0.1, 0.6), 6);
            Assert.True(Burns(CellCenter(0, 1, 5), 0.1, 0.6));    // touches the face the nozzle sits on
            Assert.False(Burns(CellCenter(0, 1, 6), 0.1, 0.6));
        }
    }
}
