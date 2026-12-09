namespace Factions.Core
{
    /// <summary>
    /// One measure of how still the world is (docs/world-shocks.md, Indicators). Each reads as a
    /// stillness in 0..1: 1 when that part of the world is frozen, 0 when it is lively. Indexes
    /// <see cref="ShockDefinition.Affinity"/>; append-only.
    /// </summary>
    public enum StagnationIndicator : byte
    {
        /// <summary>Node ownership changes per node per day.</summary>
        BorderChurn = 0,
        /// <summary>Herfindahl sum of money shares.</summary>
        Concentration = 1,
        /// <summary>L1 distance between the money-share vector now and a window ago.</summary>
        Mobility = 2,
        /// <summary>Mean absolute standing change per pair, and hostile-line crossings.</summary>
        Standing = 3,
        /// <summary>Shannon entropy of each faction's decision mix, and its Idle share.</summary>
        Entropy = 4,
        /// <summary>Hours the central bank has held.</summary>
        BankDwell = 5,
        /// <summary>Scarcity-multiplier variation over a fixed basket. No world-level price read exists
        /// yet, so this indicator is always missing.</summary>
        PriceVolatility = 6,
    }

    /// <summary>
    /// The reference bands and weights that turn each indicator's raw value into a stillness and the
    /// stillness values into the stagnation index <c>S</c> and the turbulence index <c>T</c>. Editorial
    /// values, held here rather than in tuning, and calibrated from the dry-run window on production.
    /// </summary>
    public static class StagnationIndicators
    {
        /// <summary>The number of declared indicators; every value of <see cref="StagnationIndicator"/> is below it.</summary>
        public const int Count = 7;

        /// <summary>The short name each indicator carries in the <c>STAGNATION</c> line and the bridge verb.</summary>
        public static string Key(StagnationIndicator i)
        {
            switch (i)
            {
                case StagnationIndicator.BorderChurn: return "churn";
                case StagnationIndicator.Concentration: return "conc";
                case StagnationIndicator.Mobility: return "mobility";
                case StagnationIndicator.Standing: return "standing";
                case StagnationIndicator.Entropy: return "entropy";
                case StagnationIndicator.BankDwell: return "bank";
                case StagnationIndicator.PriceVolatility: return "price";
                default: return "?";
            }
        }

        /// <summary>Each indicator's weight in <c>S</c>. Weights of missing indicators are left out and
        /// the rest renormalised.</summary>
        public static double Weight(StagnationIndicator i)
        {
            switch (i)
            {
                case StagnationIndicator.BorderChurn: return 0.25;
                case StagnationIndicator.Concentration: return 0.15;
                case StagnationIndicator.Mobility: return 0.15;
                case StagnationIndicator.Standing: return 0.15;
                case StagnationIndicator.Entropy: return 0.20;
                case StagnationIndicator.BankDwell: return 0.10;
                case StagnationIndicator.PriceVolatility: return 0.10;
                default: return 0.0;
            }
        }

        // ---- stillness bands ----

        /// <summary>Ownership changes per owned node per day at which churn reads fully lively.</summary>
        public const double ChurnLivelyPerNodeDay = 0.05;

        /// <summary>Herfindahl at or above which concentration reads fully still (two factions holding
        /// half each). Equal shares, 1/N, read 0.</summary>
        public const double ConcentrationStillHerfindahl = 0.5;

        /// <summary>Share-vector L1 distance over one window at which mobility reads fully lively.</summary>
        public const double MobilityLivelyL1 = 0.3;

        /// <summary>The shortest stretch, hours, between the oldest share mark and now for mobility to be
        /// read; shorter spans are scaled up to a window and too noisy below this.</summary>
        public const double MobilityMinSpanHours = 6.0;

        /// <summary>Hours between share marks.</summary>
        public const double ShareMarkHours = 6.0;

        /// <summary>Mean absolute standing change per ordered pair per day at which standing reads fully lively.</summary>
        public const double StandingLivelyPerPairDay = 0.1;

        /// <summary>Hostile-line crossings per faction per day at which standing reads fully lively.</summary>
        public const double CrossingsLivelyPerFactionDay = 0.25;

        /// <summary>Decision entropy, bits, at or below which a faction reads fully still (two actions evenly).</summary>
        public const double EntropyStillBits = 1.0;

        /// <summary>Decision entropy, bits, at or above which a faction reads fully lively (about six actions evenly).</summary>
        public const double EntropyLivelyBits = 2.5;

        /// <summary>Decayed decision weight a faction needs to count toward the entropy indicator.</summary>
        public const double EntropyMinWeight = 4.0;

        /// <summary>The decision tallies decay with this time constant, as a fraction of the window: a
        /// decision one window old weighs e^-3, about 5%.</summary>
        public const double TallyTauWindowFraction = 1.0 / 3.0;

        /// <summary>Hours of bank hold at which bank dwell reads fully still.</summary>
        public const double BankStillHours = 48.0;

        // ---- turbulence bands ----

        /// <summary>Churn turbulence rises from 0 at <see cref="ChurnLivelyPerNodeDay"/> to 1 at this many
        /// changes per owned node per day.</summary>
        public const double ChurnTurbulentPerNodeDay = 0.2;

        /// <summary>Crossing turbulence rises from 0 at <see cref="CrossingsLivelyPerFactionDay"/> to 1 here.</summary>
        public const double CrossingsTurbulentPerFactionDay = 1.0;

        /// <summary>Dormancy turbulence rises from 0 at this many new dormancies in the window ...</summary>
        public const double DormanciesCalmPerWindow = 0.0;

        /// <summary>... to 1 at this many.</summary>
        public const double DormanciesTurbulentPerWindow = 3.0;
    }
}
