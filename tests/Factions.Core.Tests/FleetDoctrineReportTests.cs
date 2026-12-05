using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// <see cref="FleetDoctrineReport"/> — the pressure no roster answers and the census the Fleet window
    /// shows beside the rosters, plus the per-line counts the evaluator reads for a planned line.
    ///
    /// <para>The rule these tests exist to hold is "never a second computation": pressure is attributed
    /// by the same predicate the <c>DOCTRINE_PRESSURE</c> log line uses, and the census agrees with the
    /// evaluator's own per-line flight count.</para>
    ///
    /// <para>Seeds and clocks are explicit throughout (<see cref="TestSupport.World"/> fixes both),
    /// so a demand's TTL and a fleet's arrival are decided by the test rather than by the wall
    /// clock.</para>
    /// </summary>
    public class FleetDoctrineReportTests
    {
        private static readonly DateTime Now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>Which roles a hull fits is read off the hull, so the report needs a catalogue to
        /// attribute pressure at all: haulers carry cargo, the gunboat is armed, the miner has a drill
        /// and (as every SE miner does) a hold. Anything unlisted fits nothing.</summary>
        private sealed class Catalogue : IPrefabCatalogue
        {
            private static readonly HashSet<string> Cargo = new HashSet<string> { "Hauler", "BigHauler", "Ridill", "Low", "High" };
            public long CargoLiters(string prefabId) { return Cargo.Contains(prefabId) ? 5000 : 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                return prefabId == "Gunboat" ? new[] { new WeaponBand { Dps = 500, RangeM = 800 } } : new WeaponBand[0];
            }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return prefabId == "Ridill" ? 1.0 : 0; }
        }

        private static WorldModel MakeWorld()
        {
            WorldModel world = TestSupport.World(seed: 7);
            world.UtcNow = Now;
            world.PrefabCatalogue = new Catalogue();
            return world;
        }

        private static FactionState MakeFaction(string tag = "EXP")
        {
            return new FactionState { Tag = tag, IsPlayerFaction = true };
        }

        private static SpatialNode AddYard(WorldModel world, string id, string tag, double x = 0)
        {
            SpatialNode n = world.Graph.Add(new Vec3(x, 0, 0), 1.0, id);
            n.OwnerFactionTag = tag;
            n.HoldStrength = 1.0;
            n.StableStationId = 42;
            n.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            return n;
        }

        private static void PostShipDemand(WorldModel world, FactionState st, string role, string nodeId,
            string destNodeId = null, bool destinedForSale = false)
        {
            world.Demand.Post(DemandEntry.ForShip(st.Tag, role, nodeId, world.UtcNow.AddHours(6),
                destNodeId: destNodeId, minCargoLiters: 1, postedUtc: world.UtcNow,
                destinedForSale: destinedForSale));
        }

        private static void AddFlight(FactionState st, WorldModel world, string prefabId, int count,
            string home, string fleetId = "F00001")
        {
            st.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Trade,
                FleetId = fleetId,
                OriginNodeId = home,
                ReturnNodeId = home,
                TargetNodeId = home,
                ShipPrefabId = prefabId,
                ConvoySize = count,
                DepartedUtc = world.UtcNow,
                EstimatedArrivalUtc = world.UtcNow.AddHours(6),
            });
        }

        // ---- a planned line's counts come from the manager's own helpers -----------------------

        [Fact]
        public void PlannedLineHave_IsParkedLessTheShelf_PlusFlying()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            SpatialNode yard = AddYard(world, "N1", st.Tag);
            yard.ShipStock["Hauler"] = 3;
            // One of the three is on the shelf: never "ours" for a roster's count.
            yard.ListedForSale["Hauler"] = 1;
            AddFlight(st, world, "Hauler", 2, "N1");

            DoctrineLine line = StandingOrderFixtures.AddKeep(st, "Hauler", 6);

            Assert.Equal(4, ShipyardManager.CountDoctrineHave(world, st, line));
            Assert.Equal(2, ShipyardManager.CountDoctrineHullsInFlight(st, line));
        }

        [Fact]
        public void PlannedLineBuilding_CountsEveryYardsQueue_ButNotTheShelfs()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            SpatialNode a = AddYard(world, "N1", st.Tag);
            SpatialNode b = AddYard(world, "N2", st.Tag, x: 5000);
            a.BuildQueue.Add(new BuildQueueEntry { PrefabId = "Hauler", Role = "Trade" });
            b.BuildQueue.Add(new BuildQueueEntry { PrefabId = "Hauler", Role = "Trade" });
            b.BuildQueue.Add(new BuildQueueEntry { PrefabId = "Hauler", Role = "Trade", DestinedForSale = true });

            DoctrineLine line = StandingOrderFixtures.AddKeep(st, "Hauler", 6);

            // A planned line has no scope: every yard's builds count, whoever queued them.
            Assert.Null(line.ScopeNodeId);
            Assert.Equal(2, ShipyardManager.CountDoctrineBuildsInProgress(world, st.Tag, line));
        }

        // ---- pressure attribution ---------------------------------------------------------------

        [Fact]
        public void Pressure_AKeepRosterAnswers_IsNotUnlined()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            StandingOrderFixtures.AddKeep(st, "Hauler", 2);

            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9");

            Assert.Empty(FleetDoctrineReport.Build(world, st).Unlined);
        }

        [Fact]
        public void Pressure_AStandbyRosterOfTheSameHull_IsUnlined()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            // Standby holds its hulls, so the work they would fit waits: the roster plans the hull but
            // does not answer the demand.
            StandingOrderFixtures.AddRoster(st, RosterDuty.Standby, "Hauler", 2);

            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9");

            FleetDoctrineReport report = FleetDoctrineReport.Build(world, st);
            Assert.Single(st.PlannedDoctrine);
            Assert.Equal("Trade", Assert.Single(report.Unlined).Role);
        }

        [Fact]
        public void Pressure_AMineRosterAnswersMineOnly_ThoughItsHullFitsTradeToo()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            StandingOrderFixtures.AddRoster(st, RosterDuty.Mine, "Ridill", 2);   // drill and hold

            PostShipDemand(world, st, "Mine", "N1", destNodeId: "N8");
            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9");

            FleetDoctrineReport report = FleetDoctrineReport.Build(world, st);
            Assert.Equal("Trade", Assert.Single(report.Unlined).Role);
        }

        [Fact]
        public void Pressure_APatrolRosterAnswersPatrol_NotRaid()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            StandingOrderFixtures.AddRoster(st, RosterDuty.Patrol, "Gunboat", 2);

            PostShipDemand(world, st, "Raid", "N1", destNodeId: "N8");
            PostShipDemand(world, st, "Patrol", "N1", destNodeId: "N9");

            Assert.Equal("Raid", Assert.Single(FleetDoctrineReport.Build(world, st).Unlined).Role);
        }

        [Fact]
        public void Pressure_ARosterAnswers_OnlyByAHullThatFitsTheRole()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            // Keep answers any role, but a miner fits Mine and Trade and no combat: "a role with no
            // hull is not built" is the design, and this row keeps the omission visible.
            StandingOrderFixtures.AddKeep(st, "Ridill", 1);

            PostShipDemand(world, st, "Raid", "N1", destNodeId: "N9");

            DoctrinePressureRow row = Assert.Single(FleetDoctrineReport.Build(world, st).Unlined);
            Assert.Equal("Raid", row.Role);
            Assert.Equal("N1", row.NodeId);
            Assert.Equal(1, row.Demands);
        }

        [Fact]
        public void Pressure_AKeepRosterOfACombatHull_AnswersRaidAndPatrolBoth()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            StandingOrderFixtures.AddKeep(st, "Gunboat", 2);

            PostShipDemand(world, st, "Raid", "N1", destNodeId: "N9");
            PostShipDemand(world, st, "Patrol", "N1", destNodeId: "N9");
            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9");

            Assert.Equal("Trade", Assert.Single(FleetDoctrineReport.Build(world, st).Unlined).Role);
        }

        [Fact]
        public void Pressure_OfAPausedRoster_ReadsAsUnlined()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            // Zero squadrons: the roster plans nothing and answers nothing, so the work it is not
            // doing shows as work nobody is doing.
            StandingOrderFixtures.AddKeep(st, "Hauler", 2, paused: true);

            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9");

            Assert.Equal("Trade", Assert.Single(FleetDoctrineReport.Build(world, st).Unlined).Role);
        }

        [Fact]
        public void Pressure_CountsEveryDemandInTheGroup_NotTheGroup()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);

            // Three blocked routes out of one node: the number of routes waiting IS the size of the
            // pressure, which is why the destination keys the demand.
            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N7");
            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N8");
            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9");

            Assert.Equal(3, Assert.Single(FleetDoctrineReport.Build(world, st).Unlined).Demands);
        }

        [Fact]
        public void Pressure_ExcludesShelfDemands()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);

            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9", destinedForSale: true);

            // The store's hulls are a different purpose with a different buyer.
            Assert.Empty(FleetDoctrineReport.Build(world, st).Unlined);
        }

        // ---- census -----------------------------------------------------------------------------

        [Fact]
        public void Census_CountsParkedAndFlyingPerPrefab()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            SpatialNode a = AddYard(world, "N1", st.Tag);
            SpatialNode b = AddYard(world, "N2", st.Tag, x: 5000);
            a.ShipStock["Hauler"] = 2;
            b.ShipStock["Hauler"] = 1;
            b.ShipStock["Drone"] = 4;
            AddFlight(st, world, "Hauler", 2, "N1");
            AddFlight(st, world, "Drone", 1, "N2", fleetId: "F00002");

            FleetDoctrineReport report = FleetDoctrineReport.Build(world, st);

            Assert.Equal(2, report.Census.Count);
            // Ordered by prefab id, so two snapshots of an unchanged world read identically.
            Assert.Equal("Drone", report.Census[0].PrefabId);
            Assert.Equal(4, report.Census[0].Parked);
            Assert.Equal(1, report.Census[0].Flying);
            Assert.Equal("Hauler", report.Census[1].PrefabId);
            Assert.Equal(3, report.Census[1].Parked);
            Assert.Equal(2, report.Census[1].Flying);
        }

        [Fact]
        public void Census_Flying_AgreesWithTheManagersPerLineCount()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            AddFlight(st, world, "Hauler", 3, "N1");
            // A mixed squadron is credited member by member, the second of the two shapes the
            // per-line helper credits.
            st.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid,
                FleetId = "F00002",
                OriginNodeId = "N1",
                ReturnNodeId = "N1",
                TargetNodeId = "N1",
                Squadron = new List<string> { "Hauler", "Nagamaki" },
                DepartedUtc = world.UtcNow,
                EstimatedArrivalUtc = world.UtcNow.AddHours(6),
            });

            // The census aggregates every prefab in one pass while the manager counts one line at a
            // time. This is the assertion that keeps the two from drifting.
            var unscoped = new DoctrineLine { Id = "FD-999", PrefabId = "Hauler", TargetCount = 1 };
            FleetDoctrineReport report = FleetDoctrineReport.Build(world, st);

            long censusFlying = 0;
            foreach (FleetCensusRow row in report.Census)
                if (row.PrefabId == "Hauler") censusFlying = row.Flying;

            Assert.Equal(ShipyardManager.CountDoctrineHullsInFlight(st, unscoped), censusFlying);
            Assert.Equal(4, censusFlying);
        }

        [Fact]
        public void Census_ExcludesResolvedAndInterceptedFleets()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            AddYard(world, "N1", st.Tag);
            AddFlight(st, world, "Hauler", 1, "N1", fleetId: "F00001");
            // PendingFleetAction is a struct, so the flags go on at construction rather than being
            // set through the list indexer afterwards -- which would mutate a copy.
            st.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Trade,
                FleetId = "F00002",
                OriginNodeId = "N1",
                ReturnNodeId = "N1",
                TargetNodeId = "N1",
                ShipPrefabId = "Hauler",
                ConvoySize = 5,
                DepartedUtc = world.UtcNow,
                EstimatedArrivalUtc = world.UtcNow.AddHours(6),
                Resolved = true,
            });
            st.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Trade,
                FleetId = "F00003",
                OriginNodeId = "N1",
                ReturnNodeId = "N1",
                TargetNodeId = "N1",
                ShipPrefabId = "Hauler",
                ConvoySize = 7,
                DepartedUtc = world.UtcNow,
                EstimatedArrivalUtc = world.UtcNow.AddHours(6),
                Intercepted = true,
            });

            FleetDoctrineReport report = FleetDoctrineReport.Build(world, st);

            // A resolved fleet's hulls are already back in ShipStock and an intercepted one's are
            // gone: counting either would double or invent stock.
            Assert.Equal(1, Assert.Single(report.Census).Flying);
        }

        [Fact]
        public void Census_ExcludesShelfStock_SoItAgreesWithEveryLineBesideIt()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            SpatialNode yard = AddYard(world, "N1", st.Tag);
            yard.ShipStock["Hauler"] = 3;
            yard.ListedForSale["Hauler"] = 3;

            FleetDoctrineReport report = FleetDoctrineReport.Build(world, st);

            // Entirely on the shelf, so entirely not ours: the row would otherwise say the faction
            // owns three of a hull no line can ever count.
            Assert.Empty(report.Census);
        }

        // ---- shape ------------------------------------------------------------------------------

        [Fact]
        public void NoRosters_StillReportsPressureAndCensus()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            SpatialNode yard = AddYard(world, "N1", st.Tag);
            yard.ShipStock["Drone"] = 6;
            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9");

            FleetDoctrineReport report = FleetDoctrineReport.Build(world, st);

            // The state the window is opened in: what is waiting and what the faction already has.
            Assert.Equal("Trade", Assert.Single(report.Unlined).Role);
            Assert.Equal("Drone", Assert.Single(report.Census).PrefabId);
        }

        [Fact]
        public void PressureAtANodeTheFactionNoLongerOwns_IsNotReported()
        {
            WorldModel world = MakeWorld();
            FactionState st = MakeFaction();
            SpatialNode lost = AddYard(world, "N1", st.Tag);
            PostShipDemand(world, st, "Trade", "N1", destNodeId: "N9");

            lost.OwnerFactionTag = "OTHER";

            Assert.Empty(FleetDoctrineReport.Build(world, st).Unlined);
        }
    }
}
