using System;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class SpawnSearchTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 4, 22, 0, 0, DateTimeKind.Utc);
        private static readonly Vec3 Up = new Vec3(0, 0, 1);

        private static double Dot(Vec3 a, Vec3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        private static double Len(Vec3 a) { return Math.Sqrt(Dot(a, a)); }

        [Fact]
        public void EachAttemptIsFartherOutThanTheLast()
        {
            Assert.Equal(SpawnSearch.MinDistanceM, SpawnSearch.DistanceM(0));
            Assert.Equal(SpawnSearch.MaxDistanceM, SpawnSearch.DistanceM(SpawnSearch.MaxAttempts - 1));
            for (int a = 1; a < SpawnSearch.MaxAttempts; a++)
                Assert.True(SpawnSearch.DistanceM(a) > SpawnSearch.DistanceM(a - 1));
        }

        /// <summary>Beside a surface station a uniform direction is in the ground half the time; near a
        /// planet none may be, and none may be so level that it meets the hills.</summary>
        [Fact]
        public void NearAPlanetEveryCandidatePointsUpAndClearOfLevel()
        {
            int below = 0;
            for (int seed = 0; seed < 200; seed++)
                for (int a = 0; a < SpawnSearch.MaxAttempts; a++)
                {
                    Vec3 free = SpawnSearch.Direction(seed, a, null);
                    if (Dot(free, Up) < 0) below++;
                    Vec3 d = SpawnSearch.Direction(seed, a, Up);
                    Assert.InRange(Len(d), 0.999, 1.001);
                    Assert.True(Dot(d, Up) >= SpawnSearch.MinElevation - 1e-9, "seed " + seed + " attempt " + a);
                }
            // The control: without a planet about half point down, so the test above can fail.
            Assert.InRange(below, 800, 1200);
        }

        [Fact]
        public void TheSameFleetGetsTheSameCandidateEveryTime()
        {
            Vec3 a = SpawnSearch.Direction(42, 3, Up), b = SpawnSearch.Direction(42, 3, Up);
            Assert.Equal(a.X, b.X); Assert.Equal(a.Y, b.Y); Assert.Equal(a.Z, b.Z);
            Vec3 next = SpawnSearch.Direction(42, 4, Up);
            Assert.NotEqual(a.X, next.X);
        }

        /// <summary>A fleet at a station sits at the centre of its 500 m safe zone, where SE refuses every
        /// place: the first candidate must already be clear of it, whichever way it points.</summary>
        [Fact]
        public void AFleetInsideAStationsSafeZoneStartsPastItsEdge()
        {
            var at = new Vec3(1000, 0, 0);
            var zones = new[] { new SpawnSearch.Zone { Center = new Vec3(1010, 0, 0), RadiusM = 500 } };
            double start = SpawnSearch.StartDistanceM(at, zones, 60);
            Assert.Equal(10 + 560 + SpawnSearch.ZoneMarginM, start, 6);
            // Every direction from `at` at the start distance clears the zone by the clearance.
            for (int seed = 0; seed < 50; seed++)
            {
                Vec3 d = SpawnSearch.Direction(seed, 0, null);
                var p = new Vec3(at.X + d.X * start, at.Y + d.Y * start, at.Z + d.Z * start);
                Assert.True(p.DistanceTo(zones[0].Center) >= 560, "seed " + seed);
            }
            Assert.True(SpawnSearch.DistanceM(SpawnSearch.MaxAttempts - 1, start) > start);
        }

        [Fact]
        public void AZoneTheFleetIsNotInLeavesTheStartAlone()
        {
            var zones = new[] { new SpawnSearch.Zone { Center = new Vec3(5000, 0, 0), RadiusM = 500 } };
            Assert.Equal(SpawnSearch.MinDistanceM, SpawnSearch.StartDistanceM(new Vec3(0, 0, 0), zones, 60));
            Assert.Equal(SpawnSearch.MinDistanceM, SpawnSearch.StartDistanceM(new Vec3(0, 0, 0), null, 60));
        }

        [Fact]
        public void AHugeZoneCapsTheStart()
        {
            var zones = new[] { new SpawnSearch.Zone { Center = new Vec3(0, 0, 0), RadiusM = 50000 } };
            Assert.Equal(SpawnSearch.MaxStartM, SpawnSearch.StartDistanceM(new Vec3(0, 0, 0), zones, 60));
        }

        [Fact]
        public void ASearchHandsOutEachAttemptOnceThenNone()
        {
            var book = new SpawnSearchBook();
            Assert.Equal(-1, book.TakeAttempt("k", T0));
            book.Start("k", T0, 2.5);
            for (int a = 0; a < SpawnSearch.MaxAttempts; a++) Assert.Equal(a, book.TakeAttempt("k", T0.AddSeconds(a)));
            Assert.Equal(-1, book.TakeAttempt("k", T0.AddSeconds(20)));
            Assert.Equal(2.5, book.Waited("k"));
            // Starting again keeps the search it has.
            book.Start("k", T0, 0);
            Assert.Equal(-1, book.TakeAttempt("k", T0.AddSeconds(21)));
            book.Finish("k");
            Assert.False(book.IsSearching("k"));
        }

        /// <summary>A fleet that stopped asking mid-search would otherwise hold the spawn slot.</summary>
        [Fact]
        public void ASearchNobodyAsksAboutGoesStale()
        {
            var book = new SpawnSearchBook();
            book.Start("gone", T0, 0);
            book.Start("live", T0, 0);
            book.TakeAttempt("gone", T0);
            book.TakeAttempt("live", T0.AddSeconds(4));
            Assert.Equal(new[] { "gone" }, book.TakeStale(T0.AddSeconds(SpawnSearch.StaleSeconds)).ToArray());
            Assert.True(book.IsSearching("live"));
            Assert.False(book.IsSearching("gone"));
        }
    }
}
