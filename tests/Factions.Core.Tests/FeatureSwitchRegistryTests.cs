using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Every feature switch was removed with its off path on 2026-10-09; the registry keeps the
    /// physics diagnostic, which changes what it measures and so must start off, and switches past their
    /// first deploy (AGENTS.md rule 8), which start on. A switch before its first deploy starts off.</summary>
    [Collection(FeatureSwitchCollection.Name)]
    public class FeatureSwitchRegistryTests
    {
        [Fact]
        public void TheRegistry_HoldsTheDiagnosticOff_AndTheDeployedSwitchesOn()
        {
            Assert.Equal(new[] { FeatureSwitch.PhysicsPerWorld, FeatureSwitch.StationVoxels, FeatureSwitch.StationLoot,
                                 FeatureSwitch.FleetTrespass, FeatureSwitch.LearnedCeiling, FeatureSwitch.NexusLeftoverPilot,
                                 FeatureSwitch.ForeignMining, FeatureSwitch.PlayerThreat, FeatureSwitch.SiteRaids,
                                 FeatureSwitch.MinePreemption, FeatureSwitch.FleetHunts,
                                 FeatureSwitch.PlayerHunts, FeatureSwitch.HoldingCost, FeatureSwitch.HoardStrain,
                                 FeatureSwitch.HoldDocked },
                         FeatureSwitch.Known);
            Assert.False(FeatureSwitch.IsOn(FeatureSwitch.PhysicsPerWorld));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.StationVoxels));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.StationLoot));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.FleetTrespass));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.LearnedCeiling));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.NexusLeftoverPilot));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.ForeignMining));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.PlayerThreat));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.SiteRaids));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.MinePreemption));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.FleetHunts));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.PlayerHunts));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.HoldingCost));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.HoardStrain));
            Assert.True(FeatureSwitch.IsOn(FeatureSwitch.HoldDocked));
            Assert.False(FeatureSwitch.Set("rock-shell", true));
            Assert.False(FeatureSwitch.Set("zone-fire", true));
        }
    }
}
