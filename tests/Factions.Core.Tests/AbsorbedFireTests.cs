using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class AbsorbedFireTests
    {
        [Fact]
        public void AShieldThatTookTheWholeHit_AbsorbedAllOfIt()
        {
            Assert.Equal(120.0, AbsorbedFire.Of(120, 0, 77, "Bullet"));
        }

        [Fact]
        public void AShieldThatCollapsedMidHit_AbsorbedOnlyWhatDidNotReachTheBlock()
        {
            Assert.Equal(90.0, AbsorbedFire.Of(120, 30, 77, "Rocket"));
        }

        [Fact]
        public void AHitNothingTookAnythingOff_AbsorbedNothing()
        {
            Assert.Equal(0.0, AbsorbedFire.Of(120, 120, 77, "Bullet"));
        }

        [Fact]
        public void AHandlerThatRaisedTheHit_IsNotNegativeAbsorption()
        {
            Assert.Equal(0.0, AbsorbedFire.Of(100, 150, 77, "Explosion"));
        }

        [Fact]
        public void AHitWithNoAttacker_IsNotFire()
        {
            Assert.Equal(0.0, AbsorbedFire.Of(120, 0, 0, "Bullet"));
        }

        [Theory]
        [InlineData("Deformation")]
        [InlineData("Weld")]
        [InlineData("Environment")]
        public void ACollisionOrAWeldZeroedByAnotherMod_IsNotFire(string type)
        {
            Assert.Equal(0.0, AbsorbedFire.Of(120, 0, 77, type));
        }
    }
}
