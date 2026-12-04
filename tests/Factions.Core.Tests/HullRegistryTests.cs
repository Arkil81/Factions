using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>Named hulls fitted to the counts (docs/fleet-doctrine-plan.md → Slice 2 design).</summary>
    public class HullRegistryTests
    {
        private static WorldModel World(out SpatialNode yard, out FactionState st)
        {
            var cat = new ArmedCatalogue().Add("Gunship", 900, "Small").Add("Warship", 25000, "Large");
            WorldModel world = Yard(cat, new CostRecipes(), out yard);
            yard.ShipStock.Remove("Hauler");
            st = new FactionState { Tag = "F" };
            return world;
        }

        private static PendingFleetAction Fleet(string id, string origin, string prefab, int size, string roster = null)
        {
            return new PendingFleetAction
            {
                FleetId = id, ActorTag = "F", OriginNodeId = origin, ShipPrefabId = prefab, ConvoySize = size,
                RosterId = roster,
            };
        }

        private static List<string> Ids(FactionState st, HullState state, string where)
        {
            return st.Hulls.Where(h => h.State == state && h.Where == where).Select(h => h.Id).OrderBy(i => i).ToList();
        }

        [Fact]
        public void TheFirstPass_NamesEveryHull_WhereTheCountsPutIt()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 3;
            yard.ListedForSale["Gunship"] = 1;
            yard.ShipStock["Warship"] = 1;
            yard.DamagedHulls.Add(new DamagedHull { PrefabId = "Warship", Integrity = 0.4 });
            var log = new List<string>();

            HullRegistry.Reconcile(st, world, log);

            Assert.Equal(2, st.Hulls.Count(h => h.PrefabId == "Gunship" && h.State == HullState.Parked));
            Assert.Equal(1, st.Hulls.Count(h => h.PrefabId == "Gunship" && h.State == HullState.Listed));
            Assert.Equal(1, st.Hulls.Count(h => h.PrefabId == "Warship" && h.State == HullState.Parked));
            Assert.Equal(1, st.Hulls.Count(h => h.PrefabId == "Warship" && h.State == HullState.Repair));
            Assert.Equal(5, st.Hulls.Select(h => h.Id).Distinct().Count());
            Assert.Contains("F HULL_REGISTRY named=5 gone=0 hulls=5", log);
        }

        [Fact]
        public void AHullThatFlies_KeepsItsName_OutAndBack()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 3;
            HullRegistry.Reconcile(st, world, null);
            List<string> before = st.Hulls.Select(h => h.Id).OrderBy(i => i).ToList();

            yard.ShipStock["Gunship"] = 1;
            st.PendingFleets.Add(Fleet("aaaaaa", "YARD", "Gunship", 2));
            var log = new List<string>();
            HullRegistry.Reconcile(st, world, log);

            Assert.Equal(2, Ids(st, HullState.Away, "aaaaaa").Count);
            Assert.Single(Ids(st, HullState.Parked, "YARD"));
            Assert.Equal(before, st.Hulls.Select(h => h.Id).OrderBy(i => i).ToList());
            Assert.Empty(log);

            st.PendingFleets.Clear();
            yard.ShipStock["Gunship"] = 3;
            HullRegistry.Reconcile(st, world, log);

            Assert.Equal(before, Ids(st, HullState.Parked, "YARD"));
            Assert.Empty(log);
        }

        [Fact]
        public void AHullThatDoesNotComeBack_IsGone_AndANewBuildIsNamedNext()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 2;
            HullRegistry.Reconcile(st, world, null);

            yard.ShipStock["Gunship"] = 1;
            st.PendingFleets.Add(Fleet("aaaaaa", "YARD", "Gunship", 1));
            HullRegistry.Reconcile(st, world, null);
            string flown = Ids(st, HullState.Away, "aaaaaa").Single();

            st.PendingFleets.Clear();          // lost: nothing returned to stock
            var log = new List<string>();
            HullRegistry.Reconcile(st, world, log);
            Assert.DoesNotContain(st.Hulls, h => h.Id == flown);
            Assert.Contains("F HULL_REGISTRY named=0 gone=1 hulls=1", log);

            yard.ShipStock["Gunship"] = 2;      // a new hull is built
            HullRegistry.Reconcile(st, world, log);
            Assert.Contains(st.Hulls, h => h.Id == "H3");
            Assert.Contains("F HULL_REGISTRY named=1 gone=0 hulls=2", log);
        }

        /// <summary>The one case the counts cannot tell apart: a loss in flight and an identical build at
        /// the fleet's home in the same pass read as the hull coming home, and the new hull keeps the old
        /// name. No hull is miscounted.</summary>
        [Fact]
        public void ALossAndAnIdenticalBuildInOnePass_ReadAsAReturn()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 2;
            HullRegistry.Reconcile(st, world, null);
            yard.ShipStock["Gunship"] = 1;
            st.PendingFleets.Add(Fleet("aaaaaa", "YARD", "Gunship", 1));
            HullRegistry.Reconcile(st, world, null);

            st.PendingFleets.Clear();
            yard.ShipStock["Gunship"] = 2;
            HullRegistry.Reconcile(st, world, null);

            Assert.Equal(new[] { "H1", "H2" }, Ids(st, HullState.Parked, "YARD"));
        }

        [Fact]
        public void AFleetDrawnForARoster_TakesThatRostersHull_AndAFreeFleetAFreeOne()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 4;
            HullRegistry.Reconcile(st, world, null);
            st.Hulls[0].RosterId = "R-001";
            st.Hulls[1].RosterId = "R-001";

            yard.ShipStock["Gunship"] = 2;
            st.PendingFleets.Add(Fleet("rrrrrr", "YARD", "Gunship", 1, "R-001"));
            st.PendingFleets.Add(Fleet("ffffff", "YARD", "Gunship", 1));
            HullRegistry.Reconcile(st, world, null);

            Assert.Equal("R-001", st.Hulls.Single(h => h.Where == "rrrrrr").RosterId);
            Assert.Null(st.Hulls.Single(h => h.Where == "ffffff").RosterId);
        }

        [Fact]
        public void OfIdenticalHullsLost_AFreeOneIsAssumedGoneBeforeARostersHull()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 2;
            HullRegistry.Reconcile(st, world, null);
            st.Hulls[0].RosterId = "R-001";

            yard.ShipStock["Gunship"] = 1;
            HullRegistry.Reconcile(st, world, null);

            Assert.Equal("R-001", st.Hulls.Single().RosterId);
        }

        private static FleetRoster Roster(string id, string prefab, int count, int squadrons = 1, string home = null, int priority = 0)
        {
            return new FleetRoster
            {
                Id = id, Duty = RosterDuty.Defend, Squadrons = squadrons, HomeNodeId = home, Priority = priority,
                Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = prefab, Count = count } },
            };
        }

        [Fact]
        public void AutoFill_GivesAVacancyFreeHulls_ParkedAtHomeFirst_AndLeavesAManualHullAlone()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            SpatialNode other = world.Graph.Add(new Vec3(50, 0, 0), 1.0, "OTHER");
            other.OwnerFactionTag = "F";
            other.ShipStock["Gunship"] = 2;
            yard.ShipStock["Gunship"] = 2;
            HullRegistry.Reconcile(st, world, null);
            Hull manualFree = st.Hulls.First(h => h.Where == "OTHER");
            manualFree.Manual = true;

            HullRegistry.AutoFill(st, new List<FleetRoster> { Roster("R-001", "Gunship", 3, home: "OTHER") });

            List<Hull> held = st.Hulls.Where(h => h.RosterId == "R-001").ToList();
            Assert.Equal(3, held.Count);
            Assert.Null(manualFree.RosterId);
            Assert.Equal(1, held.Count(h => h.Where == "OTHER"));
        }

        [Fact]
        public void AutoFill_ReleasesTheExcess_WhenARosterShrinks_AndEveryHull_WhenItIsGone()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 4;
            HullRegistry.Reconcile(st, world, null);
            FleetRoster r = Roster("R-001", "Gunship", 2, squadrons: 2);
            var rosters = new List<FleetRoster> { r };
            HullRegistry.AutoFill(st, rosters);
            Assert.Equal(4, st.Hulls.Count(h => h.RosterId == "R-001"));

            r.Squadrons = 1;
            HullRegistry.AutoFill(st, rosters);
            Assert.Equal(2, st.Hulls.Count(h => h.RosterId == "R-001"));

            HullRegistry.AutoFill(st, new List<FleetRoster>());
            Assert.DoesNotContain(st.Hulls, h => h.RosterId != null);
        }

        [Fact]
        public void AHigherPriorityRoster_FillsFirst()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 3;
            HullRegistry.Reconcile(st, world, null);

            HullRegistry.AutoFill(st, new List<FleetRoster>
            {
                Roster("R-001", "Gunship", 2, priority: 1),
                Roster("R-002", "Gunship", 2, priority: 5),
            });

            Assert.Equal(2, st.Hulls.Count(h => h.RosterId == "R-002"));
            Assert.Equal(1, st.Hulls.Count(h => h.RosterId == "R-001"));
        }

        [Fact]
        public void Refresh_CountsTheRosterHeldHulls_ParkedAtEachNode()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 3;
            yard.ShipStock["Warship"] = 1;
            st.IsPlayerFaction = true;
            st.Rosters.Add(Roster("R-001", "Gunship", 2));

            HullRegistry.Refresh(st, world, world.Tuning, null);

            Assert.Equal(2, yard.RosterHeld["Gunship"]);
            Assert.False(yard.RosterHeld.ContainsKey("Warship"));
        }

        [Fact]
        public void AnNpcWithNoRosters_KeepsNoNames_AndHoldsNothingBack()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 3;
            st.Hulls.Add(new Hull { Serial = 1, PrefabId = "Gunship", Where = "YARD", RosterId = "gone" });
            yard.RosterHeld["Gunship"] = 1;

            HullRegistry.Refresh(st, world, world.Tuning, null);

            Assert.Empty(st.Hulls);
            Assert.Empty(yard.RosterHeld);
        }

        [Fact]
        public void HullsAndRosters_SurviveARestart()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = World(out yard, out st);
            yard.ShipStock["Gunship"] = 2;
            st.IsPlayerFaction = true;
            st.Rosters.Add(Roster("R-001", "Gunship", 1, home: "YARD", priority: 3));
            st.RosterSeq = 1;
            HullRegistry.Refresh(st, world, world.Tuning, null);
            st.Hulls[1].Name = "Vigil";
            st.Hulls[1].Manual = true;
            st.PendingFleets.Add(Fleet("rrrrrr", "YARD", "Gunship", 1, "R-001"));

            BrainDoc doc = FactionStore.ToBrainDoc(st, world.Graph.OwnedBy("F"), FactionStore.DefaultLogCap);
            FactionState loaded = FactionStore.ApplyBrainDoc(doc, new SpatialGraph());

            Assert.Equal(st.Hulls.Select(h => h.Id + h.PrefabId + h.Where + h.State + h.RosterId + h.Manual + h.Name),
                         loaded.Hulls.Select(h => h.Id + h.PrefabId + h.Where + h.State + h.RosterId + h.Manual + h.Name));
            Assert.Equal(3, loaded.NextHullSerial);
            FleetRoster r = Assert.Single(loaded.Rosters);
            Assert.Equal("R-001|Defend|1|YARD|3|Gunship:1",
                r.Id + "|" + r.Duty + "|" + r.Squadrons + "|" + r.HomeNodeId + "|" + r.Priority + "|"
                + r.Slots[0].PrefabId + ":" + r.Slots[0].Count);
            Assert.Equal(1, loaded.RosterSeq);
            Assert.Equal("R-001", loaded.PendingFleets.Single().RosterId);
        }
    }
}
