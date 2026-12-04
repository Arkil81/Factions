using System;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The site search spread over calls: same answer as the one-call search, each terrain
    /// sample taken once, and no call taking more than its allowance.</summary>
    public sealed class IncrementalSiteSearchTests
    {
        private const double Reach = 40.0;

        /// <summary>Steep everywhere near the node, level from the fourth ring out: the search walks
        /// three full rings before it finds a site, so it needs well over a hundred samples.</summary>
        private static double FarBasin(double east, double north)
        {
            double r = Math.Sqrt(east * east + north * north);
            return r < 150.0 ? 0.9 * east : 0.9 * 150.0;
        }

        [Fact]
        public void OneSamplePerCall_ReachesTheOneCallChoice()
        {
            SurfaceSiteChoice expected = SurfaceSiteSearch.Choose(FarBasin, Reach);
            Assert.True(expected.Moved);

            var search = new IncrementalSiteSearch();
            int realSamples = 0;
            Func<double, double, double> counted = (e, n) => { realSamples++; return FarBasin(e, n); };

            SurfaceSiteChoice choice;
            int calls = 0;
            while (true)
            {
                int takenThisCall = 0;
                calls++;
                bool done = search.TryChoose(counted, Reach, () => takenThisCall++ == 0, out choice);
                Assert.True(takenThisCall <= 2, "a call asked past its refusal");
                if (done) break;
                Assert.True(calls < 10000, "the search made no progress");
            }

            Assert.Equal(expected.Moved, choice.Moved);
            Assert.Equal(expected.Level, choice.Level);
            Assert.Equal(expected.EastM, choice.EastM, 9);
            Assert.Equal(expected.NorthM, choice.NorthM, 9);
            Assert.Equal(expected.Grade, choice.Grade, 9);
            Assert.Equal(expected.OriginalGrade, choice.OriginalGrade, 9);
            // Every sample was taken once, and one per call: the work really was spread.
            Assert.Equal(realSamples, search.Samples);
            Assert.True(calls >= realSamples, "calls=" + calls + " samples=" + realSamples);
            Assert.True(realSamples > 100, "the fixture should need many samples, took " + realSamples);
        }

        [Fact]
        public void LevelGround_FinishesInOneCall()
        {
            var search = new IncrementalSiteSearch();
            SurfaceSiteChoice choice;
            int taken = 0;
            bool done = search.TryChoose((e, n) => 0.0, Reach, () => taken++ < 50, out choice);

            Assert.True(done);
            Assert.False(choice.Moved);
            Assert.Equal(SurfaceSiteSearch.RingSamples + 1, search.Samples);
        }

        [Fact]
        public void ARefusedFirstSample_TakesNothing()
        {
            var search = new IncrementalSiteSearch();
            SurfaceSiteChoice choice;
            bool done = search.TryChoose((e, n) => { throw new InvalidOperationException("sampled"); }, Reach,
                                         () => false, out choice);

            Assert.False(done);
            Assert.Equal(0, search.Samples);
        }
    }
}
