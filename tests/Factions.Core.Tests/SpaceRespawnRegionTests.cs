using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Which regions a space respawn may land in is authored per feature
    /// (<see cref="WorldFeature.SpaceRespawn"/>), not inferred from shape or owner.</summary>
    public class SpaceRespawnRegionTests
    {
        // A ring that admits respawns, and a nest beside it that does not. Shapes follow the genesis
        // world; the coordinates are fixture ones.
        private static WorldFeature Ring(bool spaceRespawn = true)
        {
            return new WorldFeature
            {
                Name = "Ring",
                Shape = WorldFeatureShape.Ring,
                Center = new Vec3(0, 0, 0),
                Normal = new Vec3(0, 1, 0),
                InnerRadiusKm = 195.0,
                OuterRadiusKm = 465.0,
                HalfThicknessKm = 1.8,
                SpaceRespawn = spaceRespawn
            };
        }

        private static WorldFeature Nest()
        {
            return new WorldFeature
            {
                Name = "Nest",
                Shape = WorldFeatureShape.Sphere,
                Center = new Vec3(2000, 0, 0),
                OuterRadiusKm = 750.0
            };
        }

        private static WorldFeaturePlacement Placement(params WorldFeature[] features)
        {
            return new WorldFeaturePlacement(features, null);
        }

        [Fact]
        public void AWorldWithNoFlaggedFeature_IsUnrestricted()
        {
            WorldFeaturePlacement p = Placement(Ring(spaceRespawn: false), Nest());
            Vec3 point;

            Assert.False(p.HasSpaceRespawnRegion);
            Assert.False(p.TryNearestSpaceRespawnPoint(new Vec3(5000, 0, 0), 1.0, out point));
            Assert.False(WorldFeaturePlacement.Empty.HasSpaceRespawnRegion);
        }

        [Fact]
        public void ANodeInTheRingAdmitsARespawn_ANodeInTheNestDoesNot()
        {
            WorldFeaturePlacement p = Placement(Ring(), Nest());

            Assert.True(p.HasSpaceRespawnRegion);
            Assert.True(p.AllowsSpaceRespawnAt(new Vec3(300, 0, 0)));
            Assert.False(p.AllowsSpaceRespawnAt(new Vec3(2300, 0, 0)), "inside the nest");
            Assert.False(p.AllowsSpaceRespawnAt(new Vec3(0, 0, 5000)), "open space, no feature");
        }

        [Fact]
        public void Containment_RefusesOpenSpaceOffTheRingsPlane_WhichTheClaimWouldAccept()
        {
            // 50 km above the ring at a ring radius: inside the claim ball, outside the slab. A node
            // there would be placed into the ring; a pod there would be floating in nothing.
            WorldFeaturePlacement p = Placement(Ring(), Nest());
            var aboveThePlane = new Vec3(300, 50, 0);

            Assert.True(p.AllowsSpaceRespawnAt(aboveThePlane));
            Assert.False(p.AllowsSpaceRespawnContaining(aboveThePlane));
            Assert.True(p.AllowsSpaceRespawnContaining(new Vec3(300, 1.0, 0)));
        }

        [Fact]
        public void TheNearestRespawnPoint_FromInsideTheNest_IsInTheRing()
        {
            WorldFeaturePlacement p = Placement(Ring(), Nest());
            Vec3 point;

            Assert.True(p.TryNearestSpaceRespawnPoint(new Vec3(1500, 200, 0), 1.0, out point));
            Assert.True(p.AllowsSpaceRespawnContaining(point));
            Assert.Equal(465.0 - WorldFeature.ContainmentInsetKm, point.X, 6);   // just inside the face
            Assert.Equal(1.8 - WorldFeature.ContainmentInsetKm, point.Y, 6);
        }

        [Fact]
        public void APointAlreadyInTheRing_IsItsOwnNearestRespawnPoint()
        {
            WorldFeaturePlacement p = Placement(Ring(), Nest());
            var inRing = new Vec3(0, 0.5, 250);
            Vec3 point;

            Assert.True(p.TryNearestSpaceRespawnPoint(inRing, 1.0, out point));
            Assert.Equal(0.0, inRing.DistanceTo(point), 9);
        }

        [Fact]
        public void TheFlagSurvivesTheFeatureFile_AndIsOmittedWhenFalse()
        {
            string json = "{ \"Features\": [ "
                + "{ \"Name\": \"Ring\", \"Shape\": 1, \"InnerRadiusKm\": 195.0, \"OuterRadiusKm\": 465.0, \"HalfThicknessKm\": 1.8, \"SpaceRespawn\": true }, "
                + "{ \"Name\": \"Nest\", \"Shape\": 0, \"OuterRadiusKm\": 750.0 } ] }";
            string status;
            List<WorldFeature> features = WorldFeatureFile.Parse(json, out status);

            Assert.True(features.Find(f => f.Name == "Ring").SpaceRespawn);
            Assert.False(features.Find(f => f.Name == "Nest").SpaceRespawn);
            Assert.DoesNotContain("SpaceRespawn", Newtonsoft.Json.JsonConvert.SerializeObject(Nest()),
                System.StringComparison.Ordinal);
        }

        // ---- gravity: a respawn pod flies on ion thrust and cannot climb out of a well ---------------

        private const string GiantId = "72111577199174151";

        // Cauldron as production reads it: a 9.5 km voxel core, gravity reaching 304.9 km.
        private static StaticPlanetCatalogue Giant()
        {
            return new StaticPlanetCatalogue(new[]
            {
                new PlanetRecord
                {
                    Id = GiantId, Name = "Cauldron", Generator = "RealGasGiant",
                    Center = new Vec3(0, 0, 0), SurfaceRadius = 9.5, GravityRadius = 304.9
                }
            });
        }

        // The ring anchored to it, with production's band layout up to 362.4 km: a gap at 208.5-280.59
        // and another at 319.2-340.8.
        private static WorldFeature BandedRing()
        {
            WorldFeature ring = Ring();
            ring.AnchorPlanetId = GiantId;
            ring.Bands = new List<FeatureBand>
            {
                new FeatureBand { InnerRadiusKm = 195.0, OuterRadiusKm = 208.5 },
                new FeatureBand { InnerRadiusKm = 280.59, OuterRadiusKm = 319.2 },
                new FeatureBand { InnerRadiusKm = 340.8, OuterRadiusKm = 362.4 },
            };
            return ring;
        }

        private static double RadialKm(Vec3 p) { return System.Math.Sqrt(p.X * p.X + p.Z * p.Z); }

        [Fact]
        public void FromInsideTheGiantsWell_TheNearestRespawnPoint_IsTheRingBeyondItsGravityReach()
        {
            // Where SE puts the gas-giant pod: 30 km above the 9.5 km core, well off the ring's plane.
            var p = new WorldFeaturePlacement(new[] { BandedRing(), Nest() }, Giant());
            Vec3 point;

            Assert.True(p.TryNearestSpaceRespawnPoint(new Vec3(12, 36, 8), 1.0, out point));

            Assert.InRange(RadialKm(point), 305.9, 306.5);   // first band step past 304.9 + 1 km
            Assert.True(p.AdmitsSpaceRespawnArrival(point, 1.0));
            Assert.False(p.IsInGravityWell(point, 1.0));
        }

        [Fact]
        public void FromDeepSpace_TheNearestRespawnPoint_IsTheOuterFace_AlreadyClearOfTheWell()
        {
            var p = new WorldFeaturePlacement(new[] { Ring(), Nest() }, Giant());
            Vec3 point;

            Assert.True(p.TryNearestSpaceRespawnPoint(new Vec3(-9036.9, 27426.4, 12926.1), 1.0, out point));

            Assert.Equal(465.0 - WorldFeature.ContainmentInsetKm, RadialKm(point), 6);
            Assert.True(p.AdmitsSpaceRespawnArrival(point, 1.0));
        }

        [Fact]
        public void ARingEntirelyInsideAWell_OffersNoRespawnPoint()
        {
            WorldFeature shallow = Ring();
            shallow.OuterRadiusKm = 300.0;
            var p = new WorldFeaturePlacement(new[] { shallow }, Giant());
            Vec3 point;

            Assert.False(p.TryNearestSpaceRespawnPoint(new Vec3(12, 36, 8), 1.0, out point));
            Assert.False(p.TryNearestSpaceRespawnPoint(new Vec3(5000, 0, 0), 1.0, out point));
        }

        [Fact]
        public void APointInTheRingButInsideTheWell_IsContainedButNotAdmitted()
        {
            var p = new WorldFeaturePlacement(new[] { BandedRing() }, Giant());
            var innerBand = new Vec3(200, 0, 0);
            var clearBand = new Vec3(350, 0, 0);

            Assert.True(p.AllowsSpaceRespawnContaining(innerBand));
            Assert.False(p.AdmitsSpaceRespawnArrival(innerBand, 1.0));
            Assert.True(p.AdmitsSpaceRespawnArrival(clearBand, 1.0));
            Assert.True(p.IsInGravityWell(new Vec3(305.5, 0, 0), 1.0), "within the margin");
            Assert.False(p.IsInGravityWell(new Vec3(305.5, 0, 0), 0.0));
        }

        [Fact]
        public void WithNoCatalogue_NothingIsAWell()
        {
            WorldFeaturePlacement p = Placement(BandedRing());
            Assert.False(p.IsInGravityWell(new Vec3(10, 0, 0), 1.0));
            Assert.True(p.AdmitsSpaceRespawnArrival(new Vec3(200, 0, 0), 1.0));
        }

        [Fact]
        public void OnlyABodyARespawnRingIsAnchoredTo_IsARingDestination()
        {
            WorldFeature orbit = Ring(spaceRespawn: false);
            orbit.AnchorPlanetId = "86146451428915892";
            var p = new WorldFeaturePlacement(new[] { BandedRing(), orbit }, Giant());

            Assert.True(p.HasSpaceRespawnRegionAnchoredTo(GiantId));
            Assert.False(p.HasSpaceRespawnRegionAnchoredTo("86146451428915892"), "its ring admits no respawn");
            Assert.False(p.HasSpaceRespawnRegionAnchoredTo(null));
        }

        [Fact]
        public void TheOutwardWalk_KeepsARingPointsHeightAndAzimuth_AndSkipsTheBandGap()
        {
            WorldFeature ring = BandedRing();
            var start = new Vec3(0, 1.5, 200);   // inner band, 1.5 km above the plane
            Vec3 found;

            Assert.True(ring.TryOutwardInside(start, new Vec3(0, 0, 0), 0.5, q => RadialKm(q) > 250, out found));

            Assert.Equal(1.5, found.Y, 9);
            Assert.Equal(0.0, found.X, 9);
            Assert.InRange(found.Z, 280.59, 281.1);   // the next band, not the gap
        }
    }
}
