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
            t.NpcAttackStrengthShare = 0;   // the attack reserve's bound is ReserveBound_* below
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

        /// <summary>A refusal the raid roster's own hulls already cover, wherever they are, is about where they are,
        /// not how many: growing the roster cannot fix it, so it is not remembered and reads <c>short=placement</c>.
        /// Production 2026-12-19: a 26k Trade hunt with 3k in reach held a 228k roster at its floor (FAC-702).</summary>
        [Fact]
        public void ARefusalTheRosterAlreadyHolds_IsPlacement_AndSizesNothing()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            w.Graph.Nodes["H01"].ShipStock["Drone"] = 20;
            w.Graph.Nodes["H01"].ShipStock["Gunship"] = 2;
            Refresh(st, w, t);
            Assert.Equal(14000, st.RaidSizing.HeldDps, 0);

            // A refusal at or under what the roster holds.
            Assert.Contains(" short=placement", RaidShortfall.Tokens(st, 13000, 3000));
            Assert.Equal(1, st.RaidRefusedPlacement);
            Assert.False(RaidShortfall.Record(st, "node:N1", "MEMN", 13000, 3000, T0, t));
            // A raid flown past its bar but short of a least-loss size the roster holds.
            Assert.False(RaidShortfall.Record(st, "node:N2", "MEMN", 5000, 12000, 6000, T0, t));
            Assert.Empty(st.RaidShortfalls);
            w.UtcNow = T0.AddMinutes(1);
            Refresh(st, w, t);
            Assert.Equal(2, Raid(st, t).Squadrons);

            // Past what it holds, growing it is the fix.
            Assert.Contains(" short=weak", RaidShortfall.Tokens(st, 23000, 3000));
            Assert.True(RaidShortfall.Record(st, "node:N3", "IGSL", 23000, 3000, T0, t));
            Assert.True(RaidShortfall.Record(st, "node:N4", "IGSL", 5000, 20000, 6000, T0, t));
            w.UtcNow = T0.AddMinutes(2);
            Refresh(st, w, t);
            Assert.Equal(3, Raid(st, t).Squadrons);   // ceil(20,000 / 7,000), the least demanding
        }

        /// <summary>A roster grown on paper whose hulls are not built yet holds less than its paper size, so the
        /// refusal that grew it is still a size shortfall and keeps it grown until the hulls exist.</summary>
        [Fact]
        public void ARosterNotYetBuilt_StillRecordsTheRefusalThatGrewIt()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            Assert.True(RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 3000, T0, t));
            Refresh(st, w, t);
            Assert.Equal(4, Raid(st, t).Squadrons);
            Assert.Equal(0, st.RaidSizing.HeldDps, 0);
            // Half of it built: 14,000 held of 28,000 on paper.
            w.Graph.Nodes["H01"].ShipStock["Drone"] = 20;
            w.Graph.Nodes["H01"].ShipStock["Gunship"] = 2;
            w.UtcNow = T0.AddMinutes(1);
            Refresh(st, w, t);
            Assert.Equal(14000, st.RaidSizing.HeldDps, 0);
            Assert.Contains(" short=weak", RaidShortfall.Tokens(st, 23000, 3000));
            Assert.True(RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 3000, T0.AddMinutes(1), t));
            Assert.Equal(0, st.RaidRefusedPlacement);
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

            // N1 flew. N2 is older than the size, so it does not raise it; refused again, it does.
            Assert.True(RaidShortfall.Clear(st, "node:N1"));
            w.UtcNow = T0.AddMinutes(1);
            Refresh(st, w, t);
            Assert.Equal(4, Raid(st, t).Squadrons);
            Assert.True(st.RaidSizing.Held);
            RaidShortfall.Record(st, "node:N2", "IGSL", 70000, 14000, w.UtcNow, t);
            w.UtcNow = T0.AddMinutes(2);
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

        /// <summary>The least-loss strength and the size the roster last took in survive a save and load; neither is
        /// written for a record whose least-loss strength is its bar, nor before the roster was first sized.</summary>
        [Fact]
        public void TheLeastLossStrength_AndTheHeldSize_SurviveASaveAndLoad()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 14000, T0, t);
            string plain = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, w.Graph.OwnedBy(Tag), FactionStore.DefaultLogCap));
            Assert.DoesNotContain("LeastLoss", plain);
            Assert.DoesNotContain("RaidSized", plain);

            RaidShortfall.Record(st, "node:N2", "IGSL", 30000, 61000, 14000, T0, t);
            RaidShortfall.Record(st, "node:N3", "ISBT", 40000, double.PositiveInfinity, 14000, T0, t);
            Refresh(st, w, t);
            BrainDoc doc = JsonConvert.DeserializeObject<BrainDoc>(JsonConvert.SerializeObject(
                FactionStore.ToBrainDoc(st, w.Graph.OwnedBy(Tag), FactionStore.DefaultLogCap)));
            FactionState back = FactionStore.ApplyBrainDoc(doc, new SpatialGraph(), null, null);

            Assert.Equal(23000, back.RaidShortfalls.Single(r => r.Target == "node:N1").LeastLossDps);
            Assert.Equal(61000, back.RaidShortfalls.Single(r => r.Target == "node:N2").LeastLossDps);
            Assert.True(double.IsPositiveInfinity(back.RaidShortfalls.Single(r => r.Target == "node:N3").LeastLossDps));
            Assert.Equal(st.RaidSizedSquadrons, back.RaidSizedSquadrons);
            Assert.Equal(4, back.RaidSizedSquadrons);
            Assert.Equal(T0, back.RaidSizedUtc);
            Assert.Equal(DateTimeKind.Utc, back.RaidSizedUtc.Kind);
        }

        // ---- the roster is sized to bring every raid home with the least loss ----------------------

        /// <summary>The roster grows to the least-loss strength of the least demanding refusal, not to its
        /// acceptable-loss bar: ceil(40,000 / 7,000) = 6 squadrons where the bar alone would have made 4.</summary>
        [Fact]
        public void TheRosterGrowsToTheLeastLossStrength_NotTheAcceptableBar()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 40000, 14000, T0, t);
            var log = new List<string>();
            Refresh(st, w, t, log);
            Assert.Equal(6, Raid(st, t).Squadrons);
            Assert.Contains(log, l => l.Contains(" RAID_ROSTER_RESIZED squadrons=6 ") && l.Contains(" need_dps=40000 accept_dps=23000 "));
        }

        /// <summary>A target no size brings home short of its floor (least-loss strength unreachable) sizes the
        /// roster at its acceptable-loss bar.</summary>
        [Fact]
        public void AnUnreachableLeastLoss_SizesAtTheAcceptableBar()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            RaidShortfall.Record(st, "node:N1", "SPRT", 23000, double.PositiveInfinity, 14000, T0, t);
            Refresh(st, w, t);
            Assert.Equal(4, Raid(st, t).Squadrons);
        }

        // ---- expiry only shrinks -------------------------------------------------------------------

        /// <summary>The hold run that went 18 -> 65 squadrons: a cheap refusal sets the size, a dearer one lands
        /// later, and when the cheap one ages out the dearer one does not raise the roster. Only a refusal newer
        /// than the one the size took in raises it; when everything has aged out the roster is back at the
        /// floor.</summary>
        [Fact]
        public void ARefusalAgeingOut_NeverRaisesTheRoster_OnlyAFreshRefusalDoes()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            var log = new List<string>();
            RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 14000, T0, t);
            Refresh(st, w, t, log);
            Assert.Equal(4, Raid(st, t).Squadrons);

            w.UtcNow = T0.AddHours(1);
            RaidShortfall.Record(st, "node:N2", "IGSL", 70000, 14000, w.UtcNow, t);
            Refresh(st, w, t, log);
            Assert.Equal(4, Raid(st, t).Squadrons);

            // N1 ages out; N2 alone would make 10.
            w.UtcNow = T0 + t.DefenceMemoryWindow + TimeSpan.FromMinutes(1);
            log.Clear();
            Refresh(st, w, t, log);
            Assert.Equal(4, Raid(st, t).Squadrons);
            Assert.True(st.RaidSizing.Held);
            Assert.Equal("node:N2", st.RaidSizing.Least.Target);
            Assert.DoesNotContain(log, l => l.Contains("RAID_ROSTER_RESIZED"));

            // A fresh refusal raises it, to the least demanding of what is remembered.
            w.UtcNow = w.UtcNow.AddMinutes(1);
            RaidShortfall.Record(st, "node:N3", "ISBT", 50000, 14000, w.UtcNow, t);
            Refresh(st, w, t);
            Assert.Equal(8, Raid(st, t).Squadrons);
            Assert.False(st.RaidSizing.Held);

            // Everything ages out: the floor.
            w.UtcNow = w.UtcNow + t.DefenceMemoryWindow;
            Refresh(st, w, t);
            Assert.Equal(2, Raid(st, t).Squadrons);
        }

        /// <summary>A size held below what the remembered refusals would make is lowered by a cheaper one that
        /// ages out no further: the held size never exceeds what is derived.</summary>
        [Fact]
        public void AHeldSize_StillFalls_WhenWhatIsRememberedWouldMakeLess()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = World(t, out st);
            RaidShortfall.Record(st, "node:N1", "SPRT", 70000, 14000, T0, t);
            Refresh(st, w, t);
            Assert.Equal(10, Raid(st, t).Squadrons);
            Assert.True(RaidShortfall.Clear(st, "node:N1"));
            w.UtcNow = T0.AddMinutes(1);
            Refresh(st, w, t);
            Assert.Equal(2, Raid(st, t).Squadrons);
        }

        // ---- the attack reserve bounds what sizes the roster ---------------------------------------

        /// <summary>With no other armed hull, the reserve keeps half of whatever the roster grows to at home, so
        /// no size lets a 60,000 raid fly: the refusal is reserve-bound and the roster stays at its floor.</summary>
        [Fact]
        public void AReserveBoundRefusal_DoesNotSizeTheRoster()
        {
            FactionTuning t = Tuning();
            t.NpcAttackStrengthShare = 0.5;
            FactionState st;
            WorldModel w = World(t, out st);
            RaidShortfall.Record(st, "node:N1", "SPRT", 60000, 14000, T0, t);
            var log = new List<string>();
            Refresh(st, w, t, log);
            Assert.Equal(2, Raid(st, t).Squadrons);
            Assert.Equal(1, st.RaidSizing.ReserveBound);
            Assert.Null(st.RaidSizing.Least);
            Assert.DoesNotContain(log, l => l.Contains("RAID_ROSTER_RESIZED"));
        }

        /// <summary>The control: 100 drones at home besides the roster's own, so half of everything once the
        /// roster is at 4 squadrons (40,000 + 28,000 = 68,000 -> 34,000) lets the 23,000 raid fly.</summary>
        [Fact]
        public void ARefusalTheReserveWouldLetFly_SizesTheRoster()
        {
            FactionTuning t = Tuning();
            t.NpcAttackStrengthShare = 0.5;
            FactionState st;
            WorldModel w = World(t, out st);
            w.Graph.Nodes["H01"].ShipStock["Drone"] = 100;
            Refresh(st, w, t);
            RaidShortfall.Record(st, "node:N1", "SPRT", 23000, 14000, w.UtcNow, t);
            w.UtcNow = T0.AddMinutes(1);
            Refresh(st, w, t);
            Assert.Equal(4, Raid(st, t).Squadrons);
            Assert.Equal(0, st.RaidSizing.ReserveBound);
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
                Tag + " RAID_ROSTER_RESIZED squadrons=4 was=2 floor=2 squadron_dps=7000 target=node:N1 target_tag=SPRT need_dps=23000 accept_dps=23000 shortfalls=1 held=0 reserve_bound=0",
            }, log);

            log.Clear();
            w.UtcNow = T0 + t.DefenceMemoryWindow;
            Refresh(st, w, t, log);
            Assert.Equal(new[]
            {
                Tag + " RAID_ROSTER_RESIZED squadrons=2 was=4 floor=2 squadron_dps=7000 target=none target_tag=none need_dps=0 accept_dps=0 shortfalls=0 held=0 reserve_bound=0",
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
            Assert.Contains(" needDps=23000 leastLossDps=23000 awayDps=0 short=weak", RaidShortfall.Tokens(st, 23000, 14000));
            st.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, FleetId = "F1",
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 10000, RangeM = 800 } },
            });
            Assert.Contains(" needDps=23000 leastLossDps=23000 awayDps=10000 short=busy", RaidShortfall.Tokens(st, 23000, 14000));
            Assert.Contains(" needDps=inf leastLossDps=inf awayDps=10000 short=beyond", RaidShortfall.Tokens(st, double.PositiveInfinity, 14000));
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
