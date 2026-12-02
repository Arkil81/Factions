using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Slice 3 of docs/player-base-raids.md: a faction remembers the armed player ships it senses, per
    /// owner, and builds against the strongest armed player grid it remembers, ship or base, with the
    /// same power floor its terror and defence budgets post. The yard term is switched.
    /// </summary>
    [Collection(FeatureSwitchCollection.Name)]
    public sealed class PlayerThreatTests
    {
        private static readonly DateTime T0 = YardT0;
        private const long AliceFaction = 144115188075855900;

        private static PlayerContact Ship(long eid, double dps, long faction = AliceFaction, long identity = 77, bool isStatic = false)
        {
            return new PlayerContact { IdentityId = identity, GridEntityId = eid, Dps = dps, IsStatic = isStatic, OwnerFactionId = faction };
        }

        private static void Observe(FactionState st, FactionTuning t, DateTime at, params PlayerContact[] sensed)
        {
            PlayerForceBook.Observe(st.PlayerForces, sensed, t, at);
        }

        // ---- the force record --------------------------------------------------------------------

        [Fact]
        public void ArmedShips_AreKeptPerOwner_AndAShipSensedTwiceCountsOnce()
        {
            FactionTuning t = TestSupport.Tuning();
            var st = new FactionState { Tag = "ISBT" };
            Observe(st, t, T0, Ship(1, 3000), Ship(2, 1500));
            Observe(st, t, T0.AddMinutes(5), Ship(1, 3000));

            PlayerForce f = Assert.Single(st.PlayerForces);
            Assert.Equal("f" + AliceFaction, f.OwnerKey);
            Assert.Equal(2, f.Grids.Count);
            Assert.Equal(4500, f.Dps);
            Assert.Equal(T0, f.FirstSensedUtc);
            Assert.Equal(T0.AddMinutes(5), f.LastSensedUtc);
        }

        [Fact]
        public void StaticAndUnarmedGrids_AreNotForce_AndAShipThatLosesItsGunsLeaves()
        {
            FactionTuning t = TestSupport.Tuning();
            var st = new FactionState { Tag = "ISBT" };
            Observe(st, t, T0, Ship(1, 0), Ship(2, 9000, isStatic: true), Ship(3, 0, faction: 0, identity: 0));
            Assert.Empty(st.PlayerForces);

            Observe(st, t, T0, Ship(4, 2000));
            Observe(st, t, T0.AddMinutes(1), Ship(4, 0));
            Assert.Empty(st.PlayerForces);
        }

        [Fact]
        public void AShipThatChangesOwner_MovesToTheNewOwnersForce()
        {
            FactionTuning t = TestSupport.Tuning();
            var st = new FactionState { Tag = "ISBT" };
            Observe(st, t, T0, Ship(1, 3000), Ship(2, 1000));
            Observe(st, t, T0.AddMinutes(1), Ship(1, 3000, faction: 0, identity: 900));

            Assert.Equal(2, st.PlayerForces.Count);
            Assert.Equal(1000, st.PlayerForces.Find(f => f.OwnerKey == "f" + AliceFaction).Dps);
            Assert.Equal(3000, st.PlayerForces.Find(f => f.OwnerKey == "i900").Dps);
        }

        [Fact]
        public void AShipNotSensedInsideTheWindow_StopsCounting()
        {
            FactionTuning t = TestSupport.Tuning();
            Assert.Equal(24.0, t.PlayerForceWindowHours);
            var st = new FactionState { Tag = "ISBT" };
            Observe(st, t, T0, Ship(1, 3000));
            Observe(st, t, T0.AddHours(20), Ship(2, 1000));
            Observe(st, t, T0.AddHours(25));

            PlayerForce f = Assert.Single(st.PlayerForces);
            Assert.Equal(1000, f.Dps);
            Observe(st, t, T0.AddHours(45));
            Assert.Empty(st.PlayerForces);
        }

        [Fact]
        public void PastTheCaps_TheStaleOwnerAndTheWeakestShipGo()
        {
            FactionTuning t = TestSupport.Tuning();
            t.PlayerForceCap = 2;
            t.PlayerForceGridCap = 2;
            var st = new FactionState { Tag = "ISBT" };
            Observe(st, t, T0, Ship(1, 100, faction: 11));
            Observe(st, t, T0.AddMinutes(1), Ship(2, 100, faction: 22));
            Observe(st, t, T0.AddMinutes(2), Ship(3, 100, faction: 33), Ship(4, 500, faction: 33), Ship(5, 900, faction: 33));

            Assert.Equal(2, st.PlayerForces.Count);
            Assert.Null(st.PlayerForces.Find(f => f.OwnerKey == "f11"));
            Assert.Equal(1400, st.PlayerForces.Find(f => f.OwnerKey == "f33").Dps);
        }

        // ---- the threat ---------------------------------------------------------------------------

        [Fact]
        public void TheThreat_IsTheStrongestSiteOrForce_NotTheSum_TimesTheMargin()
        {
            FactionTuning t = TestSupport.Tuning();
            Assert.Equal(1.25, t.RaidOverwhelmMargin);
            var st = new FactionState { Tag = "ISBT" };
            string source;
            Assert.Equal(0, PlayerForceBook.WantedDps(st, t, out source));
            Assert.Null(source);

            var site = new PlayerSite { SiteId = "f1:500", OwnerKey = "f1" };
            site.Grids.Add(new SiteGrid { GridEntityId = 500, Dps = 6000 });
            st.PlayerSites.Add(site);
            Observe(st, t, T0, Ship(1, 3000), Ship(2, 2000), Ship(3, 4000, faction: 22));

            Assert.Equal(7500, PlayerForceBook.WantedDps(st, t, out source));   // the site, 6000 x 1.25
            Assert.Equal("site:f1:500", source);

            Observe(st, t, T0, Ship(6, 2000));
            Assert.Equal(8750, PlayerForceBook.WantedDps(st, t, out source));   // f<Alice> now 7000
            Assert.Equal("force:f" + AliceFaction, source);
        }

        [Fact]
        public void ForcesSurviveTheBrainFile_AndAnEmptyRecordWritesNothing()
        {
            FactionTuning t = TestSupport.Tuning();
            var st = new FactionState { Tag = "ISBT" };
            Assert.Null(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10).PlayerForces);
            Assert.DoesNotContain("PlayerForces", JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10)));

            Observe(st, t, T0, Ship(1, 3000), Ship(2, 1250.04));
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());

            PlayerForce f = Assert.Single(back.PlayerForces);
            Assert.Equal("f" + AliceFaction, f.OwnerKey);
            Assert.Equal(2, f.Grids.Count);
            Assert.Equal(4250, f.Dps, 1);
            Assert.Equal(T0, f.FirstSensedUtc);
            Assert.Equal(T0, f.Grids[0].LastSensedUtc);
        }

        [Fact]
        public void Describe_NamesTheSwitchTheThreatAndItsSource()
        {
            FactionTuning t = TestSupport.Tuning();
            var st = new FactionState { Tag = "ISBT" };
            Observe(st, t, T0, Ship(1, 4000));
            var states = new List<FactionState> { st, new FactionState { Tag = "UNGD" } };

            string all = PlayerForceBook.Describe(states, null, t, false, T0.AddMinutes(30));
            Assert.StartsWith("threat: switch=off factions=1 forces=1 windowH=24", all);
            Assert.Contains("ISBT wantedDps=5000 source=force:f" + AliceFaction + " sites=0 forces=1", all);
            Assert.Contains("force owner=f" + AliceFaction + " grids=1 dps=4000 seenAgoMin=30", all);
            Assert.StartsWith("threat: switch=on factions=0 forces=0 windowH=24 tag=UNGD (no faction",
                              PlayerForceBook.Describe(states, "UNGD", t, true, T0));
        }

        // ---- the yard -----------------------------------------------------------------------------

        private static ShipyardManager Manager()
        {
            return new ShipyardManager
            {
                PrefabListPicker = (role, tag) => role == "Raid"
                    ? new[] { "Drone", "Interceptor", "Cruiser" }
                    : new[] { "Hauler" }
            };
        }

        private static ArmedCatalogue Catalogue()
        {
            return new ArmedCatalogue().Add("Drone", 500, "Small").Add("Interceptor", 1000, "Small")
                .Add("Cruiser", 6000, "Large").Add("Hauler", 0, "Large", 5000);
        }

        private static CostRecipes Recipes()
        {
            var r = new CostRecipes();
            r.CostByPrefab["Drone"] = 10; r.CostByPrefab["Interceptor"] = 30; r.CostByPrefab["Cruiser"] = 500;
            return r;
        }

        private static List<string> TickYard(FactionState state, bool switchOn, out WorldModel world)
        {
            SpatialNode yard;
            world = Yard(Catalogue(), Recipes(), out yard);
            yard.ShipStock["Drone"] = 1;
            var log = new List<string>();
            FeatureSwitch.Set(FeatureSwitch.PlayerThreat, switchOn);
            try { Manager().Tick(new List<FactionState> { state }, world, world.Tuning, log); }
            finally { FeatureSwitch.Set(FeatureSwitch.PlayerThreat, true); }
            return log;
        }

        [Fact]
        public void AnArmedPlayerShip_SetsTheFloor_AndTheLineNamesIt_OnlyWithTheSwitchOn()
        {
            // An 8000-DPS ship, so a 10,000 threat; one 500-DPS drone held, four slots open:
            // (10000 - 500) / 4.
            var state = new FactionState { Tag = "F" };
            Observe(state, TestSupport.Tuning(), T0, Ship(1, 8000));

            WorldModel world;
            List<string> off = TickYard(state, false, out world);
            Assert.DoesNotContain(off, l => l.Contains("minDps="));
            Assert.DoesNotContain(world.Demand.SnapshotShipDemands("F"), d => d.MinDps > 0);

            List<string> on = TickYard(state, true, out world);
            Assert.Contains(on, l => l.Contains("SHIP_DEMAND_PROACTIVE role=Raid")
                                     && l.Contains("minDps=2375") && l.Contains("budget=player"));
        }

        [Fact]
        public void TheLargerBudgetWins_ADefenceAboveTheThreatKeepsItsName()
        {
            var state = new FactionState { Tag = "F" };
            Observe(state, TestSupport.Tuning(), T0, Ship(1, 2000));                 // threat 2500
            FightLedger.Append(state, new FightRecord
            {
                Utc = T0.AddHours(-1), Kind = ActionKind.Raid, Attacking = false, OpponentTag = "SPRT", NodeId = "YARD",
                AttackerDps = 8000, DefenderDps = 9000, AttackerHullsLost = 3,
            }, TestSupport.Tuning().FightHistoryCap);

            WorldModel world;
            List<string> on = TickYard(state, true, out world);
            Assert.Contains(on, l => l.Contains("SHIP_DEMAND_PROACTIVE role=Raid")
                                     && l.Contains("minDps=1875") && l.Contains("budget=defence"));
        }

        [Fact]
        public void APlayerFaction_BuildsNothingAgainstPlayers()
        {
            var state = new FactionState { Tag = "F", IsPlayerFaction = true };
            Observe(state, TestSupport.Tuning(), T0, Ship(1, 8000));
            FeatureSwitch.Set(FeatureSwitch.PlayerThreat, true);
            try { Assert.Equal(0, ShipyardManager.PlayerThreatDps(state, TestSupport.Tuning())); }
            finally { FeatureSwitch.Set(FeatureSwitch.PlayerThreat, true); }
        }
    }
}
