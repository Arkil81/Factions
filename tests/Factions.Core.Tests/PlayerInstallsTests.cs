using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Timed station upgrades for player factions (<see cref="PlayerInstalls"/>): level L takes
    /// L × <see cref="FactionTuning.PlayerDevelopMinutesPerLevel"/> minutes, one at a time per
    /// station, paid when it starts, lost with the station, and carried across a restart.
    /// </summary>
    public class PlayerInstallsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private static WorldModel World()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            return world;
        }

        private static SpatialNode Station(WorldModel world, string id, string tag)
        {
            SpatialNode node = world.Graph.Add(new Vec3(0, 0, 0), 1.0, id);
            node.OwnerFactionTag = tag;
            node.HoldStrength = 1.0;
            node.StableStationId = 1;
            node.Inventory["Ore:Iron"] = 10000;   // Refinery's flat install cost, many times over
            return node;
        }

        private static FactionState Player(string tag)
        {
            return new FactionState { Tag = tag, IsPlayerFaction = true };
        }

        private static DevelopStationResult Validate(WorldModel world, string tag, string nodeId,
            NodeCapabilityKind cap)
        {
            NodeCapabilityKind? missingPrereq; long cost; string missingItemKey; long have; long need;
            return DevelopStationValidator.Validate(world, world.Tuning, tag, nodeId, cap,
                out missingPrereq, out cost, out missingItemKey, out have, out need);
        }

        private static int LevelOf(SpatialNode node, NodeCapabilityKind cap)
        {
            int level;
            node.Capabilities.TryGetValue(cap, out level);
            return level;
        }

        [Theory]
        [InlineData(1, 10)]
        [InlineData(3, 30)]
        [InlineData(15, 150)]
        public void LevelL_TakesLTimesTheBaseMinutes(int level, int minutes)
        {
            var t = new FactionTuning();
            Assert.Equal(TimeSpan.FromMinutes(minutes), PlayerInstalls.DurationFor(t, level));
        }

        [Fact]
        public void ZeroBaseMinutes_IsInstant()
        {
            var t = new FactionTuning { PlayerDevelopMinutesPerLevel = 0 };
            Assert.Equal(TimeSpan.Zero, PlayerInstalls.DurationFor(t, 5));
        }

        [Fact]
        public void PlayerUpgrade_IsPaidAtStart_AndLandsAfterItsTime()
        {
            WorldModel world = World();
            SpatialNode node = Station(world, "N1", "P");
            node.Capabilities[NodeCapabilityKind.Refinery] = 2;
            world.SetTreasury("P", 100000);
            long oreBefore = world.GetInventory("P", ItemKind.Ore);

            long parts;
            PendingInstall p = PlayerInstalls.Start(world, world.Tuning, Player("P"), "N1",
                NodeCapabilityKind.Refinery, 25000, T0, out parts);

            Assert.NotNull(p);
            Assert.Equal(3, p.Level);
            Assert.Equal(T0.AddMinutes(30), p.CompletesUtc);
            Assert.Equal(75000, world.GetTreasury("P"));
            Assert.True(parts > 0);
            Assert.Equal(oreBefore - parts, world.GetInventory("P", ItemKind.Ore));
            Assert.Equal(2, LevelOf(node, NodeCapabilityKind.Refinery));

            Assert.Null(PlayerInstalls.Advance(world, T0.AddMinutes(29)));
            Assert.Equal(2, LevelOf(node, NodeCapabilityKind.Refinery));

            List<PlayerInstallEvent> settled = PlayerInstalls.Advance(world, T0.AddMinutes(30));
            Assert.Single(settled);
            Assert.Null(settled[0].LostReason);
            Assert.Equal(3, LevelOf(node, NodeCapabilityKind.Refinery));
            Assert.Null(node.PendingInstall);
        }

        [Fact]
        public void NpcFaction_InstallsAtOnce()
        {
            WorldModel world = World();
            SpatialNode node = Station(world, "N1", "NPC");
            world.SetTreasury("NPC", 100000);

            long parts;
            PendingInstall p = PlayerInstalls.Start(world, world.Tuning, new FactionState { Tag = "NPC" }, "N1",
                NodeCapabilityKind.Refinery, 25000, T0, out parts);

            Assert.Null(p);
            Assert.Equal(1, LevelOf(node, NodeCapabilityKind.Refinery));
        }

        [Fact]
        public void ZeroBaseMinutes_PlayerInstallsAtOnce()
        {
            WorldModel world = World();
            world.Tuning.PlayerDevelopMinutesPerLevel = 0;
            SpatialNode node = Station(world, "N1", "P");
            world.SetTreasury("P", 100000);

            long parts;
            Assert.Null(PlayerInstalls.Start(world, world.Tuning, Player("P"), "N1",
                NodeCapabilityKind.Refinery, 25000, T0, out parts));
            Assert.Equal(1, LevelOf(node, NodeCapabilityKind.Refinery));
        }

        [Fact]
        public void ASecondUpgradeAtABusyStation_IsRefused_AnyCapability()
        {
            WorldModel world = World();
            Station(world, "N1", "P");
            Station(world, "N2", "P");
            world.SetTreasury("P", 1000000);
            long parts;
            PlayerInstalls.Start(world, world.Tuning, Player("P"), "N1", NodeCapabilityKind.Refinery, 25000, T0, out parts);

            Assert.Equal(DevelopStationResult.InstallInProgress, Validate(world, "P", "N1", NodeCapabilityKind.Refinery));
            Assert.Equal(DevelopStationResult.InstallInProgress, Validate(world, "P", "N1", NodeCapabilityKind.FuelDepot));
            // Another station is not busy.
            Assert.Equal(DevelopStationResult.Ok, Validate(world, "P", "N2", NodeCapabilityKind.Refinery));
        }

        [Fact]
        public void Preview_NamesTheUpgradeOnEveryRowOfABusyStation()
        {
            WorldModel world = World();
            Station(world, "N1", "P");
            world.SetTreasury("P", 1000000);
            long parts;
            PlayerInstalls.Start(world, world.Tuning, Player("P"), "N1", NodeCapabilityKind.Refinery, 25000, T0, out parts);

            foreach (DevelopOption o in DevelopStationPreview.For(world, world.Tuning, "P", "N1"))
            {
                Assert.Equal(DevelopStationResult.InstallInProgress, o.Result);
                Assert.Equal("Refinery", o.BlockKey);
            }
        }

        [Fact]
        public void CapturedStation_LosesTheUpgrade_AndTheCaptorGetsNothing()
        {
            WorldModel world = World();
            SpatialNode node = Station(world, "N1", "P");
            world.SetTreasury("P", 100000);
            long parts;
            PlayerInstalls.Start(world, world.Tuning, Player("P"), "N1", NodeCapabilityKind.Refinery, 25000, T0, out parts);

            node.OwnerFactionTag = "NBS";
            // The captor sees no upgrade of its own here and may start one.
            Assert.Null(PlayerInstalls.For(node, "NBS"));

            List<PlayerInstallEvent> settled = PlayerInstalls.Advance(world, T0.AddMinutes(1));
            Assert.Single(settled);
            Assert.Equal("owner", settled[0].LostReason);
            Assert.Null(node.PendingInstall);
            Assert.Equal(0, LevelOf(node, NodeCapabilityKind.Refinery));
            Assert.Equal(75000, world.GetTreasury("P"));   // not refunded
        }

        [Fact]
        public void StationGone_LosesTheUpgrade()
        {
            WorldModel world = World();
            SpatialNode node = Station(world, "N1", "P");
            world.SetTreasury("P", 100000);
            long parts;
            PlayerInstalls.Start(world, world.Tuning, Player("P"), "N1", NodeCapabilityKind.Refinery, 25000, T0, out parts);

            node.StableStationId = 0;

            List<PlayerInstallEvent> settled = PlayerInstalls.Advance(world, T0.AddMinutes(1));
            Assert.Equal("station", settled[0].LostReason);
            Assert.Equal(0, LevelOf(node, NodeCapabilityKind.Refinery));
        }

        [Fact]
        public void Landing_SetsTheLevelRatherThanAddingOne()
        {
            WorldModel world = World();
            SpatialNode node = Station(world, "N1", "P");
            world.SetTreasury("P", 100000);
            long parts;
            PlayerInstalls.Start(world, world.Tuning, Player("P"), "N1", NodeCapabilityKind.Refinery, 25000, T0, out parts);
            // An operator grant while it runs.
            node.Capabilities[NodeCapabilityKind.Refinery] = 4;

            PlayerInstalls.Advance(world, T0.AddHours(1));

            Assert.Equal(4, LevelOf(node, NodeCapabilityKind.Refinery));
        }

        [Fact]
        public void PendingInstall_RoundTripsThroughTheBrainDoc_AndAbsentIsNone()
        {
            var p = new PendingInstall
            {
                Capability = NodeCapabilityKind.Shipyard, Level = 2, OwnerTag = "P",
                StartedUtc = T0, CompletesUtc = T0.AddMinutes(20), Credits = 25000, Parts = 640,
            };
            string json = JsonConvert.SerializeObject(InstallDoc.From(p));
            PendingInstall back = JsonConvert.DeserializeObject<InstallDoc>(json).ToPending();

            Assert.Equal(NodeCapabilityKind.Shipyard, back.Capability);
            Assert.Equal(2, back.Level);
            Assert.Equal("P", back.OwnerTag);
            Assert.Equal(T0.AddMinutes(20), back.CompletesUtc.ToUniversalTime());
            Assert.Equal(640, back.Parts);

            Assert.Null(InstallDoc.From(null));
            Assert.Null(new InstallDoc { Cap = "NoSuchCapability", Level = 1 }.ToPending());
            Assert.DoesNotContain("\"Install\"", JsonConvert.SerializeObject(new SourceDoc { Id = "N1" },
                new JsonSerializerSettings()));
        }

        [Fact]
        public void AnUpgradeDueDuringDowntime_LandsOnTheFirstPass()
        {
            WorldModel world = World();
            SpatialNode node = Station(world, "N1", "P");
            node.PendingInstall = new InstallDoc
            {
                Cap = "Refinery", Level = 1, Owner = "P", StartedUtc = T0, CompletesUtc = T0.AddMinutes(10),
            }.ToPending();

            List<PlayerInstallEvent> settled = PlayerInstalls.Advance(world, T0.AddHours(6));

            Assert.Single(settled);
            Assert.Equal(1, LevelOf(node, NodeCapabilityKind.Refinery));
        }

        /// <summary>The loader reads the install beside the siege; a besieged station keeps its zone
        /// pool through a restart whether or not an upgrade is running there. Goes through the JSON
        /// and the real loader, because the defect it guards was a dangling else in the loader.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ABesiegedStation_KeepsItsZonePoolThroughTheLoader_WithOrWithoutAnUpgrade(bool installing)
        {
            var graph = new SpatialGraph();
            SpatialNode node = graph.Add(new Vec3(0, 0, 0), 1.0, "N1");
            node.OwnerFactionTag = "P";
            node.HoldStrength = 1.0;
            node.StableStationId = 1;
            node.ZoneIntegrity = 400;
            node.ZoneIntegrityAtUtc = T0;
            node.SiegeStartedUtc = T0;
            if (installing)
                node.PendingInstall = new PendingInstall
                {
                    Capability = NodeCapabilityKind.Refinery, Level = 1, OwnerTag = "P",
                    StartedUtc = T0, CompletesUtc = T0.AddMinutes(10),
                };

            BrainDoc saved = FactionStore.ToBrainDoc(Player("P"), graph.OwnedBy("P"), FactionStore.DefaultLogCap);
            BrainDoc doc = JsonConvert.DeserializeObject<BrainDoc>(JsonConvert.SerializeObject(saved));
            Assert.Equal(400, doc.Sources[0].Siege.ZoneIntegrity);   // the premise: the siege was written

            var graph2 = new SpatialGraph();
            FactionStore.ApplyBrainDoc(doc, graph2);
            SpatialNode back = graph2.Nodes["N1"];

            Assert.Equal(400, back.ZoneIntegrity);
            Assert.Equal(installing, back.PendingInstall != null);
        }

        [Fact]
        public void ANeverBesiegedStation_LoadsAtTheFullSentinel_WithAnUpgradeRunning()
        {
            var graph = new SpatialGraph();
            SpatialNode node = graph.Add(new Vec3(0, 0, 0), 1.0, "N1");
            node.OwnerFactionTag = "P";
            node.StableStationId = 1;
            node.PendingInstall = new PendingInstall
            {
                Capability = NodeCapabilityKind.Refinery, Level = 1, OwnerTag = "P",
                StartedUtc = T0, CompletesUtc = T0.AddMinutes(10),
            };

            BrainDoc doc = FactionStore.ToBrainDoc(Player("P"), graph.OwnedBy("P"), FactionStore.DefaultLogCap);
            Assert.Null(doc.Sources[0].Siege);
            var graph2 = new SpatialGraph();
            FactionStore.ApplyBrainDoc(doc, graph2);

            Assert.Equal(-1, graph2.Nodes["N1"].ZoneIntegrity);
        }

        /// <summary>A capability removed while its upgrade runs takes the upgrade with it: landing
        /// would otherwise set the new level from nothing. Removal comes from the brain's dismantle,
        /// the prototech sweep or an operator grant to a lower level, none of which a player issues.</summary>
        [Fact]
        public void ADismantledCapability_CancelsItsUpgrade_AndNothingLandsLater()
        {
            WorldModel world = World();
            SpatialNode node = Station(world, "N1", "P");
            node.Capabilities[NodeCapabilityKind.Refinery] = 2;
            node.PendingInstall = new PendingInstall
            {
                Capability = NodeCapabilityKind.Refinery, Level = 3, OwnerTag = "P",
                StartedUtc = T0, CompletesUtc = T0.AddMinutes(30),
            };

            world.DismantleCapability("P", "N1", NodeCapabilityKind.Refinery);
            List<PlayerInstallEvent> settled = PlayerInstalls.Advance(world, T0.AddMinutes(1));

            PlayerInstallEvent e = Assert.Single(settled);
            Assert.Equal("dismantled", e.LostReason);
            Assert.Null(node.PendingInstall);
            Assert.Null(PlayerInstalls.Advance(world, T0.AddHours(1)));
            Assert.Equal(0, LevelOf(node, NodeCapabilityKind.Refinery));
        }

        [Fact]
        public void AFirstLevelUpgrade_IsNotMistakenForADismantle()
        {
            WorldModel world = World();
            SpatialNode node = Station(world, "N1", "P");
            node.PendingInstall = new PendingInstall
            {
                Capability = NodeCapabilityKind.Refinery, Level = 1, OwnerTag = "P",
                StartedUtc = T0, CompletesUtc = T0.AddMinutes(10),
            };

            Assert.Null(PlayerInstalls.Advance(world, T0.AddMinutes(1)));
            Assert.NotNull(node.PendingInstall);
            Assert.Single(PlayerInstalls.Advance(world, T0.AddMinutes(10)));
            Assert.Equal(1, LevelOf(node, NodeCapabilityKind.Refinery));
        }

        [Theory]
        [InlineData(30, "30 s")]
        [InlineData(61, "2 min")]
        [InlineData(600, "10 min")]
        [InlineData(3900, "1 h 05 min")]
        public void DescribeWait_RoundsUpToTheMinute(long seconds, string expected)
        {
            Assert.Equal(expected, PlayerInstalls.DescribeWait(seconds));
        }
    }
}
