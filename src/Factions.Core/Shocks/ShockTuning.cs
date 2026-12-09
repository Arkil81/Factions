namespace Factions.Core
{
    /// <summary>
    /// The shock engine's tuning keys (docs/world-shocks.md, Tuning). Kept beside the engine rather than
    /// in the main <see cref="FactionTuning"/> body so the shock slices touch one file. Every key has its
    /// default as an initialiser: a <c>tuning.json</c> without the key reads the real value, and a new
    /// key needs no <see cref="TuneVersion"/> gate.
    ///
    /// <para>Indicator weights and bands, per-kind rates, envelopes and channel clamps are editorial and
    /// live in <see cref="StagnationIndicators"/>, <see cref="ShockDefinitions"/> and
    /// <see cref="ShockChannels"/>, not here.</para>
    /// </summary>
    public sealed partial class FactionTuning
    {
        /// <summary>Minutes between shock beats: how often the index is sampled and the engine decides.</summary>
        public double ShockBeatMinutes = 30.0;

        /// <summary>Hours of beats the indicator window covers.</summary>
        public double ShockWindowHours = 72.0;

        /// <summary>A stagnation index above this earns tension at the full rate.</summary>
        public double ShockTriggerIndex = 0.6;

        /// <summary>A turbulence index above this forbids a shock and trips a breaker.</summary>
        public double ShockTurbulenceLine = 0.6;

        /// <summary>Onsets per week earned whatever the stagnation index reads.</summary>
        public double ShockBackgroundPerWeek = 0.5;

        /// <summary>Most shocks active at once, brewing ones included.</summary>
        public int ShockMaxActive = 2;

        /// <summary>Hours between onsets, and after arming.</summary>
        public double ShockMinGapHours = 24.0;

        /// <summary>Days after the engine first steps on a world before any shock.</summary>
        public double ShockWarmupDays = 3.0;

        /// <summary>Days before a faction may be hit again, or receive another grant.</summary>
        public double ShockFactionCooldownDays = 7.0;

        /// <summary>A faction with this many nodes or fewer is never a harmful target.</summary>
        public int ShockMinNodes = 3;

        /// <summary>Past shocks kept in <c>shocks.json</c>.</summary>
        public int ShockHistoryCap = 60;

        /// <summary>One dial over every peak factor's distance from identity.</summary>
        public double ShockMagnitudeScale = 1.0;

        /// <summary>A fleet grant lifts the recipient to at most this fraction of the roster's median fleet
        /// strength.</summary>
        public double ShockFleetGrantToMedian = 1.0;

        /// <summary>Most hulls one fleet grant places.</summary>
        public int ShockFleetGrantMaxHulls = 8;

        /// <summary>A cash grant is at most this share of the money supply.</summary>
        public double ShockCashGrantSupplyShare = 0.01;
    }
}
