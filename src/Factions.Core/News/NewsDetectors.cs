using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Finds stories. Called once per desk step with the step's context; appends candidates to
    /// <paramref name="found"/> and touches nothing outside its own fields and
    /// <see cref="NewsContext.Stories"/>. An instance lives as long as its desk, so it may keep
    /// in-memory counters; none of them is persisted.
    /// </summary>
    public interface INewsDetector
    {
        /// <summary>Short name for the trace and <see cref="NewsCandidate.Origin"/>.</summary>
        string Name { get; }

        void Detect(NewsContext ctx, List<NewsCandidate> found);
    }

    /// <summary>The registered detectors, in the order they run. A new detector is one file and one
    /// line here.</summary>
    public static class NewsDetectors
    {
        public static List<INewsDetector> Create()
        {
            return new List<INewsDetector>
            {
                new EventStoryDetector(),
                new ResurgenceStoryDetector(),
                new LifecycleStoryDetector(),
                new BankPolicyStoryDetector(),
                new HoardStoryDetector(),
                new BorderStoryDetector(),
                new WarWearyStoryDetector(),
                new StandingStoryDetector(),
                new PiracyStoryDetector(),
                new FortunesStoryDetector(),
                new TradeTiesStoryDetector(),
                new InsolventStoryDetector(),
                new RankingStoryDetector(),
                new ContradictionDetector(),
            };
        }
    }
}
