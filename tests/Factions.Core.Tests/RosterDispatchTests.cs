using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>Squadrons sent from rosters, and the reservation that keeps everything else off their
    /// hulls (docs/fleet-doctrine-plan.md → Slice 2 design).</summary>
    public class RosterDispatchTests
    {
        private static WorldModel World(out SpatialNode yard, out SpatialNode outpost, out SpatialNode target, out FactionState st)
        {
            var cat = new ArmedCatalogue().Add("Gunship", 900, "Small").Add("Warship", 25000, "Large");
            WorldModel world = Yard(cat, new CostRecipes(), out yard);
            yard.ShipStock.Remove("Hauler");
            outpost = world.Graph.Add(new Vec3(40, 0, 0), 1.0, "OUT");
            outpost.OwnerFactionTag = "F"; outpost.HoldStrength = 1.0;
            target = world.Graph.Add(new Vec3(200, 0, 0), 1.0, "T");
            target.OwnerFactionTag = "E"; target.HoldStrength = 0.5;
            st = new FactionState { Tag = "F", IsPlayerFaction = true, MilitaryPosture = 0.5 };
            return world;
        }

        private static FleetRoster Roster(string id, string duty, string home = null, string targetNode = null, int priority = 0,
                                          int warships = 1, int gunships = 2)
        {
            var r = new FleetRoster { Id = id, Duty = duty, Squadrons = 1, HomeNodeId = home, TargetNodeId = targetNode, Priority = priority };
            if (warships > 0) r.Slots.Add(new FleetRosterSlot { PrefabId = "Warship", Count = warships });
            if (gunships > 0) r.Slots.Add(new FleetRosterSlot { PrefabId = "Gunship", Count = gunships });
            return r;
        }

        [Fact]
        public void ADrawNotForARoster_CannotTakeARostersHull_ButAnEstimateStillCountsIt()
        {
            SpatialNode yard, outpost, target; FactionState st;
            WorldModel world = World(out yard, out outpost, out target, out st);
            yard.ShipStock["Gunship"] = 3;
            st.Rosters.Add(Roster("R-001", RosterDuty.Defend, home: "YARD", warships: 0, gunships: 2));
            HullRegistry.Refresh(st, world, world.Tuning, null);

            Assert.Equal(3, ShipPool.Available(yard, "Gunship"));
            Assert.Equal(1, ShipPool.Drawable(yard, "Gunship"));
            string prefab;
            int took = ShipPool.Consume(yard, ActionKind.Raid, world.PrefabCatalogue, 3, out prefab);
            Assert.Equal(1, took);
            Assert.Equal(2, yard.ShipStock["Gunship"]);
        }

        [Fact]
        public void ADraw_TakesOneSquadronAsComposed_HomeFirst_AndFormsAtHome()
        {
            SpatialNode yard, outpost, target; FactionState st;
            WorldModel world = World(out yard, out outpost, out target, out st);
            yard.ShipStock["Gunship"] = 1;
            outpost.ShipStock["Gunship"] = 3;
            outpost.ShipStock["Warship"] = 1;
            FleetRoster r = Roster("R-001", RosterDuty.Raid, home: "YARD");
            r.Squadrons = 2;
            st.Rosters.Add(r);
            HullRegistry.Refresh(st, world, world.Tuning, null);

            string origin; List<string> sources;
            List<string> squadron = RosterDispatch.Draw(st, world, r, out origin, out sources);

            Assert.Equal(new[] { "Warship", "Gunship", "Gunship" }, squadron);
            Assert.Equal(new[] { "OUT", "YARD", "OUT" }, sources);
            Assert.Equal("YARD", origin);
            Assert.False(yard.ShipStock.ContainsKey("Gunship") && yard.ShipStock["Gunship"] > 0);
            Assert.Equal(2, outpost.ShipStock["Gunship"]);
            Assert.Equal(2, outpost.RosterHeld["Gunship"]);
        }

        [Fact]
        public void AHandBack_PutsTheHullsBackUnderTheirReservation()
        {
            SpatialNode yard, outpost, target; FactionState st;
            WorldModel world = World(out yard, out outpost, out target, out st);
            yard.ShipStock["Gunship"] = 2;
            yard.ShipStock["Warship"] = 1;
            FleetRoster r = Roster("R-001", RosterDuty.Raid, home: "YARD");
            st.Rosters.Add(r);
            HullRegistry.Refresh(st, world, world.Tuning, null);
            string origin; List<string> sources;
            List<string> squadron = RosterDispatch.Draw(st, world, r, out origin, out sources);

            RosterDispatch.HandBack(world, squadron, sources);
            HullRegistry.Refresh(st, world, world.Tuning, null);

            Assert.Equal(2, yard.ShipStock["Gunship"]);
            Assert.Equal(0, ShipPool.Drawable(yard, "Gunship"));
            Assert.Equal(3, st.Hulls.Count(h => h.RosterId == "R-001" && h.State == HullState.Parked));
        }

        [Fact]
        public void ARaidRoster_BoundToTheTarget_ServesItBeforeAnUnboundOne_AndAnEmptyOneServesNothing()
        {
            SpatialNode yard, outpost, target; FactionState st;
            WorldModel world = World(out yard, out outpost, out target, out st);
            yard.ShipStock["Gunship"] = 4;
            st.Rosters.Add(Roster("R-001", RosterDuty.Raid, priority: 9, warships: 0, gunships: 2));
            st.Rosters.Add(Roster("R-002", RosterDuty.Raid, targetNode: "T", priority: 1, warships: 0, gunships: 2));
            st.Rosters.Add(Roster("R-003", RosterDuty.Raid, targetNode: "T", priority: 5, warships: 1, gunships: 0));
            HullRegistry.Refresh(st, world, world.Tuning, null);

            Assert.Equal("R-002", RosterDispatch.ForRaid(st, world.Tuning, "T").Id);   // R-003 has no hull
            Assert.Equal("R-001", RosterDispatch.ForRaid(st, world.Tuning, "ELSEWHERE").Id);
            Assert.Null(RosterDispatch.ForDuty(st, world.Tuning, RosterDuty.Patrol, "T"));
        }

        [Fact]
        public void ARaidDispatch_SendsTheRostersSquadron_AndTheFleetNamesTheRoster()
        {
            SpatialNode yard, outpost, target; FactionState st;
            WorldModel world = World(out yard, out outpost, out target, out st);
            yard.ShipStock["Gunship"] = 4;
            yard.ShipStock["Warship"] = 2;
            FleetRoster r = Roster("R-001", RosterDuty.Raid, home: "YARD");
            st.Rosters.Add(r);
            HullRegistry.Refresh(st, world, world.Tuning, null);
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = "T", TargetFactionTag = "E" };

            PendingFleetAction fleet;
            Assert.True(OffensiveDispatch.Dispatch(st, intent, world, world.Tuning, false, world.PrefabCatalogue,
                null, null, null, null, null, out fleet, roster: r));

            Assert.Equal("R-001", fleet.RosterId);
            Assert.Equal(new[] { "Gunship", "Gunship", "Warship" }, fleet.Squadron.OrderBy(x => x).ToArray());
            Assert.Equal("YARD", fleet.OriginNodeId);

            HullRegistry.Refresh(st, world, world.Tuning, null);
            List<Hull> away = st.Hulls.Where(h => h.State == HullState.Away && h.Where == fleet.FleetId).ToList();
            Assert.Equal(3, away.Count);
            Assert.All(away, h => Assert.Equal("R-001", h.RosterId));
        }

        [Fact]
        public void ARefusedRosterRaid_LeavesTheHullsReserved()
        {
            SpatialNode yard, outpost, target; FactionState st;
            WorldModel world = World(out yard, out outpost, out target, out st);
            yard.ShipStock["Gunship"] = 2;
            yard.ShipStock["Warship"] = 1;
            FleetRoster r = Roster("R-001", RosterDuty.Raid, home: "YARD");
            st.Rosters.Add(r);
            HullRegistry.Refresh(st, world, world.Tuning, null);
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = "T", TargetFactionTag = "E" };

            PendingFleetAction fleet;
            Assert.False(OffensiveDispatch.Dispatch(st, intent, world, world.Tuning, false, world.PrefabCatalogue,
                null, null, null, null, null, out fleet, commit: f => false, roster: r));

            Assert.Equal(2, yard.ShipStock["Gunship"]);
            Assert.Equal(1, yard.ShipStock["Warship"]);
            Assert.Equal(0, ShipPool.Drawable(yard, "Gunship"));
            Assert.Equal(0, ShipPool.Drawable(yard, "Warship"));
        }

        [Fact]
        public void Muster_FliesARostersHullsHome_AndTheyKeepTheirNames()
        {
            SpatialNode yard, outpost, target; FactionState st;
            WorldModel world = World(out yard, out outpost, out target, out st);
            outpost.ShipStock["Gunship"] = 2;
            st.Rosters.Add(Roster("R-001", RosterDuty.Defend, targetNode: "YARD", warships: 0, gunships: 2));
            HullRegistry.Refresh(st, world, world.Tuning, null);
            List<string> ids = st.Hulls.Select(h => h.Id).OrderBy(i => i).ToList();
            var log = new List<string>();

            RosterDispatch.Muster(st, world, world.Tuning, log);

            PendingFleetAction flight = Assert.Single(st.PendingFleets);
            Assert.Equal("R-001", flight.RosterId);
            Assert.Equal(2, flight.ConvoySize);
            Assert.Contains(log, l => l.StartsWith("F ROSTER_MUSTER roster=R-001 prefab=Gunship count=2 from=OUT to=YARD"));
            Assert.False(outpost.ShipStock.ContainsKey("Gunship") && outpost.ShipStock["Gunship"] > 0);

            HullRegistry.Refresh(st, world, world.Tuning, null);
            Assert.Equal(ids, st.Hulls.Where(h => h.Where == flight.FleetId).Select(h => h.Id).OrderBy(i => i).ToList());

            RosterDispatch.Muster(st, world, world.Tuning, log);
            Assert.Single(st.PendingFleets);
        }
    }
}
