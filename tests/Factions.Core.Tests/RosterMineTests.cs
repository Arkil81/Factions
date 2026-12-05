using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Factions.Core;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The Rosters window rework (FAC-597): the Mine duty, names with spaces, and the stations and
    /// design labels the window picks from.</summary>
    public sealed class RosterMineTests
    {
        private sealed class Catalogue : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) => prefabId == "Drill" ? 30_000 : 0;
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) => new Dictionary<string, long>();
            public long Cost(string prefabId) => 0;
            public string FactionHint(string prefabId) => "All";
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) => new WeaponBand[0];
            public string GridSize(string prefabId) => "Small";
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) => new string[0];
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
                => new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            public double DryMassKg(string prefabId) => 0;
            public double DrillYieldScore(string prefabId) => prefabId == "Drill" ? 10 : 0;
        }

        private sealed class Volumes : IItemVolumeCatalogue
        {
            public double VolumeLitersPerUnit(string subTypeId) => 1.0;
        }

        private static SpatialNode Node(WorldModel world, string id, double x)
        {
            SpatialNode n = world.Graph.Add(new Vec3(x, 0, 0), 1.0, id);
            n.OwnerFactionTag = "P";
            n.HoldStrength = 1.0;
            return n;
        }

        /// <summary>Hub with one drill, an iron deposit 10 km out, and one roster of
        /// <paramref name="duty"/> based at Hub holding the drill.</summary>
        private static WorldModel Estate(string duty, out FactionState st)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            world.Tuning = TestSupport.Tuning();
            world.PrefabCatalogue = new Catalogue();
            Node(world, "Hub", 0).ShipStock["Drill"] = 1;
            SpatialNode d = Node(world, "D1", 10);
            d.Richness = 1.0;
            d.Deposit = new NodeDeposit();
            d.Deposit.Entries.Add(new DepositEntry("Iron", 1.0, 100.0));

            st = new FactionState { Tag = "P", IsPlayerFaction = true };
            st.Rosters.Add(new FleetRoster
            {
                Id = "R-001", Duty = duty, Squadrons = 1, HomeNodeId = "Hub",
                Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Drill", Count = 1 } },
            });
            HullRegistry.Refresh(st, world, world.Tuning, null);
            Assert.Equal("R-001", Assert.Single(st.Hulls).RosterId);
            return world;
        }

        private static void RunStagedSweep(OperationsManager manager, IList<FactionState> states, WorldModel world, List<string> log)
        {
            Invoke(manager, "BeginSweepForTesting", states);
            int steps = 0;
            while (!(bool)Invoke(manager, "StepSweepOnceForTesting", states, world, world.Tuning, log))
                Assert.True(++steps < 1000, "Operations sweep did not complete");
        }

        private static object Invoke(object target, string methodName, params object[] arguments)
        {
            MethodInfo method = target.GetType().GetMethod(methodName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(method);
            return method.Invoke(target, arguments);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AMineRoster_MinesFromItsHome_WithItsOwnDrill(bool staged)
        {
            FactionState st;
            WorldModel world = Estate(RosterDuty.Mine, out st);
            var log = new List<string>();
            var mgr = new OperationsManager(itemVolumes: new Volumes());

            if (staged) RunStagedSweep(mgr, new List<FactionState> { st }, world, log);
            else mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            PendingFleetAction f = Assert.Single(st.PendingFleets, p => p.Kind == ActionKind.Mine);
            Assert.Equal("Drill", f.ShipPrefabId);
            Assert.Equal("D1", f.TargetNodeId);
            Assert.Equal(0, world.Graph.Nodes["Hub"].ShipStock["Drill"]);
        }

        [Fact]
        public void AStandbyRoster_KeepsTheSameDrillHome()
        {
            FactionState st;
            WorldModel world = Estate(RosterDuty.Standby, out st);
            var log = new List<string>();

            new OperationsManager(itemVolumes: new Volumes()).Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.DoesNotContain(st.PendingFleets, p => p.Kind == ActionKind.Mine);
            Assert.Equal(1, world.Graph.Nodes["Hub"].ShipStock["Drill"]);
        }

        [Fact]
        public void AMineRostersDrill_IsHeldAwayFromHome_AndFreeAtHome()
        {
            FactionState st;
            WorldModel world = Estate(RosterDuty.Mine, out st);
            Assert.False(world.Graph.Nodes["Hub"].RosterHeld.ContainsKey("Drill"));

            world.Graph.Nodes["Hub"].ShipStock["Drill"] = 0;
            world.Graph.Nodes["D1"].ShipStock["Drill"] = 1;
            HullRegistry.Refresh(st, world, world.Tuning, null);

            Assert.Equal(1, world.Graph.Nodes["D1"].RosterHeld["Drill"]);
        }

        [Fact]
        public void DerivedOrders_FollowTheRosters_AndRankWithTheStandingOnes()
        {
            FactionState st;
            WorldModel world = Estate(RosterDuty.Mine, out st);
            st.Rosters[0].Priority = 5;
            StandingOrderFixtures.AddMineOrder(st, "Hub", 60, world.UtcNow, priority: 7);
            StandingOrderFixtures.AddMineOrder(st, "Hub", 60, world.UtcNow, priority: 1);

            List<StandingOrder> orders = RosterMine.MineOrdersByRank(st, world, world.Tuning);
            Assert.Equal(new[] { 7, 5, 1 }, orders.Select(o => o.Priority).ToArray());
            Assert.Same(orders[1], RosterMine.Find(st, "R-001"));
            Assert.Equal("Hub", orders[1].HubNodeId);

            st.Rosters[0].Squadrons = 0;
            Assert.Equal(2, RosterMine.MineOrdersByRank(st, world, world.Tuning).Count);
            Assert.Null(RosterMine.Find(st, "R-001"));

            st.Rosters[0].Squadrons = 1;
            world.Graph.Nodes["Hub"].OwnerFactionTag = "X";
            Assert.Equal(2, RosterMine.MineOrdersByRank(st, world, world.Tuning).Count);
        }

        [Fact]
        public void ARosterName_MayHoldSpaces_AndARefusalDoesNotRecitTheGrammar()
        {
            FactionState st;
            WorldModel world = Estate(RosterDuty.Mine, out st);

            RosterCommands.Result ok = RosterCommands.Run(st, world, world.Tuning,
                new[] { "set", "R-001", "name=Deep", "Core", "Crew", "priority=3" }, 0);
            Assert.True(ok.Ok, ok.Text);
            Assert.Equal("Deep Core Crew", st.Rosters[0].Name);
            Assert.Equal(3, st.Rosters[0].Priority);

            RosterCommands.Result bad = RosterCommands.Run(st, world, world.Tuning,
                new[] { "set", "R-001", "colour=red" }, 0);
            Assert.False(bad.Ok);
            Assert.DoesNotContain("roster list", bad.Text);
            Assert.Equal(RosterDuty.Mine, RosterDuty.Parse("mine"));
        }

        [Fact]
        public void StationsAndDesignLabels_RoundTrip_AndAnOlderSnapshotReadsEmpty()
        {
            var s = new WireRosters
            {
                Ok = true, Reason = "", Rosters = new WireRoster[0], Hulls = new WireHull[0], Designs = new[] { "Drill" },
                Stations = new[] { new WireRosterStation { Id = "N1", Label = "Vigil", X = 1.5, Y = -2, Z = 3 } },
                DesignInfo = new[] { new WireRosterDesign { PrefabId = "Drill", Label = "Rock Biter", Own = true } },
            };
            WireRosters back;
            Assert.True(FactionsWire.TryReadRosters(FactionsWire.WriteRosters(s), out back));
            WireRosterStation st = Assert.Single(back.Stations);
            Assert.Equal("Vigil", st.Label);
            Assert.Equal(-2, st.Y);
            WireRosterDesign d = Assert.Single(back.DesignInfo);
            Assert.Equal("Rock Biter", d.Label);
            Assert.True(d.Own);

            s.Stations = null;
            s.DesignInfo = null;
            byte[] full = FactionsWire.WriteRosters(s);
            byte[] old = new byte[full.Length - 8];   // two empty counts: what a build before them wrote
            Array.Copy(full, old, old.Length);
            Assert.True(FactionsWire.TryReadRosters(old, out back));
            Assert.Empty(back.Stations);
            Assert.Empty(back.DesignInfo);
        }
    }
}
