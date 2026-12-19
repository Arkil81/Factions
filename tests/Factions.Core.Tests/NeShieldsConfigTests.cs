using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class NeShieldsConfigTests
    {
        private const string Configured = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<ShieldConfig>\n"
            + "  <!-- comment -->\n  <ShellIntercept>true</ShellIntercept>\n"
            + "  <NpcShieldsEnabled>true</NpcShieldsEnabled>\n  <NpcShieldChance>1</NpcShieldChance>\n"
            + "  <NpcShieldHpMultiplier>1</NpcShieldHpMultiplier>\n  <NpcShieldMinBlocks>30</NpcShieldMinBlocks>\n"
            + "  <NpcShieldExcludeFactions></NpcShieldExcludeFactions>\n</ShieldConfig>\n";

        [Fact]
        public void TheTestWorldsFile_ReadsAsConfigured()
        {
            NeShieldsConfig c = NeShieldsConfig.Parse(Configured);
            Assert.NotNull(c);
            Assert.True(c.NpcShieldsEnabled);
            Assert.Equal(1.0, c.EffectiveChance);
            Assert.Equal(1.0, c.EffectiveHpMultiplier);
            Assert.Equal(30, c.NpcShieldMinBlocks);
            Assert.Empty(c.ExcludedTags);
            Assert.Equal("npcShields=on chance=1 hpMultiplier=1 minBlocks=30 exclude=- shellIntercept=on", c.Describe());
        }

        [Fact]
        public void AbsentElements_TakeTheModsDefaults()
        {
            NeShieldsConfig c = NeShieldsConfig.Parse("<ShieldConfig/>");
            Assert.NotNull(c);
            Assert.False(c.NpcShieldsEnabled);
            Assert.Equal(0.75, c.EffectiveChance);
            Assert.Equal(0.5, c.EffectiveHpMultiplier);
            Assert.True(c.ShellIntercept);
        }

        [Theory]
        [InlineData("1.5", 1.0)]
        [InlineData("-1", 0.0)]
        [InlineData("0.25", 0.25)]
        public void Chance_IsClampedToZeroToOne(string raw, double expected)
        {
            NeShieldsConfig c = NeShieldsConfig.Parse("<ShieldConfig><NpcShieldChance>" + raw + "</NpcShieldChance></ShieldConfig>");
            Assert.Equal(expected, c.EffectiveChance);
        }

        [Theory]
        [InlineData("0", 0.5)]
        [InlineData("-2", 0.5)]
        [InlineData("2", 2.0)]
        public void AMultiplierNotAboveZero_ReadsAsHalf(string raw, double expected)
        {
            NeShieldsConfig c = NeShieldsConfig.Parse("<ShieldConfig><NpcShieldHpMultiplier>" + raw + "</NpcShieldHpMultiplier></ShieldConfig>");
            Assert.Equal(expected, c.EffectiveHpMultiplier);
        }

        [Fact]
        public void ExcludedTags_AreTrimmedAndBlanksDropped()
        {
            NeShieldsConfig c = NeShieldsConfig.Parse("<ShieldConfig><NpcShieldExcludeFactions> SPRT, ,FCTM </NpcShieldExcludeFactions></ShieldConfig>");
            Assert.Equal(new[] { "SPRT", "FCTM" }, c.ExcludedTags);
            Assert.Contains("exclude=SPRT,FCTM", c.Describe());
        }

        [Theory]
        [InlineData("")]
        [InlineData("not xml")]
        [InlineData("<OtherRoot/>")]
        [InlineData("<ShieldConfig><NpcShieldChance>0,75</NpcShieldChance></ShieldConfig>")]
        [InlineData("<ShieldConfig><NpcShieldsEnabled>yes</NpcShieldsEnabled></ShieldConfig>")]
        public void AFileTheModCannotRead_IsNull(string xml)
        {
            Assert.Null(NeShieldsConfig.Parse(xml));
        }
    }
}
