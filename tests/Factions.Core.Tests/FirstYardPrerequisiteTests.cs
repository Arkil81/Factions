using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// A faction with no Shipyard asks for one (<c>ShipyardManager.RequestFirstShipyard</c>), and a
    /// Shipyard cannot be installed before a Manufactory (<see cref="CapabilityPrerequisites"/>). The
    /// request alone resolves to <see cref="InvestmentTargetBlock.PrereqMissing"/> and so produces no
    /// Develop candidate; these pin that the missing links of the chain are asked for with it.
    ///
    /// <para>Production, 2026-12-09 to 2026-12-15: SPRT lost its last yard, asked for one at 0.80
    /// on every pass for 5.7 days, and had a Manufactory request on only a handful of passes a day,
    /// because the only other poster waits for ingot income. Its whole combat fleet sat in repair
    /// queues with no yard to mend it, and every raid it chose logged FLEET_BLOCKED (FAC-680).</para>
    /// </summary>
    public class FirstYardPrerequisiteTests
    {
        private const string Tag = "SPRT";

        private static WorldModel World(out SpatialNode station, params NodeCapabilityKind[] installed)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
            station = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "N1");
            station.OwnerFactionTag = Tag;
            station.HoldStrength    = 1.0;
            station.StableStationId = 4001;   // founded: a capability lands only on a station
            foreach (NodeCapabilityKind cap in installed) station.Capabilities[cap] = 1;
            return world;
        }

        private static List<string> RunPass(WorldModel world, FactionState st)
        {
            var log = new List<string>();
            new ShipyardManager().Tick(new List<FactionState> { st }, world, world.Tuning, log);
            return log;
        }

        private static InvestmentRequest? Find(WorldModel world, NodeCapabilityKind cap)
        {
            foreach (InvestmentRequest r in world.Investments.SnapshotFor(Tag))
                if (r.Cap == cap && r.TargetPlanetId == null && r.TargetFeature == null) return r;
            return null;
        }

        [Fact]
        public void AYardlessFactionWithARefinery_AsksForTheManufactoryTheYardWaitsOn()
        {
            SpatialNode station;
            WorldModel world = World(out station, NodeCapabilityKind.Refinery);

            List<string> log = RunPass(world, new FactionState { Tag = Tag });

            Assert.NotNull(Find(world, NodeCapabilityKind.Shipyard));
            InvestmentRequest? manufactory = Find(world, NodeCapabilityKind.Manufactory);
            Assert.NotNull(manufactory);
            Assert.Equal(0.8, manufactory.Value.Urgency, 6);
            Assert.Null(Find(world, NodeCapabilityKind.Refinery));
            Assert.Contains("SPRT INVEST_REQUEST Manufactory urgency=0.80 for=Shipyard", log);
        }

        [Fact]
        public void TheYardRequestAlone_ResolvesNowhere_TheManufactoryRequest_ResolvesToTheStation()
        {
            // The reason the pull is needed at all: the brain's Develop pass emits a candidate only
            // for a request that resolves (FactionBrain.AddDevelopCandidates).
            SpatialNode station;
            WorldModel world = World(out station, NodeCapabilityKind.Refinery);
            RunPass(world, new FactionState { Tag = Tag });

            InvestmentTarget yard = InvestmentTargeting.Resolve(world, Tag, Find(world, NodeCapabilityKind.Shipyard).Value, world.Tuning);
            InvestmentTarget manufactory = InvestmentTargeting.Resolve(world, Tag, Find(world, NodeCapabilityKind.Manufactory).Value, world.Tuning);

            Assert.False(yard.Resolved);
            Assert.Equal(InvestmentTargetBlock.PrereqMissing, yard.Block);
            Assert.True(manufactory.Resolved);
            Assert.Equal(station.Id, manufactory.NodeId);
        }

        [Fact]
        public void AFactionWithNoIndustryAtAll_AsksForTheLowestLinkOnly()
        {
            // A Manufactory request while no Refinery stands could only resolve to PrereqMissing and
            // would hold install components for nothing.
            SpatialNode station;
            WorldModel world = World(out station);

            List<string> log = RunPass(world, new FactionState { Tag = Tag });

            Assert.NotNull(Find(world, NodeCapabilityKind.Shipyard));
            InvestmentRequest? refinery = Find(world, NodeCapabilityKind.Refinery);
            Assert.NotNull(refinery);
            Assert.Contains(log, l => l.Contains("INVEST_REQUEST Refinery") || l.Contains("THROUGHPUT_INVEST Refinery"));
            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST Manufactory"));
        }

        [Fact]
        public void WithTheManufactoryInstalled_OnlyTheYardIsAskedFor()
        {
            SpatialNode station;
            WorldModel world = World(out station, NodeCapabilityKind.Refinery, NodeCapabilityKind.Manufactory);

            List<string> log = RunPass(world, new FactionState { Tag = Tag });

            Assert.NotNull(Find(world, NodeCapabilityKind.Shipyard));
            Assert.Null(Find(world, NodeCapabilityKind.Manufactory));
            Assert.Null(Find(world, NodeCapabilityKind.Refinery));
            Assert.DoesNotContain(log, l => l.Contains(" for=Shipyard"));
        }

        [Fact]
        public void AStrongerRequestAlreadyStanding_IsNotReplaced()
        {
            SpatialNode station;
            WorldModel world = World(out station, NodeCapabilityKind.Refinery);
            world.Investments.Post(new InvestmentRequest
            {
                FactionTag = Tag,
                Cap        = NodeCapabilityKind.Manufactory,
                Urgency    = 1.0,
                ExpiresUtc = world.UtcNow.AddHours(1),
            });

            List<string> log = RunPass(world, new FactionState { Tag = Tag });

            Assert.Equal(1.0, Find(world, NodeCapabilityKind.Manufactory).Value.Urgency, 6);
            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST Manufactory"));
        }

        [Fact]
        public void TheRequestStaysAlive_AcrossPassesWhileTheGapStands()
        {
            SpatialNode station;
            WorldModel world = World(out station, NodeCapabilityKind.Refinery);
            var st = new FactionState { Tag = Tag };
            RunPass(world, st);
            DateTime firstExpiry = Find(world, NodeCapabilityKind.Manufactory).Value.ExpiresUtc;

            world.UtcNow = world.UtcNow.AddSeconds(60);
            List<string> log = RunPass(world, st);

            Assert.True(Find(world, NodeCapabilityKind.Manufactory).Value.ExpiresUtc > firstExpiry);
            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST Manufactory"));   // a refresh, not a new post
        }

        [Fact]
        public void APlayerFactionIsAskedOnlyForWhatItOptedInto()
        {
            SpatialNode station;
            WorldModel world = World(out station, NodeCapabilityKind.Refinery);
            var st = new FactionState { Tag = Tag, IsPlayerFaction = true };
            st.ReservationOptIn.Add(NodeCapabilityKind.Shipyard);

            RunPass(world, st);

            Assert.Null(Find(world, NodeCapabilityKind.Manufactory));
        }
    }
}
