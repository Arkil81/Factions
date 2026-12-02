using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class StationOwnerRespawnTests
    {
        [Theory]
        [InlineData("METC", "NBS", true, false, OwnerRespawn.Respawn)]
        [InlineData("METC", "NBS", true, true, OwnerRespawn.Hold)]
        [InlineData("METC", "NBS", false, false, OwnerRespawn.Keep)]
        [InlineData("METC", "NBS", false, true, OwnerRespawn.Keep)]
        [InlineData("NBS", "NBS", true, false, OwnerRespawn.Keep)]
        [InlineData("nbs", "NBS", true, false, OwnerRespawn.Keep)]
        [InlineData(null, "NBS", true, false, OwnerRespawn.Keep)]
        [InlineData("METC", null, true, false, OwnerRespawn.Keep)]
        public void ChangedOwnerRespawnsTheStation(string stoodFor, string owner, bool canStand, bool aboard, OwnerRespawn expected)
        {
            Assert.Equal(expected, StationOwnerRespawn.Decide(stoodFor, owner, canStand, aboard));
        }

        [Fact]
        public void HeldNoticeNamesTheNodeAndTheNewOwner()
        {
            string text = StationOwnerRespawn.HeldNotice("N389", "NBS");
            Assert.Contains("N389", text);
            Assert.Contains("NBS", text);
        }
    }
}
