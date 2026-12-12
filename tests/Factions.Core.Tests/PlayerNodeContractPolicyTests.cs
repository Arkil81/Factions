using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The faction type a player faction's stations generate contract boards as: Trader by
    /// default, and nothing for a name SE never generates contracts for.</summary>
    public sealed class PlayerNodeContractPolicyTests
    {
        [Fact]
        public void TheDefaultIsTrader()
        {
            Assert.Equal("Trader", new FactionTuning().PlayerNodeContractFactionType);
            Assert.Equal("Trader", PlayerNodeContractPolicy.Resolve(new FactionTuning().PlayerNodeContractFactionType));
        }

        [Fact]
        public void AConfiguredTypeIsTrimmed()
        {
            Assert.Equal("Military", PlayerNodeContractPolicy.Resolve("  Military "));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("None")]
        [InlineData("none")]
        [InlineData("PlayerMade")]
        [InlineData("playermade")]
        public void ATypeSeNeverGeneratesForLeavesBoardsEmpty(string configured)
        {
            Assert.Null(PlayerNodeContractPolicy.Resolve(configured));
        }
    }
}
