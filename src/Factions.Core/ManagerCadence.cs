using System;

namespace Factions.Core
{
    /// <summary>The managers whose sweeps post to or read from the demand and investment boards.
    /// Flags so a posting site names every party a row must outlive in one value.</summary>
    [Flags]
    public enum CadenceActor
    {
        None       = 0,
        Production = 1,
        Operations = 2,
        Shipyard   = 4,
        Fleet      = 8,
        Trade      = 16,
        StoreStock = 32,
    }

    /// <summary>
    /// How often each manager's sweep actually starts, as the running simulation schedules it, and
    /// the demand lifetime that follows from it.
    ///
    /// <para>A demand row is posted by one sweep and read by a later one. Sized from the configured
    /// interval alone, a row dies whenever the sweeps run slower than configured: a host frame
    /// scheduler that is behind its contract starts a production or shipyard sweep every 420-435 s
    /// against a 180 s setting, and a 360 s row is gone before its reader arrives (FAC-707). The
    /// lifetime is therefore twice the slowest of the configured and the observed cadence of every
    /// party to the row, the same x2 rule <see cref="FactionTuning.PostingTtlFor"/> already states.</para>
    ///
    /// <para>The observed cadence of an actor is the larger of its last two start-to-start gaps: it
    /// rises on the first slow sweep and falls back once two consecutive sweeps are fast again. Until
    /// an actor has started twice it contributes nothing and the configured interval decides. Held
    /// in memory only; a restart observes afresh.</para>
    /// </summary>
    public sealed class ManagerCadence
    {
        /// <summary>Managers that read <c>Item:</c>/<c>Need:</c> rows: the production pull gate
        /// and input sizing, and the Operations haul and mining planners.</summary>
        public const CadenceActor ItemReaders = CadenceActor.Production | CadenceActor.Operations;

        /// <summary>Managers that read <c>Ship:</c> rows: the shipyard's build and relocation pass.</summary>
        public const CadenceActor ShipReaders = CadenceActor.Shipyard;

        /// <summary>Managers that read the investment board: production's install and reserve
        /// floors, the shipyard's prerequisite and coverage checks, and Operations' commit guard.</summary>
        public const CadenceActor InvestmentReaders =
            CadenceActor.Production | CadenceActor.Shipyard | CadenceActor.Operations;

        /// <summary>Every party to a shared cross-manager investment: the managers that can post it
        /// (Operations, Trade, Shipyard, Fleet) and every reader of the board.</summary>
        public const CadenceActor SharedInvestmentParties =
            CadenceActor.Operations | CadenceActor.Trade | CadenceActor.Shipyard | CadenceActor.Fleet | InvestmentReaders;

        private const int Slots = 6;
        private readonly DateTime[] _lastStartUtc = new DateTime[Slots];
        private readonly double[] _lastGapSeconds = new double[Slots];
        private readonly double[] _previousGapSeconds = new double[Slots];

        /// <summary>Record that <paramref name="actor"/> began a fresh sweep at
        /// <paramref name="utcNow"/>. A resumed sweep is not a start.</summary>
        public void MarkSweepStart(CadenceActor actor, DateTime utcNow)
        {
            int i = Slot(actor);
            if (i < 0) return;
            DateTime last = _lastStartUtc[i];
            _lastStartUtc[i] = utcNow;
            if (last == default(DateTime)) return;
            double gap = (utcNow - last).TotalSeconds;
            if (gap <= 0) return;
            _previousGapSeconds[i] = _lastGapSeconds[i];
            _lastGapSeconds[i] = gap;
        }

        /// <summary>The observed start-to-start interval of one actor, or 0 before it has started
        /// twice.</summary>
        public double ObservedSeconds(CadenceActor actor)
        {
            int i = Slot(actor);
            if (i < 0) return 0.0;
            return Math.Max(_lastGapSeconds[i], _previousGapSeconds[i]);
        }

        /// <summary>The slowest cadence among <paramref name="actors"/>, configured or observed.</summary>
        public double WidestSeconds(FactionTuning tuning, CadenceActor actors)
        {
            double widest = 0.0;
            for (int i = 0; i < Slots; i++)
            {
                var actor = (CadenceActor)(1 << i);
                if ((actors & actor) == 0) continue;
                double configured = ConfiguredSeconds(tuning, actor);
                if (configured > widest) widest = configured;
                double observed = ObservedSeconds(actor);
                if (observed > widest) widest = observed;
            }
            return widest;
        }

        /// <summary>Lifetime for a row whose poster and readers are <paramref name="actors"/>:
        /// twice the slowest of their cadences, never below <paramref name="floorSeconds"/>.</summary>
        public TimeSpan Lifetime(FactionTuning tuning, CadenceActor actors, double floorSeconds)
        {
            return FactionTuning.PostingTtlFor(WidestSeconds(tuning, actors), floorSeconds);
        }

        /// <summary><see cref="Lifetime"/> for a caller that may hold no tracker: configured
        /// intervals only, the rule before the cadence was observed.</summary>
        public static TimeSpan LifetimeFor(ManagerCadence cadence, FactionTuning tuning, CadenceActor actors,
            double floorSeconds)
        {
            if (cadence != null) return cadence.Lifetime(tuning, actors, floorSeconds);
            double widest = 0.0;
            for (int i = 0; i < Slots; i++)
            {
                var actor = (CadenceActor)(1 << i);
                if ((actors & actor) == 0) continue;
                double configured = ConfiguredSeconds(tuning, actor);
                if (configured > widest) widest = configured;
            }
            return FactionTuning.PostingTtlFor(widest, floorSeconds);
        }

        /// <summary>The interval tuning asks of one actor; 0 when unset, except production, whose
        /// code default the host also schedules at.</summary>
        public static double ConfiguredSeconds(FactionTuning t, CadenceActor actor)
        {
            if (t == null) return 0.0;
            switch (actor)
            {
                case CadenceActor.Production: return t.ProductionIntervalSecondsOrDefault();
                case CadenceActor.Operations: return Math.Max(0.0, t.OpsIntervalSeconds);
                case CadenceActor.Shipyard:   return Math.Max(0.0, t.ShipyardIntervalSeconds);
                case CadenceActor.Fleet:      return Math.Max(0.0, t.FleetIntervalSeconds);
                case CadenceActor.Trade:      return Math.Max(0.0, t.TradeIntervalSeconds);
                case CadenceActor.StoreStock: return Math.Max(0.0, t.StoreStockIntervalSeconds);
                default: return 0.0;
            }
        }

        private static int Slot(CadenceActor actor)
        {
            switch (actor)
            {
                case CadenceActor.Production: return 0;
                case CadenceActor.Operations: return 1;
                case CadenceActor.Shipyard:   return 2;
                case CadenceActor.Fleet:      return 3;
                case CadenceActor.Trade:      return 4;
                case CadenceActor.StoreStock: return 5;
                default: return -1;
            }
        }
    }
}
