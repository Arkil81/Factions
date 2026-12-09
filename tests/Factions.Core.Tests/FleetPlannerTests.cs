using System.Collections.Generic;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>FAC-592. An NPC with squadron rosters builds its combat fleet to them, and the yard
    /// never swaps a planned warship for a drone that finishes sooner.
    ///
    /// <para>Live 2026-12-03/04 on production: FCTM finished 178 RailDrones and no large hull; 37
    /// <c>BUILD_RESELECTED from=GE_FactorumWarshipD to=DS_Factorum_RailDrone reason=sooner</c>.</para></summary>
    public class FleetPlannerTests
    {
        private const string Planned = "testplan";

        private static FleetRoster Roster(string id, int squadrons, params object[] hullCountPairs)
        {
            var r = new FleetRoster { Id = id, Duty = "Raid", Squadrons = squadrons };
            for (int i = 0; i + 1 < hullCountPairs.Length; i += 2)
                r.Slots.Add(new FleetRosterSlot { PrefabId = (string)hullCountPairs[i], Count = (int)hullCountPairs[i + 1] });
            return r;
        }

        // ---- the plan --------------------------------------------------------------------------

        [Fact]
        public void Plan_SumsCountTimesSquadrons_PerHull_InTheOrderHullsAreFirstNamed()
        {
            var rosters = new List<FleetRoster>
            {
                Roster("raid", 2, "Warship", 1, "Gunship", 3, "Drone", 20),
                Roster("guard", 3, "Gunship", 2, "Drone", 10),
            };
            rosters[0].Slots[2].Concurrent = 2;
            rosters[1].Slots[1].Concurrent = 4;

            List<DoctrineLine> lines = FleetPlanner.Plan(rosters, null);

            Assert.Equal(new[] { "Warship", "Gunship", "Drone" }, lines.ConvertAll(l => l.PrefabId).ToArray());
            Assert.Equal(new[] { 2, 12, 70 }, lines.ConvertAll(l => l.TargetCount).ToArray());
            Assert.Equal(new[] { 1, 1, 4 }, lines.ConvertAll(l => l.MaxConcurrent).ToArray());
            Assert.True(lines[0].Priority > lines[1].Priority && lines[1].Priority > lines[2].Priority);
            Assert.Equal("PL-Warship", lines[0].Id);
        }

        /// <summary>Tens of rosters and squadrons: lines grow with distinct hulls, never with squadrons,
        /// and no count is clamped.</summary>
        /// <summary>FAC-630. A player's slot with no concurrency of its own plans one in progress per
        /// yard; an NPC's still plans one at a time; an explicit cap is kept for both; and a per-yard
        /// slot beats a capped slot of the same hull.</summary>
        [Fact]
        public void Plan_AnUnsetSlot_IsPerYardForAPlayer_AndOneForAnNpc()
        {
            var rosters = new List<FleetRoster> { Roster("A", 1, "Drone", 200, "Gunship", 4) };
            rosters[0].Slots[1].Concurrent = 2;

            List<DoctrineLine> npc = FleetPlanner.Plan(rosters, null);
            List<DoctrineLine> player = FleetPlanner.Plan(rosters, null, true);

            Assert.Equal(new[] { 1, 2 }, npc.ConvertAll(l => l.MaxConcurrent).ToArray());
            Assert.Equal(new[] { DoctrineLine.ConcurrencyPerYard, 2 }, player.ConvertAll(l => l.MaxConcurrent).ToArray());

            rosters.Add(Roster("B", 1, "Gunship", 1));   // unset: per yard for a player
            Assert.Equal(DoctrineLine.ConcurrencyPerYard, FleetPlanner.Plan(rosters, null, true)[1].MaxConcurrent);
            Assert.Equal(2, FleetPlanner.Plan(rosters, null)[1].MaxConcurrent);
        }

        [Fact]
        public void Plan_ScalesWithRostersAndSquadrons_WithoutACap()
        {
            var rosters = new List<FleetRoster>();
            for (int i = 0; i < 60; i++) rosters.Add(Roster("r" + i, 40, "Warship", 1, "Drone", 20));

            List<DoctrineLine> lines = FleetPlanner.Plan(rosters, null);

            Assert.Equal(2, lines.Count);
            Assert.Equal(60 * 40, lines[0].TargetCount);
            Assert.Equal(60 * 40 * 20, lines[1].TargetCount);
        }

        [Fact]
        public void Plan_SkipsARosterWithNoSquadrons_AndEmptySlots()
        {
            var rosters = new List<FleetRoster>
            {
                Roster("off", 0, "Warship", 1),
                Roster("on", 1, "Drone", 5, "", 3, "Gunship", 0),
            };

            List<DoctrineLine> lines = FleetPlanner.Plan(rosters, null);

            Assert.Equal("Drone", Assert.Single(lines).PrefabId);
            Assert.Empty(FleetPlanner.Plan(null, null));
        }

        [Fact]
        public void Plan_KeepsALinesObjectAcrossRebuilds_SoItsLogDedupSurvives()
        {
            var rosters = new List<FleetRoster> { Roster("raid", 1, "Drone", 5) };
            List<DoctrineLine> first = FleetPlanner.Plan(rosters, null);
            first[0].LastLogSignature = "seen";

            rosters[0].Squadrons = 2;
            List<DoctrineLine> second = FleetPlanner.Plan(rosters, first);

            Assert.Same(first[0], second[0]);
            Assert.Equal(10, second[0].TargetCount);
            Assert.Equal("seen", second[0].LastLogSignature);
        }

        [Fact]
        public void TheFactorumDefault_IsTwoRaidSquadronsAndOneGuardSquadron_OfOneWarshipThreeGunshipsTwentyDrones()
        {
            var tuning = new FactionTuning();
            List<DoctrineLine> lines = FleetPlanner.Plan(FleetPlanner.RostersFor(tuning, "Factorum"), null);

            Assert.Equal(new[] { "GE_FactorumWarshipD", "FactorumEliteGunship", "DS_Factorum_RailDrone" },
                         lines.ConvertAll(l => l.PrefabId).ToArray());
            Assert.Equal(new[] { 3, 9, 60 }, lines.ConvertAll(l => l.TargetCount).ToArray());
        }

        [Fact]
        public void APlayerFaction_PlansNothing_WhateverItsPersonality()
        {
            var tuning = new FactionTuning();
            var st = new FactionState { Tag = "P", PersonalityId = "factorum", IsPlayerFaction = true };
            var log = new List<string>();

            FleetPlanner.Refresh(st, tuning, log);

            Assert.Empty(st.PlannedDoctrine);
            Assert.False(FleetPlanner.RunsCombat(st));
            Assert.DoesNotContain(log, l => l.Contains("FLEET_PLAN"));
        }

        [Fact]
        public void Refresh_LogsThePlanOnChangeOnly()
        {
            var tuning = new FactionTuning();
            var st = new FactionState { Tag = "F", PersonalityId = "factorum" };
            var first = new List<string>();
            var second = new List<string>();

            FleetPlanner.Refresh(st, tuning, first);
            FleetPlanner.Refresh(st, tuning, second);

            Assert.Contains(first, l => l == "F FLEET_PLAN rosters=raid:2,guard:1 hulls=GE_FactorumWarshipD:3,FactorumEliteGunship:9,DS_Factorum_RailDrone:60");
            Assert.Empty(second);
        }

        // ---- the yard --------------------------------------------------------------------------

        /// <summary>THE DEFECT. A Raid demand is waiting and a drone finishes far sooner than the
        /// warship, but the planned faction's warship build is placed by hull, survives every pass,
        /// and no role build is opened for the demand.</summary>
        [Fact]
        public void APlannedNpc_KeepsItsWarshipBuild_UnderARaidDemandADroneWouldFinishSooner()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = PlanYard(Planned, out yard, out st);
            var mgr = new ShipyardManager { PrefabListPicker = (r, t) => r == "Raid" ? new[] { "Drone", "Warship" } : new string[0] };

            var log = new List<string>();
            for (int pass = 0; pass < 5; pass++)
            {
                PostRaidDemand(world, yard);
                mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);
                world.UtcNow = world.UtcNow.AddMinutes(10);
            }

            BuildQueueEntry warship = yard.BuildQueue.Find(e => e.PrefabId == "Warship");
            Assert.NotNull(warship);
            Assert.True(ShipyardManager.IsNamedByHull(warship));
            Assert.DoesNotContain(yard.BuildQueue, e => e.Role == "Raid");
            Assert.DoesNotContain(log, l => l.Contains("BUILD_RESELECTED"));
            Assert.Contains(log, l => l.Contains("DOCTRINE_BUILD line=PL-Warship"));
            Assert.Contains(log, l => l.Contains("BUILD_QUEUED_BY_PLAN role=- node=YARD prefab=Warship"));
            Assert.DoesNotContain(log, l => l.Contains("BUILD_QUEUED_BY_PLAYER"));
        }

        /// <summary>The plan is met, so nothing is building, and a Raid demand arrives: it is pressure,
        /// not a drone build.</summary>
        [Fact]
        public void APlannedNpcWhosePlanIsMet_AnswersARaidDemandWithPressure_NotABuild()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = PlanYard(Planned, out yard, out st);
            yard.ShipStock["Warship"] = 1;
            yard.ShipStock["Drone"] = 4;
            var mgr = new ShipyardManager { PrefabListPicker = (r, t) => r == "Raid" ? new[] { "Drone" } : new string[0] };

            PostRaidDemand(world, yard);
            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.Empty(yard.BuildQueue);
            Assert.Contains(log, l => l.Contains("DOCTRINE_PRESSURE role=Raid node=YARD") && l.Contains("line=PL-Warship have=1/1"));
        }

        /// <summary>The paired direction: the same yard and demand for an NPC with no roster still opens
        /// a Raid build from the per-build chooser. Without this the test above passes under a gate that
        /// stops every NPC building combat hulls.</summary>
        [Fact]
        public void AnNpcWithoutARoster_StillBuildsForItsRaidDemand()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = PlanYard("trader", out yard, out st);
            var mgr = new ShipyardManager { PrefabListPicker = (r, t) => r == "Raid" ? new[] { "Drone", "Warship" } : new string[0] };

            PostRaidDemand(world, yard);
            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.Contains(yard.BuildQueue, e => e.Role == "Raid");
            Assert.DoesNotContain(log, l => l.Contains("FLEET_PLAN"));
        }

        /// <summary>A role build from before the plan is left to finish rather than reselected.</summary>
        [Fact]
        public void APlannedNpcsRaidBuildFromBeforeThePlan_IsNotReselected()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = PlanYard(Planned, out yard, out st);
            var mgr = new ShipyardManager { PrefabListPicker = (r, t) => r == "Raid" ? new[] { "Drone", "Warship" } : new string[0] };
            var incumbent = new BuildQueueEntry
            {
                Id = "Raid:001", Role = "Raid", PrefabId = "Warship",
                CreatedUtc = world.UtcNow, ExpiresUtc = world.UtcNow.AddHours(24),
            };
            incumbent.Bom["Comp:Steel"] = 34000;
            incumbent.Collected["Comp:Steel"] = 1000;
            yard.BuildQueue.Add(incumbent);

            PostRaidDemand(world, yard);
            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.Contains(yard.BuildQueue, e => e.Id == "Raid:001" && e.PrefabId == "Warship");
            Assert.DoesNotContain(log, l => l.Contains("BUILD_RESELECTED"));
        }

        /// <summary>The terror budget posts a Raid demand for an unplanned faction and nothing for a
        /// planned one.</summary>
        [Theory]
        [InlineData(Planned, false)]
        [InlineData("trader", true)]
        public void TheProactiveCombatTarget_PostsOnlyForAnUnplannedNpc(string personality, bool expectDemand)
        {
            SpatialNode yard; FactionState st;
            WorldModel world = PlanYard(personality, out yard, out st);
            st.TerrorStandingDps = 500000;
            var mgr = new ShipyardManager { PrefabListPicker = (r, t) => new string[0] };

            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.Equal(expectDemand, log.Exists(l => l.Contains("SHIP_DEMAND_PROACTIVE role=Raid")));
        }

        private static void PostRaidDemand(WorldModel world, SpatialNode yard)
        {
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F", Kind = "Ship:Raid", NodeId = yard.Id,
                ExpiresUtc = world.UtcNow.AddMinutes(30),
            });
        }

        /// <summary>A yard with a 25 kDps large warship whose BOM is fifty times a 2.3 kDps drone's, and
        /// a <c>testplan</c> roster of one warship and four drones.</summary>
        private static WorldModel PlanYard(string personality, out SpatialNode yard, out FactionState st)
        {
            var cat = new ArmedCatalogue()
                .Add("Warship", 25000, "Large")
                .Add("Drone", 2286, "Small");
            var recipes = new CostRecipes();
            recipes.CostByPrefab["Warship"] = 34000;
            recipes.CostByPrefab["Drone"] = 676;
            WorldModel world = ArmedYard.Yard(cat, recipes, out yard);
            world.Tuning.PersonalityRosters[Planned] = new List<FleetRoster> { Roster("raid", 1, "Warship", 1, "Drone", 4) };
            st = new FactionState { Tag = "F", PersonalityId = personality };
            return world;
        }
    }
}
