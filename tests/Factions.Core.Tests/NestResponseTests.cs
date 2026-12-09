using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Slice 3 of the fleet planner (docs/fleet-doctrine-plan.md): a planner-run NPC answers an
    /// attack with about 1.5 times the attacker, drawn from its Guard roster first, and escalates by 0.5
    /// for each earlier response at the node that no longer stands there.</summary>
    public class NestResponseTests
    {
        private const string Personality = "testnest";

        private sealed class Cat : IPrefabCatalogue
        {
            public readonly Dictionary<string, float> Dps = new Dictionary<string, float>();
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                float d;
                return Dps.TryGetValue(prefabId, out d)
                    ? new[] { new WeaponBand { Dps = d, RangeM = 800 } }
                    : new WeaponBand[0];
            }
            public string GridSize(string prefabId) { return prefabId == "Warship" ? "Large" : "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        private static FactionTuning Tuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.GuardCost = 1000;
            t.FleetSpeedKmPerMin = 1200.0;
            t.GuardMaxIncomeFractionPerWindow = 0; t.GuardBudgetFloor = 0;
            t.PatrolMaxIncomeFractionPerWindow = 0; t.PatrolBudgetFloor = 0;
            t.ReinforceMaxIncomeFractionPerWindow = 0; t.ReinforceBudgetFloor = 0;
            t.PersonalityRosters[Personality] = new List<FleetRoster>
            {
                new FleetRoster
                {
                    Id = "guard", Duty = RosterDuty.Guard, Squadrons = 1,
                    Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Drone", Count = 10 } },
                },
            };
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

        /// <summary>HOME holds <paramref name="drones"/> drones of 500 DPS; N002, 10 km away, is attacked
        /// by a player whose ships the defender senses at <paramref name="playerDps"/>.</summary>
        private static WorldModel World(FactionTuning t, int drones, double playerDps, out FactionState st,
                                        bool planned = true)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.SetTreasury("DEF", 5000000);
            SpatialNode home = AddNode(w, "HOME", new Vec3(0, 0, 0));
            SpatialNode target = AddNode(w, "N002", new Vec3(10, 0, 0));
            w.Graph.Connect("HOME", "N002");
            var cat = new Cat();
            cat.Dps["Drone"] = 500f;
            w.PrefabCatalogue = cat;
            home.ShipStock["Drone"] = drones;

            st = new FactionState { Tag = "DEF", RngSeed = 1, MilitaryPosture = 1.0,
                                    PersonalityId = planned ? Personality : null };
            FleetPlanner.Refresh(st, t, null);
            HullRegistry.Refresh(st, w, t, null);
            if (playerDps > 0)
                st.SensedPlayers.Add(new PlayerContact
                {
                    IdentityId = 7, GridEntityId = 70, PositionKm = new Vec3(10.5, 0, 0), Dps = playerDps,
                });
            target.SiegeStartedUtc = w.UtcNow;
            w.RegisterPlayerAggression(target.Id, t.PlayerAggressionMinDamage + 1);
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

        [Fact]
        public void APlannedFaction_AnswersAPlayer_WithOneAndAHalfTimesItsDps_AndKeepsTheRestHome()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            Assert.Equal(3, SentHulls(st));
            Assert.Equal(7, w.Graph.Nodes["HOME"].ShipStock["Drone"]);
            string line = Assert.Single(Dispatches(log));
            Assert.Contains("vs=player", line);
            Assert.Contains("response=1500/1500 ratio=1.5", line);
        }

        [Fact]
        public void ItsGuardRosterSendsTheShips_AndTheFleetCarriesTheRoster()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard" && h.State == HullState.Parked));
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            Assert.Contains(log, l => l == "DEF GUARD_ROSTER_DRAWN roster=guard hulls=3 -> N002");
            Assert.All(st.PendingFleets.Where(f => f.Kind == ActionKind.Guard), f => Assert.Equal("guard", f.RosterId));
            Assert.Equal(3, st.Hulls.Count(h => h.RosterId == "guard" && h.State == HullState.Away));
            Assert.Equal(7, w.Graph.Nodes["HOME"].RosterHeld["Drone"]);
        }

        [Fact]
        public void AnUnplannedFaction_SendsAWholeWave_NotAShare()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st, planned: false);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            Assert.True(SentHulls(st) > 3, "the destroy-the-raider rule sends past 1.5x: " + SentHulls(st));
            Assert.DoesNotContain(log, l => l.Contains("response="));
        }

        [Fact]
        public void AStandingResponse_IsNotToppedUpOrEscalated_OnTheNextPass()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            var mgr = new FleetManager();
            mgr.Tick(new[] { st }, w, t, new List<string>());
            w.UtcNow = w.UtcNow.AddSeconds(5);
            w.RegisterPlayerAggression("N002", t.PlayerAggressionMinDamage + 1);
            var log = new List<string>();

            mgr.Tick(new[] { st }, w, t, log);

            Assert.Empty(Dispatches(log));
            Assert.Equal(3, SentHulls(st));
            Assert.Equal(1.5, NestResponse.Ratio(st, "N002", t, w.UtcNow), 9);
        }

        /// <summary>A guard already standing at 1.3x, past the destroy-the-raider bar but under 1.5x, is
        /// topped up; the destroy rule would have left it alone. No drone fits the 200 DPS gap, so the
        /// weakest that closes it goes.</summary>
        [Fact]
        public void AStandingGuardUnderTheResponseSize_IsToppedUpToIt()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            st.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "DEF", FleetId = "STANDING", TargetNodeId = "N002",
                OriginNodeId = "HOME", ShipPrefabId = "Drone", ConvoySize = 2, DepartedUtc = w.UtcNow,
                EstimatedArrivalUtc = w.UtcNow, LastResolvedSegment = -1,
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 1300f, RangeM = float.MaxValue } },
            });
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            string line = Assert.Single(Dispatches(log));
            Assert.Contains("count=1", line);
            Assert.Contains("response=1800/1500", line);
        }

        [Fact]
        public void AResponseThatNoLongerStands_RaisesTheNextByHalf()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, 10, 1000, out st);
            var mgr = new FleetManager();
            mgr.Tick(new[] { st }, w, t, new List<string>());
            // The first response is shot down: its fleets are gone and its hulls with them.
            st.PendingFleets.RemoveAll(f => f.Kind == ActionKind.Guard);
            HullRegistry.Refresh(st, w, t, null);
            // The next response goes once the grace after a lost one has run (FleetManager.ResponseGrace).
            w.UtcNow = w.UtcNow.Add(FleetManager.ResponseGrace).AddSeconds(1);
            w.RegisterPlayerAggression("N002", t.PlayerAggressionMinDamage + 1);
            var log = new List<string>();

            mgr.Tick(new[] { st }, w, t, log);

            string line = Assert.Single(Dispatches(log));
            Assert.Contains("response=2000/2000 ratio=2.0", line);
            Assert.Equal(4, SentHulls(st));
        }

        [Fact]
        public void APlayerTheFactionCannotSense_IsAnsweredAsBefore_WithOneUnsizedWave()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, 10, 0, out st);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            string line = Assert.Single(Dispatches(log));
            Assert.DoesNotContain("response=", line);
            Assert.Empty(st.NestResponses);
        }

        // ---- the parts ------------------------------------------------------------------------------

        [Fact]
        public void Ratio_CountsOnlyResponsesInsideTheWindow_ThatNoLongerStand()
        {
            FactionTuning t = Tuning();
            var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            var st = new FactionState { Tag = "DEF" };
            st.PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Guard, FleetId = "STANDS", TargetNodeId = "N1" });
            NestResponse.Record(st, "N1", new[] { "GONE1" }, t, now.AddHours(-2));
            NestResponse.Record(st, "N1", new[] { "STANDS" }, t, now.AddHours(-1));
            NestResponse.Record(st, "N2", new[] { "GONE2" }, t, now.AddHours(-1));
            st.NestResponses.Insert(0, new NestResponseRecord { NodeId = "N1", Utc = now.AddHours(-25) });

            Assert.Equal(1, NestResponse.LostAt(st, "N1", t, now));
            Assert.Equal(2.0, NestResponse.Ratio(st, "N1", t, now), 9);
            Assert.Equal(2.0, NestResponse.Ratio(st, "N2", t, now), 9);
            Assert.Equal(1.5, NestResponse.Ratio(st, "N3", t, now), 9);
        }

        [Fact]
        public void Record_PrunesToTheWindowAndTheCap()
        {
            FactionTuning t = Tuning();
            t.NestResponseCap = 3;
            var now = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            var st = new FactionState { Tag = "DEF" };
            NestResponse.Record(st, "OLD", null, t, now.AddHours(-30));
            for (int i = 0; i < 5; i++) NestResponse.Record(st, "N" + i, null, t, now.AddMinutes(i));

            Assert.Equal(new[] { "N2", "N3", "N4" }, st.NestResponses.Select(r => r.NodeId).ToArray());
        }

        [Fact]
        public void PlayerAttackerBands_SumTheArmedMobileShipsInsideTheRadius()
        {
            FactionTuning t = Tuning();
            var node = new SpatialNode { Id = "N1", Position = new Vec3(0, 0, 0) };
            var st = new FactionState { Tag = "DEF" };
            st.SensedPlayers.Add(new PlayerContact { GridEntityId = 1, PositionKm = new Vec3(3, 0, 0), Dps = 400 });
            st.SensedPlayers.Add(new PlayerContact { GridEntityId = 2, PositionKm = new Vec3(0, 14, 0), Dps = 600 });
            st.SensedPlayers.Add(new PlayerContact { GridEntityId = 3, PositionKm = new Vec3(16, 0, 0), Dps = 900 });   // outside
            st.SensedPlayers.Add(new PlayerContact { GridEntityId = 4, PositionKm = new Vec3(1, 0, 0), Dps = 900, IsStatic = true });
            st.SensedPlayers.Add(new PlayerContact { GridEntityId = 5, PositionKm = new Vec3(1, 0, 0) });                // unarmed

            List<WeaponBand> bands = NestResponse.PlayerAttackerBands(st, node, t);

            Assert.Equal(1000, ShipPool.TotalDps(bands), 3);
            Assert.All(bands, b => Assert.Equal(float.MaxValue, b.RangeM));
        }

        [Theory]
        [InlineData(1500, new[] { "Drone", "Drone", "Drone" })]
        [InlineData(6000, new[] { "Warship", "Drone", "Drone" })]
        [InlineData(1200, new[] { "Drone", "Drone", "Drone" })]   // 1000 under the gap, then the weakest that closes it
        public void AssembleSized_FillsTowardTheTarget_WithoutLeadingWithTheLargestHull(double target, string[] expected)
        {
            var cat = new Cat();
            cat.Dps["Drone"] = 500f;
            cat.Dps["Warship"] = 5000f;
            var node = new SpatialNode { Id = "N1" };
            node.ShipStock["Drone"] = 10;
            node.ShipStock["Warship"] = 1;

            List<string> squadron = SquadronAssembler.AssembleSized(node, cat, id => true, null, 24, target);

            Assert.Equal(expected, squadron.ToArray());
        }

        [Fact]
        public void ReleaseAndSettle_TakeTheRostersHullsFirst_AndReholdTheRest()
        {
            WorldModel w = TestSupport.World();
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "HOME");
            home.OwnerFactionTag = "DEF";
            home.ShipStock["Drone"] = 6;
            var st = new FactionState { Tag = "DEF" };
            for (int i = 0; i < 4; i++)
                st.Hulls.Add(new Hull { Serial = i + 1, PrefabId = "Drone", Where = "HOME", State = HullState.Parked, RosterId = "guard" });
            home.RosterHeld["Drone"] = 4;
            var roster = new FleetRoster { Id = "guard", Duty = RosterDuty.Guard, Squadrons = 1 };

            var released = RosterDispatch.Release(st, w, roster);
            Assert.False(home.RosterHeld.ContainsKey("Drone"));
            Assert.Equal(6, ShipPool.Drawable(home, "Drone"));

            var drawn = new Dictionary<string, Dictionary<string, int>> { { "HOME", new Dictionary<string, int> { { "Drone", 3 } } } };
            Dictionary<string, int> sent = RosterDispatch.Settle(st, w, roster, released, drawn);

            Assert.Equal(3, sent["HOME"]);
            Assert.Equal(1, home.RosterHeld["Drone"]);
            Assert.Equal(3, st.Hulls.Count(h => h.State == HullState.Away));
        }

        [Fact]
        public void ARefusedMarshal_HandsEveryRosterHullBack()
        {
            WorldModel w = TestSupport.World();
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "HOME");
            home.OwnerFactionTag = "DEF";
            home.ShipStock["Drone"] = 4;
            var st = new FactionState { Tag = "DEF" };
            for (int i = 0; i < 4; i++)
                st.Hulls.Add(new Hull { Serial = i + 1, PrefabId = "Drone", Where = "HOME", State = HullState.Parked, RosterId = "guard" });
            home.RosterHeld["Drone"] = 4;
            var roster = new FleetRoster { Id = "guard", Duty = RosterDuty.Guard, Squadrons = 1 };

            var released = RosterDispatch.Release(st, w, roster);
            RosterDispatch.Settle(st, w, roster, released, new Dictionary<string, Dictionary<string, int>>());

            Assert.Equal(4, home.RosterHeld["Drone"]);
            Assert.All(st.Hulls, h => Assert.Equal(HullState.Parked, h.State));
        }

        [Fact]
        public void GuardIsADuty_ThatPlayersCanNameToo()
        {
            Assert.Equal(RosterDuty.Guard, RosterDuty.Parse("guard"));
            Assert.Contains(RosterDuty.Guard, RosterDuty.All);
        }

        [Fact]
        public void NestResponses_RoundTrip_AndAreOmittedWhenEmpty()
        {
            var st = new FactionState { Tag = "DEF" };
            var graph = new SpatialGraph();
            Assert.Null(FactionStore.ToBrainDoc(st, graph.OwnedBy(st.Tag), FactionStore.DefaultLogCap).NestResponses);

            var at = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            NestResponse.Record(st, "N1", new[] { "F1", "F2" }, TestSupport.Tuning(), at);
            BrainDoc doc = FactionStore.ToBrainDoc(st, graph.OwnedBy(st.Tag), FactionStore.DefaultLogCap);
            FactionState back = FactionStore.ApplyBrainDoc(doc, new SpatialGraph(), null, null);

            NestResponseRecord r = Assert.Single(back.NestResponses);
            Assert.Equal("N1", r.NodeId);
            Assert.Equal(at, r.Utc);
            Assert.Equal(new[] { "F1", "F2" }, r.FleetIds.ToArray());
        }

        /// <summary>TuneVersion 60: every live server persisted Factorum's raid-only rosters, so the Guard
        /// roster reaches it only through the migration.</summary>
        [Fact]
        public void FactorumsRaidOnlyRostersPersistedByAnOlderBuild_GainTheGuardRoster()
        {
            FactionTuning migrated = TestSupport.TuningWithOverride(
                "{ \"TuneVersion\": 59, \"PersonalityRosters\": { \"factorum\": [ { \"Id\": \"raid\", \"Duty\": \"Raid\", \"Squadrons\": 2, "
                + "\"Slots\": [ { \"PrefabId\": \"GE_FactorumWarshipD\", \"Count\": 1 } ] } ] } }");
            Assert.Equal(63, migrated.TuneVersion);
            Assert.Equal(new[] { "raid", "guard" }, migrated.PersonalityRosters["factorum"].Select(r => r.Id).ToArray());

            FactionTuning kept = TestSupport.TuningWithOverride(
                "{ \"TuneVersion\": 63, \"PersonalityRosters\": { \"factorum\": [ { \"Id\": \"raid\", \"Duty\": \"Raid\", \"Squadrons\": 2, "
                + "\"Slots\": [ { \"PrefabId\": \"GE_FactorumWarshipD\", \"Count\": 1 } ] } ] } }");
            Assert.Equal(new[] { "raid" }, kept.PersonalityRosters["factorum"].Select(r => r.Id).ToArray());
        }
    }
}
