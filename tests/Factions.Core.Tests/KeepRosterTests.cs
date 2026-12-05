using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>The Keep duty: a roster whose ships are built and replaced to its count but never
    /// reserved, so they stay free for any work.</summary>
    public class KeepRosterTests
    {
        private static WorldModel World(out FactionState st, out SpatialNode yard, out SpatialNode outpost)
        {
            var cat = new ArmedCatalogue().Add("Gunship", 900, "Small").Add("Warship", 25000, "Large");
            var recipes = new CostRecipes();
            recipes.CostByPrefab["Gunship"] = 100;
            recipes.CostByPrefab["Warship"] = 5000;
            WorldModel world = Yard(cat, recipes, out yard);
            yard.ShipStock.Remove("Hauler");
            yard.ShipStock["Gunship"] = 3;
            outpost = world.Graph.Add(new Vec3(40, 0, 0), 1.0, "OUT");
            outpost.OwnerFactionTag = "F";
            outpost.HoldStrength = 1.0;
            st = new FactionState { Tag = "F", IsPlayerFaction = true };
            HullRegistry.Reconcile(st, world, null);
            return world;
        }

        private static RosterCommands.Result Run(FactionState st, WorldModel world, string line)
        {
            return RosterCommands.Run(st, world, world.Tuning, line.Split(' '), 0);
        }

        private static FleetRoster Roster(string duty, int count, int squadrons = 1)
        {
            var r = new FleetRoster { Id = "R-001", Duty = duty, Squadrons = squadrons };
            r.Slots.Add(new FleetRosterSlot { PrefabId = "Gunship", Count = count });
            return r;
        }

        [Fact]
        public void Keep_IsADuty_ThatHoldsNoHulls_AndAnswersEveryRole()
        {
            Assert.Contains(RosterDuty.Keep, RosterDuty.All);
            Assert.True(RosterDuty.HoldsNoHulls(RosterDuty.Keep));
            Assert.False(RosterDuty.HoldsNoHulls(RosterDuty.Standby));
            foreach (string role in new[] { "Trade", "Mine", "Raid", "Patrol", "Guard" })
                Assert.True(RosterDuty.Answers(RosterDuty.Keep, role), role);
            Assert.False(RosterDuty.Answers(RosterDuty.Standby, "Trade"));
        }

        [Theory]
        [InlineData(RosterDuty.Keep, 0, 3)]
        [InlineData(RosterDuty.Standby, 3, 0)]
        public void Keep_PlansItsCount_ButReservesNothing(string duty, int held, int drawable)
        {
            FactionState st; SpatialNode yard, outpost;
            WorldModel world = World(out st, out yard, out outpost);
            st.Rosters.Add(Roster(duty, 2, squadrons: 2));

            HullRegistry.Refresh(st, world, world.Tuning, null);
            FleetPlanner.Refresh(st, world.Tuning, null);

            DoctrineLine line = Assert.Single(st.PlannedDoctrine);
            Assert.Equal("Gunship", line.PrefabId);
            Assert.Equal(4, line.TargetCount);
            Assert.Equal(held, st.Hulls.Count(h => h.RosterId == "R-001"));
            Assert.Equal(drawable, ShipPool.Drawable(yard, "Gunship"));
        }

        [Fact]
        public void SetDutyKeep_FreesEveryMember_TheHandPlacedToo_AndClearsHomeAndTarget()
        {
            FactionState st; SpatialNode yard, outpost;
            WorldModel world = World(out st, out yard, out outpost);
            Assert.True(Run(st, world, "add defend Gunship:3 target=YARD home=YARD").Ok);
            Assert.True(Run(st, world, "assign R-001 H1").Ok);
            HullRegistry.AutoFill(st, st.Rosters);
            Assert.Equal(3, st.Hulls.Count(h => h.RosterId == "R-001"));

            RosterCommands.Result r = Run(st, world, "set R-001 duty=Keep");
            HullRegistry.AutoFill(st, st.Rosters);

            Assert.True(r.Ok, r.Text);
            FleetRoster roster = st.Rosters.Single();
            Assert.Equal(RosterDuty.Keep, roster.Duty);
            Assert.Null(roster.HomeNodeId);
            Assert.Null(roster.TargetNodeId);
            Assert.DoesNotContain(st.Hulls, h => h.RosterId != null || h.Manual);
        }

        [Fact]
        public void AddKeep_DropsAHomeAndATarget()
        {
            FactionState st; SpatialNode yard, outpost;
            WorldModel world = World(out st, out yard, out outpost);

            Assert.True(Run(st, world, "add keep Gunship:2 home=YARD target=YARD").Ok);

            FleetRoster roster = st.Rosters.Single();
            Assert.Null(roster.HomeNodeId);
            Assert.Null(roster.TargetNodeId);
        }

        [Fact]
        public void Assign_IntoAKeepRoster_IsRefused_AndTheHullStaysFree()
        {
            FactionState st; SpatialNode yard, outpost;
            WorldModel world = World(out st, out yard, out outpost);
            Run(st, world, "add keep Gunship:2");

            RosterCommands.Result r = Run(st, world, "assign R-001 H1");

            Assert.False(r.Ok);
            Assert.False(r.Changed);
            Assert.Equal("Roster R-001 keeps its ships free for any work, so it holds none.", r.Text);
            Hull h1 = HullRegistry.Find(st, "H1");
            Assert.Null(h1.RosterId);
            Assert.False(h1.Manual);
        }

        [Fact]
        public void HaveByDesign_ForKeep_IsTheFreePool_ForStandby_ItsMembers()
        {
            FactionState st; SpatialNode yard, outpost;
            WorldModel world = World(out st, out yard, out outpost);
            Run(st, world, "add standby Gunship:1");
            Run(st, world, "add keep Gunship:5");
            HullRegistry.AutoFill(st, st.Rosters);
            FleetRoster standby = RosterCommands.FindRoster(st, "R-001");
            FleetRoster keep = RosterCommands.FindRoster(st, "R-002");
            // A store-listed hull is the shop's, not the free pool's.
            st.Hulls.First(h => h.RosterId == null).State = HullState.Listed;

            Assert.Equal(1, RosterCommands.HaveByDesign(st, standby)["Gunship"]);
            Assert.Equal(1, RosterCommands.HaveByDesign(st, keep)["Gunship"]);
            Assert.Equal("R-002 Keep x1: Gunship 1/5", RosterCommands.Describe(st, keep));
        }

        [Fact]
        public void Muster_FliesNothingForAKeepRoster_EvenWithAHomeSetByHand()
        {
            FactionState st; SpatialNode yard, outpost;
            WorldModel world = World(out st, out yard, out outpost);
            yard.ShipStock.Remove("Gunship");
            outpost.ShipStock["Gunship"] = 2;
            FleetRoster keep = Roster(RosterDuty.Keep, 2);
            keep.HomeNodeId = "YARD";
            st.Rosters.Add(keep);
            HullRegistry.Refresh(st, world, world.Tuning, null);
            var log = new List<string>();

            RosterDispatch.Muster(st, world, world.Tuning, log);

            Assert.Empty(st.PendingFleets);
            Assert.DoesNotContain(log, l => l.Contains("ROSTER_MUSTER"));
            Assert.Equal(2, outpost.ShipStock["Gunship"]);
        }
    }
}
