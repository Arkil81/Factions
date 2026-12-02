using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Tests that flip a <see cref="FeatureSwitch"/>, and the registry test that reads every
    /// switch's boot state. The switches are per-process statics, so these run apart from the whole
    /// suite, as <see cref="DebugTracesCollection"/> does for the debug traces.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class FeatureSwitchCollection
    {
        public const string Name = "FeatureSwitch per-process statics";
    }
}
