using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-702. An NPC's Raid roster template is the shape of one squadron and the floor; the count
    /// is derived from the raids the faction wanted and could not field, sized to the least demanding of
    /// them, kept for DefenceMemoryWindow, with no maximum.</summary>
    [Collection(FeatureSwitchCollection.Name)]
    public class RaidRosterGrowthTests
    {
        private const string Personality = "testraid";
        private const string Tag = "FCTM";
        private static readonly DateTime T0 = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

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
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        /// <summary>Two raid squadrons of one 2,000-DPS gunship and ten 500-DPS drones: 7,000 DPS a squadron.</summary>
        private static FactionTuning Tuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.PersonalityRosters[Personality] = new List<FleetRoster>
            {
                new FleetRoster
                {
                    Id = "raid", Duty = RosterDuty.Raid, Squadrons = 2,
                    Slots = new List<FleetRosterSlot>
                    {
                        new FleetRosterSlot { PrefabId = "Gunship", Count = 1 },
                        new FleetRosterSlot { PrefabId = "Drone", Count = 10 },
                    },
                },
            };
            return t;
        }

        private static WorldModel World(FactionTuning t, out FactionState st)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.UtcNow = T0;
            var cat = new Cat();
            cat.Dps["Drone"] = 500f;
            cat.Dps["Gunship"] = 2000f;
            w.PrefabCatalogue = cat;
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "H01");
            home.OwnerFactionTag = Tag; home.HoldStrength = 0.9; home.Radius = 40;
            st = new FactionState { Tag = Tag, RngSeed = 1, PersonalityId = Personality };
            return w;
        }

        private static FleetRoster Raid(FactionState st, FactionTuning t)
        {
            return FleetPlanner.ActiveRosters(st, t).Single(r => r.Id == "raid");
        }

        private static void Refresh(FactionState st, WorldModel w, FactionTuning t, List<string> log = null)
        {
            HullRegistry.Refresh(st, w, t, null);
            FleetPlanner.Refresh(st, t, null);
            FleetPlanner.LogRaidRoster(st, log);
        }

        // ---- sizing --------------------------------------------------------------------------------

        [Fact]
        public void WithNoShortfall_TheRaidRosterKeepsItsTemplate()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            Refresh(st, w, t);
            Assert.Equal(2, Raid(st, t).Squadrons);
            Assert.Equal(20, st.PlannedDoctrine.Single(l => l.PrefabId == "Drone").TargetCount);
        }

        /// <summary>The least demanding of two refusals sets the size, at the template's proportions:
        /// ceil(23,000 / 7,000) = 4 squadrons, never the 900,000 one.</summary>
        [Fact]
        public void TheRosterGrowsToFieldTheLeastDemandingRefusal_AtTheTemplatesProportions()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            Assert.True(RaidShortfall.Record(st, "node:N2", "IGSL", 900000, 14000, T0, t));
            Assert.True(RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 14000, T0, t));

            Refresh(st, w, t);

            FleetRoster raid = Raid(st, t);
            Assert.Equal(4, raid.Squadrons);
            Assert.Equal(new[] { 1, 10 }, raid.Slots.Select(s => s.Count).ToArray());
            Assert.Equal(2, t.PersonalityRosters[Personality][0].Squadrons);   // the template is not touched
            Assert.Equal(40, st.PlannedDoctrine.Single(l => l.PrefabId == "Drone").TargetCount);
            Assert.Equal(4, st.PlannedDoctrine.Single(l => l.PrefabId == "Gunship").TargetCount);
            Assert.Equal("node:N1", st.RaidSizing.Least.Target);
        }

        [Fact]
        public void ARefusalTheTemplateCouldField_LeavesTheFloor()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            RaidShortfall.Record(st, "node:N1", "SPRT", 13000, 6000, T0, t);
            Refresh(st, w, t);
            Assert.Equal(2, Raid(st, t).Squadrons);
        }

        [Fact]
        public void TheRosterHasNoMaximum()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            RaidShortfall.Record(st, "node:N1", "SPRT", 7e9, 14000, T0, t);
            Refresh(st, w, t);
            Assert.Equal(1000000, Raid(st, t).Squadrons);
        }

        [Fact]
        public void WhenTheLeastDemandingFlies_TheNextSetsTheSize()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 14000, T0, t);
            RaidShortfall.Record(st, "node:N2", "IGSL", 70000, 14000, T0, t);
            Refresh(st, w, t);
            Assert.Equal(4, Raid(st, t).Squadrons);

            Assert.True(RaidShortfall.Clear(st, "node:N1"));
            w.UtcNow = T0.AddMinutes(1);
            Refresh(st, w, t);
            Assert.Equal(10, Raid(st, t).Squadrons);
        }

        /// <summary>A grown roster takes free hulls; once the refusal is older than DefenceMemoryWindow the
        /// roster is back at its template, the hulls past it are free again, and none is removed.</summary>
        [Fact]
        public void ARefusalAgesOut_AndTheRosterReturnsToItsTemplate_WithNoHullRemoved()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            SpatialNode home = w.Graph.Nodes["H01"];
            home.ShipStock["Drone"] = 50;
            home.ShipStock["Gunship"] = 5;
            RaidShortfall.Record(st, "node:N1", "SPRT", 33000, 14000, T0, t);
            Refresh(st, w, t);
            Assert.Equal(5, Raid(st, t).Squadrons);
            Assert.Equal(55, st.Hulls.Count(h => h.RosterId == "raid"));

            w.UtcNow = T0 + t.DefenceMemoryWindow - TimeSpan.FromMinutes(1);
            Refresh(st, w, t);
            Assert.Equal(5, Raid(st, t).Squadrons);

            w.UtcNow = T0 + t.DefenceMemoryWindow;
            Refresh(st, w, t);
            Assert.Equal(2, Raid(st, t).Squadrons);
            Assert.Equal(22, st.Hulls.Count(h => h.RosterId == "raid"));
            Assert.Equal(33, st.Hulls.Count(h => h.RosterId == null));
            Assert.Equal(50, home.ShipStock["Drone"]);
            Assert.Empty(st.RaidShortfalls);
            Assert.Equal(20, st.PlannedDoctrine.Single(l => l.PrefabId == "Drone").TargetCount);
        }

        [Fact]
        public void APlayerFaction_OrOneWithNoRaidTemplate_KeepsNoShortfall()
        {
            FactionTuning t = Tuning();
            var player = new FactionState { Tag = "PLYR", IsPlayerFaction = true, PersonalityId = Personality };
            var plain = new FactionState { Tag = "NONE", PersonalityId = "default" };
            Assert.False(RaidShortfall.Record(player, "node:N1", null, 50000, 1000, T0, t));
            Assert.False(RaidShortfall.Record(plain, "node:N1", null, 50000, 1000, T0, t));
            Assert.Empty(player.RaidShortfalls);
            Assert.Empty(plain.RaidShortfalls);
        }

        [Fact]
        public void ANeedNoSizeReaches_OrOneAlreadyMet_IsNoShortfall()
        {
            FactionTuning t = Tuning();
            FactionState st;
            World(t, out st);
            Assert.False(RaidShortfall.Record(st, "node:N1", null, double.PositiveInfinity, 1000, T0, t));
            Assert.False(RaidShortfall.Record(st, "node:N1", null, 1000, 1000, T0, t));
            Assert.Empty(st.RaidShortfalls);
        }

        [Fact]
        public void OneRecordPerTarget_TheLatestWins_AndPastTheFightCapTheMostDemandingGoes()
        {
            FactionTuning t = Tuning();
            t.FightHistoryCap = 3;
            FactionState st;
            World(t, out st);
            RaidShortfall.Record(st, "node:N1", null, 50000, 1000, T0, t);
            RaidShortfall.Record(st, "node:N1", null, 40000, 1000, T0.AddMinutes(1), t);
            Assert.Single(st.RaidShortfalls);
            Assert.Equal(40000, st.RaidShortfalls[0].NeedDps);

            RaidShortfall.Record(st, "node:N2", null, 90000, 1000, T0, t);
            RaidShortfall.Record(st, "node:N3", null, 30000, 1000, T0, t);
            RaidShortfall.Record(st, "node:N4", null, 60000, 1000, T0, t);
            Assert.Equal(new[] { "node:N1", "node:N3", "node:N4" }, st.RaidShortfalls.Select(r => r.Target).OrderBy(x => x).ToArray());
        }

        // ---- persistence ---------------------------------------------------------------------------

        [Fact]
        public void Shortfalls_SurviveASaveAndLoad_AndAreOmittedWhenEmpty()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            string empty = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, w.Graph.OwnedBy(Tag), FactionStore.DefaultLogCap));
            Assert.DoesNotContain("RaidShortfalls", empty);

            RaidShortfall.Record(st, "node:N1", "SPRT", 23000.4, 14000, T0, t);
            BrainDoc doc = JsonConvert.DeserializeObject<BrainDoc>(JsonConvert.SerializeObject(
                FactionStore.ToBrainDoc(st, w.Graph.OwnedBy(Tag), FactionStore.DefaultLogCap)));
            FactionState back = FactionStore.ApplyBrainDoc(doc, new SpatialGraph(), null, null);

            RaidShortfallRecord r = Assert.Single(back.RaidShortfalls);
            Assert.Equal("node:N1", r.Target);
            Assert.Equal("SPRT", r.TargetTag);
            Assert.Equal(23000, r.NeedDps);
            Assert.Equal(14000, r.HaveDps);
            Assert.Equal(T0, r.Utc);
            Assert.Equal(DateTimeKind.Utc, r.Utc.Kind);
        }

        // ---- telemetry -----------------------------------------------------------------------------

        [Fact]
        public void ASizeChange_WritesOneLine_NamingTheRefusalThatSetIt_AndTheReturnToTheFloorWritesAnother()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            var log = new List<string>();
            Refresh(st, w, t, log);
            Assert.Empty(log);

            RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 14000, T0, t);
            w.UtcNow = T0.AddMinutes(1);
            Refresh(st, w, t, log);
            w.UtcNow = T0.AddMinutes(2);
            Refresh(st, w, t, log);
            Assert.Equal(new[]
            {
                Tag + " RAID_ROSTER_RESIZED squadrons=4 was=2 floor=2 squadron_dps=7000 target=node:N1 target_tag=SPRT need_dps=23000 shortfalls=1",
            }, log);

            log.Clear();
            w.UtcNow = T0 + t.DefenceMemoryWindow;
            Refresh(st, w, t, log);
            Assert.Equal(new[]
            {
                Tag + " RAID_ROSTER_RESIZED squadrons=2 was=4 floor=2 squadron_dps=7000 target=none target_tag=none need_dps=0 shortfalls=0",
            }, log);
        }

        [Fact]
        public void RosterSplit_NamesTheRaidRosterWantedAgainstFilled_AndTheRefusalsByCause()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            w.Graph.Nodes["H01"].ShipStock["Drone"] = 30;
            RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 14000, T0, t);
            RaidShortfall.Tokens(st, 23000, 14000);
            Refresh(st, w, t);
            var log = new List<string>();
            FleetPlanner.LogRosterSplit(st, w.PrefabCatalogue, w.UtcNow, log);

            string line = Assert.Single(log);
            Assert.Contains(" raid_wanted=4 raid_floor=2 raid_sq_dps=7000 raid_hulls=30/44 raid_need_dps=23000 refused_weak=1 refused_busy=0 ", line);
            Assert.Equal(0, st.RaidRefusedWeak);
        }

        /// <summary>Short of the need only by what is out on other raids reads <c>busy</c>; short of it with
        /// everything home reads <c>weak</c>.</summary>
        [Fact]
        public void ARefusal_ReadsBusy_WhenWhatIsOutWouldHaveMadeUpTheNeed()
        {
            FactionTuning t = Tuning();
            FactionState st;
            World(t, out st);
            Assert.Contains(" needDps=23000 awayDps=0 short=weak", RaidShortfall.Tokens(st, 23000, 14000));
            st.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, FleetId = "F1",
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 10000, RangeM = 800 } },
            });
            Assert.Contains(" needDps=23000 awayDps=10000 short=busy", RaidShortfall.Tokens(st, 23000, 14000));
            Assert.Contains(" needDps=inf awayDps=10000 short=beyond", RaidShortfall.Tokens(st, double.PositiveInfinity, 14000));
            Assert.Equal(1, st.RaidRefusedWeak);
            Assert.Equal(1, st.RaidRefusedBusy);
        }

        // ---- the refusals that are shortfalls -----------------------------------------------------

        [Fact]
        public void HuntCommitDps_IsTheLeastHunterThePolicyCommitsWith()
        {
            FactionTuning t = Tuning();
            double alone = HuntPolicy.CommitDps(10000, false, t);
            double parity = HuntPolicy.CommitDps(10000, true, t);
            Assert.True(HuntPolicy.Commits(PendingFleetResolver.ClassifyConvoy(10000, alone, t), false));
            Assert.False(HuntPolicy.Commits(PendingFleetResolver.ClassifyConvoy(10000, alone * 0.999, t), false));
            Assert.True(HuntPolicy.Commits(PendingFleetResolver.ClassifyConvoy(10000, parity, t), true));
            Assert.False(HuntPolicy.Commits(PendingFleetResolver.ClassifyConvoy(10000, parity * 0.999, t), true));
            Assert.True(parity < alone);
        }
    }
}
