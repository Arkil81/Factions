using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>FAC-684: an NPC squadron has no hull ceiling. It is sized by what the target needs and
    /// by the hulls available, as a player's roster squadron already was; the retired
    /// <c>RaidSquadronMaxHulls</c> (24) bounds nothing, even when a deployed tuning.json still
    /// carries it.</summary>
    public class NpcSortieCapTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private static WorldModel World(FactionTuning t, int fighters, float stationDps,
                                        out SpatialNode origin, out SpatialNode target)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.Tuning.NpcAttackStrengthShare = 0;   // the attack reserve is ActiveWarTests'
            w.UtcNow = T0;
            w.PrefabCatalogue = new ArmedCatalogue().Add("Fighter", 1000, "Small");
            origin = w.Graph.Add(new Vec3(0, 0, 0), 1.0, "HOME");
            origin.OwnerFactionTag = "A"; origin.HoldStrength = 1.0; origin.StableStationId = 1; origin.Radius = 40;
            origin.ShipStock["Fighter"] = fighters;
            target = w.Graph.Add(new Vec3(4000, 0, 0), 0.6, "MARK");
            target.OwnerFactionTag = "B"; target.HoldStrength = 1.0; target.Radius = 40;
            target.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = stationDps, RangeM = 800 } };
            return w;
        }

        private static PendingFleetAction Raid(WorldModel w, SpatialNode target)
        {
            FactionTuning t = w.Tuning;
            double defence = CombatStrength.OfNodeDefence(target, w.PrefabCatalogue, t);
            double want = CombatStrength.DpsForDamage(CombatStrength.DamageToDestroy(defence, t.RaidOverwhelmMargin), t);
            var intent = new FactionIntent
            {
                Kind = ActionKind.Raid, TargetNodeId = target.Id,
                TargetFactionTag = target.OwnerFactionTag, Cost = t.RaidCost,
            };
            PendingFleetAction fleet;
            Assert.True(OffensiveDispatch.Dispatch(new FactionState { Tag = "A", RngSeed = 1 }, intent, w, t, false,
                w.PrefabCatalogue, null, null, null, null, null, out fleet, null, want));
            return fleet;
        }

        [Fact]
        public void ASquadronPassesTwentyFourHulls_WhenTheTargetNeedsIt_AndStopsThere()
        {
            SpatialNode origin, target;
            WorldModel w = World(TestSupport.Tuning(), 200, 40000, out origin, out target);

            PendingFleetAction fleet = Raid(w, target);

            Assert.True(fleet.ConvoySize > 24, "past the retired 24-hull cap; got " + fleet.ConvoySize);
            Assert.True(fleet.ConvoySize < 200, "sized to the target, not the whole stock; got " + fleet.ConvoySize);
            Assert.Equal(200 - fleet.ConvoySize, origin.ShipStock["Fighter"]);
        }

        [Fact]
        public void ADeployedTuningFileStillCarryingTheRetiredKey_LimitsNothing()
        {
            FactionTuning t = TestSupport.TuningWithOverride("{ \"RaidSquadronMaxHulls\": 24 }");
            SpatialNode origin, target;
            WorldModel w = World(t, 200, 40000, out origin, out target);

            Assert.True(Raid(w, target).ConvoySize > 24);
        }

        // ---- an NPC doctrine roster is not the size of the raid -----------------------------------

        private static WorldModel RosterWorld(int free, out SpatialNode yard, out SpatialNode target,
                                              out FactionState st, out FleetRoster r)
        {
            var cat = new ArmedCatalogue().Add("Gunship", 900, "Small");
            WorldModel world = Yard(cat, new CostRecipes(), out yard);
            world.Tuning.NpcAttackStrengthShare = 0;   // the attack reserve is ActiveWarTests'
            yard.ShipStock.Remove("Hauler");
            yard.ShipStock["Gunship"] = 2 + free;
            target = world.Graph.Add(new Vec3(200, 0, 0), 1.0, "T");
            target.OwnerFactionTag = "E"; target.HoldStrength = 0.5; target.Radius = 40;
            r = new FleetRoster { Id = "raid", Duty = RosterDuty.Raid, Squadrons = 1, HomeNodeId = "YARD" };
            r.Slots.Add(new FleetRosterSlot { PrefabId = "Gunship", Count = 2 });
            world.Tuning.PersonalityRosters = new Dictionary<string, List<FleetRoster>>
            {
                { "doctrine", new List<FleetRoster> { r } },
            };
            st = new FactionState { Tag = "F", PersonalityId = "doctrine", MilitaryPosture = 0.5 };
            HullRegistry.Refresh(st, world, world.Tuning, null);
            return world;
        }

        [Fact]
        public void AnNpcRosterTooWeakForTheTarget_IsToppedUpFromTheWholeStock()
        {
            SpatialNode yard, target; FactionState st; FleetRoster r;
            WorldModel world = RosterWorld(10, out yard, out target, out st, out r);
            Assert.Equal(10, ShipPool.Drawable(yard, "Gunship"));
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = "T", TargetFactionTag = "E" };

            PendingFleetAction fleet;
            Assert.True(OffensiveDispatch.Dispatch(st, intent, world, world.Tuning, false, world.PrefabCatalogue,
                null, null, null, null, null, out fleet, targetDps: 6000, roster: r));

            Assert.Equal(7, fleet.Squadron.Count);                 // 7 x 900 clears 6,000; the roster alone is 1,800
            Assert.Equal("raid", fleet.RosterId);                   // its two hulls flew with it
            Assert.Equal(5, yard.ShipStock["Gunship"]);
            HullRegistry.Refresh(st, world, world.Tuning, null);
            Assert.Equal(2, st.Hulls.Count(h => h.RosterId == "raid" && h.State == HullState.Away));
        }

        /// <summary>A mustered roster holds every hull the faction has, parked away from the node the raid
        /// forms at. The release comes before the stock origins are gathered, or there is nothing to gather
        /// and the raid is blocked (found in the FAC-686 sim: 240 FLEET_BLOCKED a day).</summary>
        [Fact]
        public void ARosterHoldingEveryHull_IsReleasedBeforeTheStockIsGathered()
        {
            SpatialNode yard, target; FactionState st; FleetRoster r;
            WorldModel world = RosterWorld(0, out yard, out target, out st, out r);
            r.Slots[0].Count = 12;
            yard.ShipStock["Gunship"] = 12;
            SpatialNode forward = world.Graph.Add(new Vec3(150, 0, 0), 1.0, "FWD");
            forward.OwnerFactionTag = "F"; forward.HoldStrength = 1.0; forward.Radius = 40;
            HullRegistry.Refresh(st, world, world.Tuning, null);
            Assert.Equal(0, ShipPool.Drawable(yard, "Gunship"));
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = "T", TargetFactionTag = "E" };

            PendingFleetAction fleet;
            Assert.True(OffensiveDispatch.Dispatch(st, intent, world, world.Tuning, false, world.PrefabCatalogue,
                null, null, null, null, null, out fleet, targetDps: 20000, roster: r));
            Assert.True(fleet.Squadron.Count >= 12);
        }

        [Fact]
        public void ARefusedToppedUpRaid_PutsEveryHullBack_AndTheRosterKeepsItsOwn()
        {
            SpatialNode yard, target; FactionState st; FleetRoster r;
            WorldModel world = RosterWorld(10, out yard, out target, out st, out r);
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = "T", TargetFactionTag = "E" };

            PendingFleetAction fleet;
            Assert.False(OffensiveDispatch.Dispatch(st, intent, world, world.Tuning, false, world.PrefabCatalogue,
                null, null, null, null, null, out fleet, targetDps: 6000, commit: f => false, roster: r));

            Assert.Equal(12, yard.ShipStock["Gunship"]);
            Assert.Equal(10, ShipPool.Drawable(yard, "Gunship"));
        }

        [Fact]
        public void ARosterIsPricedByTheHullsItHas_NotTheSlotsItNames()
        {
            SpatialNode yard, target; FactionState st; FleetRoster r;
            WorldModel world = RosterWorld(10, out yard, out target, out st, out r);
            ((ArmedCatalogue)world.PrefabCatalogue).Add("Warship", 25000, "Large");
            r.Slots.Add(new FleetRosterSlot { PrefabId = "Warship", Count = 1 });   // named, never built
            HullRegistry.Refresh(st, world, world.Tuning, null);
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = "T", TargetFactionTag = "E" };

            PendingFleetAction fleet;
            Assert.True(OffensiveDispatch.Dispatch(st, intent, world, world.Tuning, false, world.PrefabCatalogue,
                null, null, null, null, null, out fleet, targetDps: 6000, roster: r));

            Assert.Equal(7, fleet.Squadron.Count);
        }

        [Fact]
        public void AnNpcRosterStrongEnough_FliesAsComposed()
        {
            SpatialNode yard, target; FactionState st; FleetRoster r;
            WorldModel world = RosterWorld(10, out yard, out target, out st, out r);
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = "T", TargetFactionTag = "E" };

            PendingFleetAction fleet;
            Assert.True(OffensiveDispatch.Dispatch(st, intent, world, world.Tuning, false, world.PrefabCatalogue,
                null, null, null, null, null, out fleet, targetDps: 1500, roster: r));

            Assert.Equal(2, fleet.Squadron.Count);
            Assert.Equal("raid", fleet.RosterId);
            Assert.Equal(10, ShipPool.Drawable(yard, "Gunship"));
        }

        [Fact]
        public void TheNominationCeiling_CountsEveryArmedHull()
        {
            SpatialNode origin, target;
            WorldModel w = World(TestSupport.Tuning(), 200, 40000, out origin, out target);

            Assert.Equal(200 * 1000, RaidReach.CeilingDps(new[] { origin }, w.PrefabCatalogue, w.Tuning), 3);
        }
    }
}
