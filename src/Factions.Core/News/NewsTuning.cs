namespace Factions.Core
{
    /// <summary>
    /// The news desk's tuning keys (docs/news-broadcasts.md, Tuning). Kept beside the desk rather than
    /// in the main <see cref="FactionTuning"/> body so the news slices touch one file. Every key has its
    /// default as an initialiser: a <c>tuning.json</c> without the key reads the real value, and a new
    /// key needs no <see cref="TuneVersion"/> gate.
    ///
    /// <para>Per-archetype base weights are editorial and live in <see cref="NewsTemplates"/>, not
    /// here.</para>
    /// </summary>
    public sealed partial class FactionTuning
    {
        /// <summary>Seconds between news beats: how often trends are sampled and the candidate queue is
        /// served.</summary>
        public double NewsBeatSeconds = 300.0;

        /// <summary>Broadcast token-bucket refill, tokens per hour.</summary>
        public double NewsPerHourMax = 4.0;

        /// <summary>Broadcast token-bucket capacity: how many can go out at once after a quiet spell.</summary>
        public double NewsBurst = 2.0;

        /// <summary>Hours without a broadcast before the quiet floor takes a standing story.</summary>
        public double NewsQuietHours = 2.0;

        /// <summary>Broadcasts kept in the world ring (oldest evicted, major evicted last).</summary>
        public int NewsRingCap = 40;

        /// <summary>A candidate scoring at or above this is major.</summary>
        public double NewsMajorScore = 0.7;

        /// <summary>Minutes a trend level must hold before a stage change counts, up or down. An event
        /// candidate's queue life is fixed at 30 minutes; a trend candidate's is four times this.</summary>
        public double NewsTrendDwellMinutes = 30.0;

        /// <summary>Window, hours, for the counted trends (raids, trades) and for crediting a rout or a
        /// collapse to whoever struck last.</summary>
        public double NewsTrendWindowHours = 6.0;

        /// <summary>A trend's exit threshold sits this far below its enter threshold.</summary>
        public double NewsHysteresisGap = 0.05;

        /// <summary>Hours after its last publication before an open story may publish an ongoing item.</summary>
        public double NewsRefreshHours = 24.0;

        /// <summary>Story age, days, at which an ongoing item reaches full weight.</summary>
        public double NewsLongRunningDays = 7.0;

        /// <summary>A momentum balance change inside plus or minus this is the steady class.</summary>
        public double NewsMomentumStalemate = 0.02;

        /// <summary>A momentum balance change past this strengthens the template's adverb.</summary>
        public double NewsMomentumStrong = 0.10;

        /// <summary>Hours over which novelty recovers, and how long closed stories are remembered.</summary>
        public double NewsNoveltyHours = 6.0;

        /// <summary>Plunder at or below this many credits is not a story.</summary>
        public long NewsLootFloor = 0;

        /// <summary>Global chat lines per hour for major broadcasts.</summary>
        public double NewsChatPerHourMax = 2.0;
    }
}
