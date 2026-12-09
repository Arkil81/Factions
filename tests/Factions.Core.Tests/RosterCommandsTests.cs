using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>The roster verbs behind the chat verb, the bridge verb and the Rosters window.</summary>
    public class RosterCommandsTests
    {
        private static WorldModel World(out FactionState st, out SpatialNode yard)
        {
            var cat = new ArmedCatalogue().Add("Gunship", 900, "Small").Add("Warship", 25000, "Large");
            var recipes = new CostRecipes();
            recipes.CostByPrefab["Gunship"] = 100;
            recipes.CostByPrefab["Warship"] = 5000;
            WorldModel world = Yard(cat, recipes, out yard);
            yard.ShipStock.Remove("Hauler");
            yard.ShipStock["Gunship"] = 3;
            SpatialNode foreign = world.Graph.Add(new Vec3(90, 0, 0), 1.0, "ENEMY");
            foreign.OwnerFactionTag = "E";
            st = new FactionState { Tag = "F", IsPlayerFaction = true };
            HullRegistry.Reconcile(st, world, null);
            return world;
        }

        private static RosterCommands.Result Run(FactionState st, WorldModel world, string line)
        {
            return RosterCommands.Run(st, world, world.Tuning, line.Split(' '), 0);
        }

        [Fact]
        public void Add_CreatesARoster_WithItsCompositionAndOptions()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);

            RosterCommands.Result r = Run(st, world, "add defend Warship:1,Gunship:4 squadrons=3 target=YARD name=Home priority=2");

            Assert.True(r.Ok, r.Text);
            Assert.True(r.Changed);
            FleetRoster roster = Assert.Single(st.Rosters);
            Assert.Equal("R-001", roster.Id);
            Assert.Equal(RosterDuty.Defend, roster.Duty);
            Assert.Equal(3, roster.Squadrons);
            Assert.Equal("YARD", roster.TargetNodeId);
            Assert.Equal("Home", roster.Name);
            Assert.Equal(2, roster.Priority);
            Assert.Equal("Warship:1,Gunship:4", string.Join(",", roster.Slots.Select(s => s.PrefabId + ":" + s.Count)));
            Assert.Equal("R-001 \"Home\" Defend x3: Warship 0/3 Gunship 0/12 target=YARD priority=2",
                RosterCommands.Describe(st, roster));
        }

        [Theory]
        [InlineData("add hunt Gunship:1", "Unknown duty")]
        [InlineData("add raid Nothing:1", "not a design your yards can build")]
        [InlineData("add raid Gunship:0", "is not <design>:<count>")]
        [InlineData("add raid Gunship:1 home=ENEMY", "is not yours")]
        [InlineData("add defend Gunship:1 target=ENEMY", "a Defend roster is stationed at a node you own")]
        [InlineData("add raid Gunship:1 colour=red", "Unknown option")]
        public void Add_RefusesWhatItCannotKeep(string line, string because)
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);

            RosterCommands.Result r = Run(st, world, line);

            Assert.False(r.Ok);
            Assert.Contains(because, r.Text);
            Assert.Empty(st.Rosters);
        }

        // ---- concurrent= (FAC-630) ---------------------------------------------------------------

        [Fact]
        public void Concurrent_ABareNumber_SetsEverySlot_AndDescribeShowsIt()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);

            RosterCommands.Result r = Run(st, world, "add raid Warship:1,Gunship:4 concurrent=3");

            Assert.True(r.Ok, r.Text);
            FleetRoster roster = Assert.Single(st.Rosters);
            Assert.Equal(new[] { 3, 3 }, roster.Slots.Select(s => s.Concurrent).ToArray());
            Assert.Contains("Gunship 0/4 (3 at once)", RosterCommands.Describe(st, roster));
        }

        [Fact]
        public void Concurrent_PerDesign_SetsOnlyThatSlot_AndZeroRestoresTheDefault()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            Assert.True(Run(st, world, "add raid Warship:1,Gunship:4 concurrent=2").Ok);

            RosterCommands.Result r = Run(st, world, "set R-001 concurrent=gunship:0");

            Assert.True(r.Ok, r.Text);
            Assert.Equal(new[] { 2, 0 }, st.Rosters[0].Slots.Select(s => s.Concurrent).ToArray());
        }

        /// <summary>The Rosters window resends the whole composition with slots= on every edit and carries no
        /// concurrency, so a design that stays must keep what the player set by verb.</summary>
        [Fact]
        public void Concurrent_SurvivesASlotsResend_ForADesignThatStays()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            Assert.True(Run(st, world, "add raid Gunship:4 concurrent=5").Ok);

            Assert.True(Run(st, world, "set R-001 slots=Gunship:10,Warship:1").Ok);

            FleetRoster roster = st.Rosters[0];
            Assert.Equal(5, roster.Slots.Single(s => s.PrefabId == "Gunship").Concurrent);
            Assert.Equal(0, roster.Slots.Single(s => s.PrefabId == "Warship").Concurrent);
        }

        [Theory]
        [InlineData("set R-001 concurrent=-1", "from 0 to")]
        [InlineData("set R-001 concurrent=Warship:2", "no slot for 'Warship'")]
        [InlineData("set R-001 concurrent=Gunship:x", "is not <design>:<n>")]
        [InlineData("set R-001 concurrent=4 colour=red", "Unknown option")]
        public void Concurrent_ARefusedEdit_LeavesTheSlotsAsTheyWere(string line, string because)
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            Assert.True(Run(st, world, "add raid Gunship:4 concurrent=2").Ok);

            RosterCommands.Result r = Run(st, world, line);

            Assert.False(r.Ok);
            Assert.Contains(because, r.Text);
            Assert.Equal(2, st.Rosters[0].Slots[0].Concurrent);
        }

        [Fact]
        public void ARaidRoster_MayTargetAnyonesNode()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);

            Assert.True(Run(st, world, "add raid Gunship:2 target=ENEMY").Ok);
            Assert.Equal("ENEMY", st.Rosters[0].TargetNodeId);
        }

        [Fact]
        public void Set_ChangesOnlyWhatItNames_AndARefusalChangesNothing()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            Run(st, world, "add raid Gunship:2 home=YARD");

            Assert.True(Run(st, world, "set R-001 squadrons=4 home=-").Ok);
            Assert.False(Run(st, world, "set R-001 squadrons=9 slots=Nothing:1").Ok);

            FleetRoster r = st.Rosters[0];
            Assert.Equal(4, r.Squadrons);
            Assert.Null(r.HomeNodeId);
            Assert.Equal("Gunship", r.Slots.Single().PrefabId);
        }

        [Fact]
        public void Assign_PlacesHullsByHand_AndAutoFillLeavesThem()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            Run(st, world, "add standby Gunship:1");
            Run(st, world, "add defend Gunship:3 target=YARD priority=9");

            Assert.True(Run(st, world, "assign R-001 H2,H3").Ok);
            HullRegistry.AutoFill(st, st.Rosters);

            Assert.Equal(new[] { "H2", "H3" }, st.Hulls.Where(h => h.RosterId == "R-001").Select(h => h.Id));
            Assert.Equal(new[] { "H1" }, st.Hulls.Where(h => h.RosterId == "R-002").Select(h => h.Id));
        }

        [Fact]
        public void Assign_RefusesAHullTheRosterHasNoSlotFor()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            yard.ShipStock["Warship"] = 1;
            HullRegistry.Reconcile(st, world, null);
            Run(st, world, "add raid Gunship:2");
            string warship = st.Hulls.Single(h => h.PrefabId == "Warship").Id;

            RosterCommands.Result r = Run(st, world, "assign R-001 " + warship);

            Assert.False(r.Ok);
            Assert.Contains("has no slot for", r.Text);
        }

        [Fact]
        public void Unassign_KeepsAHullFree_AndAuto_HandsItBack()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            Run(st, world, "add defend Gunship:3 target=YARD");
            HullRegistry.AutoFill(st, st.Rosters);

            Run(st, world, "unassign H1");
            HullRegistry.AutoFill(st, st.Rosters);
            Assert.Null(HullRegistry.Find(st, "H1").RosterId);

            Run(st, world, "auto H1");
            HullRegistry.AutoFill(st, st.Rosters);
            Assert.Equal("R-001", HullRegistry.Find(st, "H1").RosterId);
        }

        [Fact]
        public void Remove_FreesTheRostersHulls_AndTheIdIsNeverReused()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            Run(st, world, "add defend Gunship:3 target=YARD");
            Run(st, world, "assign R-001 H1");

            Assert.True(Run(st, world, "remove R-001").Ok);
            Assert.True(Run(st, world, "add raid Gunship:1").Ok);

            Assert.DoesNotContain(st.Hulls, h => h.RosterId == "R-001" || h.Manual);
            Assert.Equal("R-002", st.Rosters.Single().Id);
        }

        [Fact]
        public void Name_LabelsAHull()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);

            Assert.True(Run(st, world, "name H2 Iron Vigil").Ok);

            Assert.Equal("Iron Vigil", HullRegistry.Find(st, "h2").Name);
            Assert.Contains("H2 \"Iron Vigil\" Gunship Parked YARD free", RosterCommands.Run(st, world, world.Tuning,
                new[] { "hulls", "design=gun" }, 0).Text);
        }

        [Fact]
        public void AnNpc_HasNoRosterVerbs()
        {
            FactionState st; SpatialNode yard;
            WorldModel world = World(out st, out yard);
            st.IsPlayerFaction = false;

            Assert.False(Run(st, world, "list").Ok);
        }
    }
}
