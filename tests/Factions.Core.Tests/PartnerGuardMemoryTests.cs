using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-694: an NPC prices the Guards a target's pact partners send, from the meetings it had itself
    /// inside <see cref="FactionTuning.PartnerGuardMemoryHours"/> (operator, 2026-12-17: "count allies' guards if
    /// seen defending in the last 3 days").</summary>
    public class PartnerGuardMemoryTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

        private sealed class Cat : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                if (prefabId == "Drone") return new[] { new WeaponBand { Dps = 2000, RangeM = 800 } };
                if (prefabId == "Alsvidr") return new[] { new WeaponBand { Dps = 48000, RangeM = 800 } };
                return new WeaponBand[0];
            }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint)
            {
                return role == "Raid" ? new List<string> { "Drone" } : new List<string>();
            }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        /// <summary>FCTM raids a SPRT node with 30 drones (60k); SPRT's node is weak, its pact partner IGSL's
        /// Guards are not parked anywhere the census sees.</summary>
        private static WorldModel World(out FactionState fctm, out FactionState sprt, out FactionState igsl)
        {
            WorldModel w = TestSupport.World();
            w.Tuning.NpcAttackStrengthShare = 0;
            w.UtcNow = T0;
            w.PrefabCatalogue = new Cat();
            w.SetTreasury("FCTM", 10_000_000);
            w.SetTreasury("SPRT", 1_000_000_000);
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 1.0, "HOME");
            home.OwnerFactionTag = "FCTM"; home.HoldStrength = 1.0; home.StableStationId = 1; home.Radius = 40;
            home.ShipStock["Drone"] = 30;
            SpatialNode mark = w.Graph.Add(new Vec3(4000, 0, 0), 0.6, "MARK");
            mark.OwnerFactionTag = "SPRT"; mark.HoldStrength = 1.0; mark.Radius = 40;
            mark.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = 1000, RangeM = 800 } };
            fctm = new FactionState { Tag = "FCTM", RngSeed = 1, PersonalityId = "factorum" };
            sprt = new FactionState { Tag = "SPRT", RngSeed = 2 };
            igsl = new FactionState { Tag = "IGSL", RngSeed = 3 };
            sprt.PactWith.Add("IGSL"); igsl.PactWith.Add("SPRT");
            var focus = new CampaignFocus { Id = "raid:MARK", CenterNodeId = "HOME", SetAtUtc = T0, ExpiresAtUtc = T0.AddDays(10) };
            focus.RegionMembers.Add("HOME");
            var objective = new CampaignObjective { Kind = CampaignObjectiveKind.Terrorise, Cause = CampaignCause.Grudge, TargetNodeId = "MARK" };
            objective.Candidates.Add("MARK");
            focus.Objectives.Add(objective);
            fctm.CampaignFoci.Add(focus);
            return w;
        }

        private static void Met(FactionState attacker, string partner, string defended, int alsvidr, DateTime at, FactionTuning t)
        {
            var hulls = Enumerable.Repeat("Alsvidr", alsvidr).ToList();
            Assert.True(PartnerGuardMemory.Note(attacker, "M" + at.Ticks, partner, defended, hulls, 48000.0 * alsvidr, at, t));
        }

        private static List<string> Tick(WorldModel w, params FactionState[] states)
        {
            var log = new List<string>();
            new FleetManager().Tick(states.ToList(), w, w.Tuning, log);
            return log;
        }

        [Fact]
        public void AMetPartner_IsPriced_AndTheRaidIsRefused()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            Met(fctm, "IGSL", "SPRT", 3, T0.AddHours(-10), w.Tuning);
            List<string> log = Tick(w, fctm, sprt, igsl);
            Assert.DoesNotContain(fctm.PendingFleets, f => f.Kind == ActionKind.Raid);
            Assert.Contains(log, l => l.StartsWith("FCTM RAID_REFUSED"));
            // The meeting is written once, dated by its age, and not again on the next pass.
            string noted = Assert.Single(log, l => l.StartsWith("FCTM PARTNER_GUARD_NOTED ", StringComparison.Ordinal));
            Assert.Contains(" partner=IGSL for=SPRT ", noted);
            Assert.EndsWith(" hulls=3 dps=144000 age_s=36000", noted);
        }

        [Fact]
        public void AMeeting_IsWrittenOncePerManager()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            Met(fctm, "IGSL", "SPRT", 3, T0.AddHours(-10), w.Tuning);
            var manager = new FleetManager();
            var states = new List<FactionState> { fctm, sprt, igsl };
            var first = new List<string>();
            manager.Tick(states, w, w.Tuning, first);
            w.UtcNow = T0.AddMinutes(2);
            var second = new List<string>();
            manager.Tick(states, w, w.Tuning, second);
            Assert.Single(first, l => l.Contains(" PARTNER_GUARD_NOTED "));
            Assert.DoesNotContain(second, l => l.Contains(" PARTNER_GUARD_NOTED "));
        }

        // The control: the same world with nothing met flies the raid.
        [Fact]
        public void NothingMet_TheRaidFlies()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            Tick(w, fctm, sprt, igsl);
            Assert.Contains(fctm.PendingFleets, f => f.Kind == ActionKind.Raid);
        }

        [Fact]
        public void AfterTheWindow_ItIsNotCounted_AndIsDropped()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            Met(fctm, "IGSL", "SPRT", 3, T0 - TimeSpan.FromHours(w.Tuning.PartnerGuardMemoryHours) - TimeSpan.FromMinutes(1), w.Tuning);
            Tick(w, fctm, sprt, igsl);
            Assert.Contains(fctm.PendingFleets, f => f.Kind == ActionKind.Raid);
            Assert.Empty(fctm.PartnerGuards);
        }

        [Fact]
        public void WhenThePactHasEnded_ItIsNotCounted()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            Met(fctm, "IGSL", "SPRT", 3, T0.AddHours(-10), w.Tuning);
            sprt.PactWith.Clear(); igsl.PactWith.Clear();
            Tick(w, fctm, sprt, igsl);
            Assert.Contains(fctm.PendingFleets, f => f.Kind == ActionKind.Raid);
        }

        [Fact]
        public void MetDefendingAnotherFaction_ItIsNotCounted()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            Met(fctm, "IGSL", "ISBT", 3, T0.AddHours(-10), w.Tuning);
            Tick(w, fctm, sprt, igsl);
            Assert.Contains(fctm.PendingFleets, f => f.Kind == ActionKind.Raid);
        }

        [Fact]
        public void AnotherAttacker_HasNotLearnedIt()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            var other = new FactionState { Tag = "NBSX", RngSeed = 9 };
            Met(other, "IGSL", "SPRT", 3, T0.AddHours(-10), w.Tuning);
            Tick(w, fctm, sprt, igsl, other);
            Assert.Contains(fctm.PendingFleets, f => f.Kind == ActionKind.Raid);
        }

        [Fact]
        public void APlayersOwnRaid_IsUnchanged_AndLearnsNothing()
        {
            var t = TestSupport.Tuning();
            var player = new FactionState { Tag = "PLY", IsPlayerFaction = true };
            Assert.False(PartnerGuardMemory.Note(player, "M", "IGSL", "SPRT", new List<string> { "Alsvidr" }, 48000, T0, t));
            Assert.Empty(player.PartnerGuards);
        }

        [Fact]
        public void TheRecord_SurvivesARestart_AndIsOmittedWhenEmpty()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            Met(fctm, "IGSL", "SPRT", 3, T0.AddHours(-10), w.Tuning);
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(fctm, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), w.Graph);
            PartnerGuardSighting s = Assert.Single(back.PartnerGuards);
            Assert.Equal("IGSL", s.Partner);
            Assert.Equal("SPRT", s.Defended);
            Assert.Equal(T0.AddHours(-10), s.Utc);
            Assert.Equal(new[] { "Alsvidr", "Alsvidr", "Alsvidr" }, s.Hulls.ToArray());
            Assert.Equal(0f, s.Against);
            Assert.DoesNotContain("\"Vs\"", json);
            Assert.DoesNotContain("\"Won\"", json);
            // The attacking fleet's DPS, which the answer is priced in proportion to (FAC-696), round-trips.
            PartnerGuardMemory.Note(fctm, "M2", "SPRT", "SPRT", new List<string> { "Alsvidr" }, 16000, T0.AddHours(-5), w.Tuning, against: 8000);
            PartnerGuardMemory.MarkPrevailed(fctm, "M2");
            FactionState back2 = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(
                JsonConvert.SerializeObject(FactionStore.ToBrainDoc(fctm, new SpatialNode[0], 10))), w.Graph);
            Assert.Equal(8000f, back2.PartnerGuards.Single(g => g.Meeting == "M2").Against);
            Assert.True(back2.PartnerGuards.Single(g => g.Meeting == "M2").Prevailed);
            Assert.False(back2.PartnerGuards.Single(g => g.Meeting != "M2").Prevailed);
            Assert.DoesNotContain("PartnerGuards", JsonConvert.SerializeObject(
                FactionStore.ToBrainDoc(new FactionState { Tag = "X" }, new SpatialNode[0], 10)));
            // An old brain, written before the field, loads with none.
            Assert.Empty(FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>("{\"Tag\":\"Y\"}"), w.Graph).PartnerGuards);

            // The loaded record prices.
            Assert.Equal(3, PartnerGuardMemory.ExpectedResponse(back, new[] { back, sprt, igsl }, w.Graph.Nodes["MARK"],
                T0, w.Tuning).Count);
        }

        // The meeting files it: an NPC raid on SPRT's node meets IGSL's Guard standing there.
        [Fact]
        public void AGuardMeeting_FilesThePartnersHulls_ForTheAttackerOnly()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            igsl.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "IGSL", TargetNodeId = "MARK", FleetId = "G1",
                DepartedUtc = T0.AddMinutes(-5), EstimatedArrivalUtc = T0.AddMinutes(-5), Resolved = true,
                ShipPrefabId = "Alsvidr", ConvoySize = 2,
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 96000, RangeM = 800 } },
            });
            fctm.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "FCTM", TargetTag = "SPRT", TargetNodeId = "MARK",
                OriginNodeId = "HOME", ReturnNodeId = "HOME", OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(4000, 0, 0),
                DepartedUtc = T0, EstimatedArrivalUtc = T0, ShipPrefabId = "Drone", ConvoySize = 5, FleetId = "R1",
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 10000, RangeM = 800 } },
            });
            PendingFleetResolver.ResolveArrivals(new List<FactionState> { fctm, sprt, igsl }, w, w.Tuning,
                new SeededRandom(1), new List<string>(), null);
            PartnerGuardSighting s = Assert.Single(fctm.PartnerGuards);
            Assert.Equal("IGSL", s.Partner);
            Assert.Equal("SPRT", s.Defended);
            Assert.Equal(2, s.Hulls.Count);
            Assert.Empty(sprt.PartnerGuards);
            Assert.Empty(igsl.PartnerGuards);
        }
        // FAC-696: the owner's own Guards are filed the same way, and a raid that met none files a response of nothing.
        [Fact]
        public void TheOwnersOwnGuard_IsFiled_AsTheOwnersResponse()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            sprt.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "SPRT", TargetNodeId = "MARK", FleetId = "G1",
                DepartedUtc = T0.AddMinutes(-5), EstimatedArrivalUtc = T0.AddMinutes(-5), Resolved = true,
                ShipPrefabId = "Alsvidr", ConvoySize = 2,
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 96000, RangeM = 800 } },
            });
            fctm.PendingFleets.Add(RaidOnMark());
            PendingFleetResolver.ResolveArrivals(new List<FactionState> { fctm, sprt, igsl }, w, w.Tuning,
                new SeededRandom(1), new List<string>(), null);
            PartnerGuardSighting s = Assert.Single(fctm.PartnerGuards);
            Assert.Equal("SPRT", s.Partner);
            Assert.Equal("SPRT", s.Defended);
            Assert.Equal(2, s.Hulls.Count);
        }

        [Fact]
        public void ARaidThatLandsWithNoGuardMet_FilesAResponseOfNothing()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            fctm.PendingFleets.Add(RaidOnMark());
            var log = new List<string>();
            for (int i = 0; i < 40 && fctm.PartnerGuards.Count == 0; i++)
            {
                PendingFleetResolver.ResolveArrivals(new List<FactionState> { fctm, sprt, igsl }, w, w.Tuning,
                    new SeededRandom(1), log, null);
                w.UtcNow = w.UtcNow.AddMinutes(1);
            }
            PartnerGuardSighting s = Assert.Single(fctm.PartnerGuards);
            Assert.Equal("SPRT", s.Partner);
            Assert.Equal("SPRT", s.Defended);
            Assert.Empty(s.Hulls);
            bool known;
            Assert.Empty(PartnerGuardMemory.ExpectedResponse(fctm, new List<FactionState> { fctm, sprt, igsl },
                w.Graph.Nodes["MARK"], w.UtcNow, w.Tuning, out known));
            Assert.True(known);
        }

        // FAC-696: an attack that reached its target saw it, so the attacker's belief of the node is what it is now.
        [Fact]
        public void ARaidThatReachedItsTarget_SawIt()
        {
            FactionState fctm, sprt, igsl;
            WorldModel w = World(out fctm, out sprt, out igsl);
            fctm.PendingFleets.Add(RaidOnMark());
            KnownNode before;
            Assert.False(fctm.Knowledge.TryGetSnapshot("MARK", w.UtcNow, w.Tuning.DiscoveryHorizon, out before));
            for (int i = 0; i < 40 && fctm.PartnerGuards.Count == 0; i++)
            {
                PendingFleetResolver.ResolveArrivals(new List<FactionState> { fctm, sprt, igsl }, w, w.Tuning,
                    new SeededRandom(1), new List<string>(), null);
                w.UtcNow = w.UtcNow.AddMinutes(1);
            }
            KnownNode seen;
            Assert.True(fctm.Knowledge.TryGetSnapshot("MARK", w.UtcNow, w.Tuning.DiscoveryHorizon, out seen));
            Assert.Equal("SPRT", seen.OwnerTag);
            Assert.Equal(w.Graph.Nodes["MARK"].HoldStrength, seen.HoldStrength, 6);
            // And what stood there, at Armament: it was close enough to count the guns.
            double dps;
            Assert.True(KnowledgeView.TryKnownDefenceDps("FCTM", new List<FactionKnowledge> { fctm.Knowledge },
                w.Graph.Nodes["MARK"], w.UtcNow, w.Tuning, out dps));
            Assert.Equal(CombatStrength.OfNodeDefence(w.Graph.Nodes["MARK"], w.PrefabCatalogue, w.Tuning), dps, 0);
            Assert.True(dps >= 1000);
        }

        private static PendingFleetAction RaidOnMark()
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "FCTM", TargetTag = "SPRT", TargetNodeId = "MARK",
                OriginNodeId = "HOME", ReturnNodeId = "HOME", OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(4000, 0, 0),
                DepartedUtc = T0, EstimatedArrivalUtc = T0, ShipPrefabId = "Drone", ConvoySize = 5, FleetId = "R1",
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 10000, RangeM = 800 } },
            };
        }
    }
}
