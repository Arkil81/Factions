using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Planet Salvage near the station: the body under the station, a wreck within the
    /// tuned ground band, and a reward that grows with the distance.</summary>
    public sealed class PlanetSalvagePolicyTests
    {
        private static PlanetRecord Body(string id, Vec3 c, double surfaceKm, double gravityKm, bool surface = true)
        {
            return new PlanetRecord { Id = id, Center = c, SurfaceRadius = surfaceKm, GravityRadius = gravityKm, AllowsSurfaceStations = surface };
        }

        private static double Angle(Vec3 a, Vec3 b)
        {
            double dot = a.X * b.X + a.Y * b.Y + a.Z * b.Z;
            return Math.Acos(Math.Max(-1, Math.Min(1, dot)));
        }

        private static Vec3 Unit(Vec3 v)
        {
            double l = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            return new Vec3(v.X / l, v.Y / l, v.Z / l);
        }

        [Fact]
        public void DefaultsAreThreeToFifteenKmAtThreeCreditsPerMetre()
        {
            var t = new FactionTuning();
            Assert.Equal(3.0, t.PlanetSalvageMinDistanceKm);
            Assert.Equal(15.0, t.PlanetSalvageMaxDistanceKm);
            Assert.Equal(3.0, t.PlanetSalvageRewardPerM);
            Assert.True(PlanetSalvagePolicy.IsEnabled(t.PlanetSalvageMinDistanceKm, t.PlanetSalvageMaxDistanceKm));
        }

        [Theory]
        [InlineData(0, 0)]
        [InlineData(3, 0)]
        [InlineData(10, 5)]
        [InlineData(-1, 5)]
        [InlineData(double.NaN, 5)]
        [InlineData(3, double.PositiveInfinity)]
        public void ADegenerateBandHandsPlanetSalvageBackToSe(double min, double max)
        {
            Assert.False(PlanetSalvagePolicy.IsEnabled(min, max));
        }

        [Fact]
        public void AStationOnAMoonInsideItsParentsWellGetsTheMoon()
        {
            var parent = Body("parent", new Vec3(0, 0, 0), 60, 400);
            var moon = Body("moon", new Vec3(200, 0, 0), 9.5, 60);
            var station = new Vec3(209.6, 0, 0);
            Assert.Same(moon, PlanetSalvagePolicy.HostBody(new List<PlanetRecord> { parent, moon }, station));
        }

        [Fact]
        public void AnOrbitalStationGetsTheBodyBelowIt()
        {
            var parent = Body("parent", new Vec3(0, 0, 0), 60, 150);
            var station = new Vec3(0, 100, 0);
            Assert.Same(parent, PlanetSalvagePolicy.HostBody(new List<PlanetRecord> { parent }, station));
        }

        [Fact]
        public void ADeepSpaceStationHasNoBodyEvenWithAPlanetNearby()
        {
            var parent = Body("parent", new Vec3(0, 0, 0), 60, 150);
            Assert.Null(PlanetSalvagePolicy.HostBody(new List<PlanetRecord> { parent }, new Vec3(0, 151, 0)));
        }

        [Fact]
        public void ABodyThatRefusesSurfaceStationsIsSkipped()
        {
            var giant = Body("giant", new Vec3(0, 0, 0), 9.5, 305, surface: false);
            Assert.Null(PlanetSalvagePolicy.HostBody(new List<PlanetRecord> { giant }, new Vec3(0, 200, 0)));
        }

        [Fact]
        public void EveryDrawLandsInsideTheGroundBand()
        {
            var centre = new Vec3(1000, -500, 250);
            double radius = 60;
            var stations = new[]
            {
                new Vec3(1000 + radius, -500, 250),
                new Vec3(1000, -500, 250 + radius + 40),   // orbital, over a pole
                new Vec3(1000 - 30, -500 + 30, 250 + 30),
            };
            var rng = new Random(7);
            foreach (Vec3 st in stations)
            {
                Vec3 up = Unit(new Vec3(st.X - centre.X, st.Y - centre.Y, st.Z - centre.Z));
                double lo = double.MaxValue, hi = 0;
                for (int i = 0; i < 2000; i++)
                {
                    Vec3 dir = PlanetSalvagePolicy.SiteDirection(centre, radius, st, 3, 15, rng.NextDouble(), rng.NextDouble());
                    double ground = Angle(up, dir) * radius;
                    lo = Math.Min(lo, ground);
                    hi = Math.Max(hi, ground);
                    Assert.InRange(ground, 3 - 1e-6, 15 + 1e-6);
                }
                Assert.True(lo < 3.5, "the inner edge is reached: " + lo);
                Assert.True(hi > 14.5, "the outer edge is reached: " + hi);
            }
        }

        [Fact]
        public void TheLoggedGroundDistanceMatchesTheDraw()
        {
            var centre = new Vec3(10, 20, 30);
            var st = new Vec3(10, 20, 30 + 80);   // 20 km above a 60 km body
            Vec3 d = PlanetSalvagePolicy.SiteDirection(centre, 60, st, 3, 15, 0.42, 0.77);
            var site = new Vec3(centre.X + d.X * 60, centre.Y + d.Y * 60, centre.Z + d.Z * 60);
            Assert.Equal(PlanetSalvagePolicy.GroundDistanceKm(3, 15, 0.42),
                         PlanetSalvagePolicy.GroundDistanceBetweenKm(centre, 60, st, site), 6);
        }

        [Fact]
        public void BearingsCoverTheWholeCircle()
        {
            var centre = new Vec3(0, 0, 0);
            var st = new Vec3(60, 0, 0);
            var quadrants = new HashSet<int>();
            for (int i = 0; i < 8; i++)
            {
                Vec3 d = PlanetSalvagePolicy.SiteDirection(centre, 60, st, 10, 10, 0.5, i / 8.0 + 0.01);
                quadrants.Add((d.Y >= 0 ? 0 : 1) + (d.Z >= 0 ? 0 : 2));
            }
            Assert.Equal(4, quadrants.Count);
        }

        [Fact]
        public void ARingWiderThanTheBodyStopsAtTheAntipode()
        {
            Vec3 d = PlanetSalvagePolicy.SiteDirection(new Vec3(0, 0, 0), 1, new Vec3(1, 0, 0), 50, 50, 0.3, 0.3);
            Assert.InRange(d.X, -1.0001, -0.9999);
        }

        [Fact]
        public void TheRingIsSampledByArea()
        {
            Assert.Equal(3.0, PlanetSalvagePolicy.GroundDistanceKm(3, 15, 0), 9);
            Assert.Equal(15.0, PlanetSalvagePolicy.GroundDistanceKm(3, 15, 1), 9);
            // Half the draws fall beyond the radius that halves the ring's area, not beyond its midpoint.
            Assert.Equal(Math.Sqrt((9 + 225) / 2.0), PlanetSalvagePolicy.GroundDistanceKm(3, 15, 0.5), 9);
        }

        [Fact]
        public void TheRewardGrowsWithDistanceAndRoundsDownToAThousand()
        {
            Assert.Equal(15000, PlanetSalvagePolicy.Reward(15000, 0, 3.0));
            Assert.Equal(24000, PlanetSalvagePolicy.Reward(15000, 3000, 3.0));
            Assert.Equal(60000, PlanetSalvagePolicy.Reward(15000, 15000, 3.0));
            Assert.Equal(17000, PlanetSalvagePolicy.Reward(15000, 15000, 0.15));
            Assert.Equal(15000, PlanetSalvagePolicy.Reward(15000, -5, -1));
        }
    }
}
