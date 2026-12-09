using System;

namespace Factions.Core
{
    /// <summary>
    /// One beat's reading of the world (docs/world-shocks.md, Indicators): the stillness of each
    /// indicator, the stagnation index <see cref="S"/>, the turbulence index <see cref="T"/>, and the raw
    /// values behind them for the bridge verb and the trace.
    /// </summary>
    public sealed class StagnationReading
    {
        public DateTime Utc;

        /// <summary>The weighted mean of the available stillness values; NaN when none was available.</summary>
        public double S = double.NaN;

        /// <summary>0..1; any one turbulent component drives it toward 1.</summary>
        public double T;

        /// <summary>Stillness per indicator, indexed by <see cref="StagnationIndicator"/>; null when the
        /// indicator could not be read this beat.</summary>
        public readonly double?[] Stillness = new double?[StagnationIndicators.Count];

        /// <summary>Indicators that contributed to <see cref="S"/>.</summary>
        public int Available;

        public double? Get(StagnationIndicator i) { return Stillness[(int)i]; }

        // ---- the window ----

        /// <summary>Beats in the window, this one included.</summary>
        public int Samples;
        /// <summary>Hours of observation the window's beats cover (beats times the beat length).</summary>
        public double ObservedHours;

        // ---- raw values ----

        /// <summary>Owner changes this beat; null with no baseline.</summary>
        public int? Changes;
        public int ChangesInWindow;
        /// <summary>Hostile-line crossings this beat; null with no baseline.</summary>
        public int? Crossings;
        public int Nodes;
        public double? ChurnPerNodeDay;

        public double? Herfindahl;
        /// <summary>Factions holding a positive treasury.</summary>
        public int Holders;

        public double? MobilityL1;
        /// <summary>Hours between now and the share mark mobility was measured against.</summary>
        public double MobilitySpanHours;

        public double? StandingPerPairDay;
        public double? CrossingsPerFactionDay;
        public int CrossingsInWindow;

        public double? EntropyBits;
        public double? IdleShare;
        /// <summary>Factions with enough decision weight to count toward entropy.</summary>
        public int EntropyFactions;

        public string BankMode;
        public double? BankDwellHours;

        public int DormanciesInWindow;

        public double ChurnTurbulence;
        public double CrossingTurbulence;
        public double DormancyTurbulence;
    }
}
