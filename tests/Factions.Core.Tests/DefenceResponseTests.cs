using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>An intruder is answered at the size of the ship sensed; the answer repeats after a
    /// short grace while the threat stands; and a planner-run faction draws its Raid rosters once its
    /// Guard roster and free pool are spent (FAC-628 slice 4).</summary>
    public class DefenceResponseTests
    {
        private const string Personality = "testdefence";

        private sealed class Cat : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                return prefabId == "Drone" ? new[] { new WeaponBand { Dps = 500f, RangeM = 800 } } : new WeaponBand[0];
            }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        private static FactionTuning Tuning(int guardDrones, int raidDrones)
        {
            FactionTuning t = TestSupport.Tuning();
            t.GuardCost = 1000;
            t.FleetSpeedKmPerMin = 1200.0;
            t.GuardMaxIncomeFractionPerWindow = 0; t.GuardBudgetFloor = 0;
            t.PatrolMaxIncomeFractionPerWindow = 0; t.PatrolBudgetFloor = 0;
            t.ReinforceMaxIncomeFractionPerWindow = 0; t.ReinforceBudgetFloor = 0;
            var rosters = new List<FleetRoster>
            {
                new FleetRoster
                {
                    Id = "guard", Duty = RosterDuty.Guard, Squadrons = 1, Priority = 2,
                    Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Drone", Count = guardDrones } },
                },
            };
            if (raidDrones > 0)
                rosters.Add(new FleetRoster
                {
                    Id = "raid", Duty = RosterDuty.Raid, Squadrons = 1, Priority = 1,
                    Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Drone", Count = raidDrones } },
                });
            t.PersonalityRosters[Personality] = rosters;
            return t;
        }

        private static SpatialNode AddNode(WorldModel w, string id, Vec3 pos)
        {
            SpatialNode n = w.Graph.Add(pos, 0.6, id);
            n.OwnerFactionTag = "DEF";
            n.HoldStrength = 0.9;
            n.Radius = 40;
            return n;
        }

        /// <summary>HOME holds <paramref name="drones"/> drones of 500 DPS; an enemy ship (grid 70) is
        /// marked at N002, 10 km away, and sensed at <paramref name="intruderDps"/> (0: not sensed).</summary>
        private static WorldModel World(FactionTuning t, int drones, double intruderDps, out FactionState st)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.SetTreasury("DEF", 5000000);
            SpatialNode home = AddNode(w, "HOME", new Vec3(0, 0, 0));
            AddNode(w, "N002", new Vec3(10, 0, 0));
            w.Graph.Connect("HOME", "N002");
            w.PrefabCatalogue = new Cat();
            home.ShipStock["Drone"] = drones;

            st = new FactionState { Tag = "DEF", RngSeed = 1, MilitaryPosture = 1.0, PersonalityId = Personality };
            FleetPlanner.Refresh(st, t, null);
            HullRegistry.Refresh(st, w, t, null);
            if (intruderDps > 0)
                st.SensedPlayers.Add(new PlayerContact
                {
                    IdentityId = 7, GridEntityId = 70, PositionKm = new Vec3(60, 0, 0), Dps = intruderDps,
                });
            Assert.True(w.MarkIntruder("N002", TrespassRung.Intercept, 70));
            return w;
        }

        private static List<string> Dispatches(List<string> log)
        {
            return log.Where(l => l.Contains("GUARD_DISPATCH")).ToList();
        }

        private static int SentHulls(FactionState st)
        {
            return st.PendingFleets.Where(f => f.Kind == ActionKind.Guard).Sum(f => Math.Max(1, f.ConvoySize));
        }

        // ---- sized to the sensed ship ---------------------------------------------------------

        /// <summary>The intruder's own grid is read even outside the attack-sense radius (50 km off):
        /// 1000 DPS sensed, 1.5x answered.</summary>
        [Fact]
        public void AnIntruderIsAnsweredAtOneAndAHalfTimesTheShipSensed()
        {
            FactionTuning t = Tuning(10, 0);
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            Assert.Equal(3, SentHulls(st));
            string line = Assert.Single(Dispatches(log));
            Assert.Contains("vs=intruder", line);
            Assert.Contains("response=1500/1500 ratio=1.5", line);
        }

        [Fact]
        public void AnIntruderNotSensed_IsStillAnsweredOnce_Unsized()
        {
            FactionTuning t = Tuning(10, 0);
            FactionState st;
            WorldModel w = World(t, 10, 0, out st);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            string line = Assert.Single(Dispatches(log));
            Assert.Contains("vs=intruder", line);
            Assert.DoesNotContain("response=", line);
        }

        // ---- repeated after a grace -----------------------------------------------------------

        /// <summary>The response is lost; the threat stands. Nothing goes for 120 s, then the next
        /// response goes, escalated by the loss.</summary>
        [Fact]
        public void ALostResponseIsFollowedByTheNextAfterTheGrace_Escalated()
        {
            FactionTuning t = Tuning(10, 0);
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            var fm = new FleetManager();
            var log = new List<string>();
            fm.Tick(new[] { st }, w, t, log);
            Assert.Single(Dispatches(log));

            st.PendingFleets.RemoveAll(f => f.Kind == ActionKind.Guard);   // lost
            DateTime lostAt = w.UtcNow;

            w.UtcNow = lostAt.AddSeconds(60);
            w.MarkIntruder("N002", TrespassRung.Intercept, 70);
            log.Clear();
            fm.Tick(new[] { st }, w, t, log);
            Assert.Empty(Dispatches(log));

            w.UtcNow = lostAt.AddSeconds(121);
            w.MarkIntruder("N002", TrespassRung.Intercept, 70);
            log.Clear();
            fm.Tick(new[] { st }, w, t, log);
            string line = Assert.Single(Dispatches(log));
            Assert.Contains("ratio=2.0", line);
        }

        /// <summary>The grace is about a response that ended, not a first one.</summary>
        [Fact]
        public void TheFirstResponseIsNotDelayed()
        {
            FactionTuning t = Tuning(10, 0);
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            var log = new List<string>();
            new FleetManager().Tick(new[] { st }, w, t, log);
            Assert.Single(Dispatches(log));
        }

        // ---- defence before offence: the Raid roster ------------------------------------------

        /// <summary>Two Guard-roster drones (1000 DPS) fall short of a 1500 DPS response; the Raid roster
        /// supplies the third, and the marshal is still one response.</summary>
        [Fact]
        public void APlannerRunFaction_DrawsItsRaidRoster_OnceTheGuardRosterIsSpent()
        {
            FactionTuning t = Tuning(2, 8);
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            Assert.Equal(3, SentHulls(st));
            Assert.Contains(log, l => l == "DEF GUARD_ROSTER_DRAWN roster=guard hulls=2 -> N002");
            Assert.Contains(log, l => l == "DEF GUARD_ROSTER_DRAWN roster=raid hulls=1 -> N002");
            Assert.Equal(7, st.Hulls.Count(h => h.RosterId == "raid" && h.State == HullState.Parked));
            Assert.Equal(7, w.Graph.Nodes["HOME"].RosterHeld["Drone"]);
            Assert.Single(st.NestResponses);
        }

        [Fact]
        public void TheRaidRosterIsLeftAlone_WhenTheGuardRosterIsEnough()
        {
            FactionTuning t = Tuning(4, 6);
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            Assert.Equal(3, SentHulls(st));
            Assert.DoesNotContain(log, l => l.Contains("roster=raid"));
            Assert.Equal(6, st.Hulls.Count(h => h.RosterId == "raid" && h.State == HullState.Parked));
        }
    }
}
