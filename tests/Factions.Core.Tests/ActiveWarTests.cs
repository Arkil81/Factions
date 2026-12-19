using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-685: a player raiding an NPC is answered at the rate it raids, shared with the NPC's
    /// pact partners; the calm owner gap is the floor, not the ceiling.</summary>
    public class ActiveWarTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private sealed class Cat : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                return prefabId == "Gunship" ? new[] { new WeaponBand { Dps = 500, RangeM = 800 } } : new WeaponBand[0];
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

        private static FactionTuning Tuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.FleetSpeedKmPerMin = 1200.0;
            t.RaidCost = 1000;
            t.OffensiveTempo = TimeSpan.FromMinutes(10);
            t.RaidMaxIncomeFractionPerWindow = 0;
            t.RaidBudgetFloor = 1000000;
            t.RaidWealthFractionPerWindow = 0;
            t.SpendBudgetWindowSeconds = 3600;
            t.GuardMaxIncomeFractionPerWindow = 0; t.GuardBudgetFloor = 0;
            t.PatrolMaxIncomeFractionPerWindow = 0; t.PatrolBudgetFloor = 0;
            t.ReinforceMaxIncomeFractionPerWindow = 0; t.ReinforceBudgetFloor = 0;
            t.NodeRaidGraceMinutes = 1440;
            t.NodeRaidOwnerGapMinutes = 720;
            t.ActiveWarWindowMinutes = 1440;
            t.ActiveWarMinResponses = 2;
            t.NpcAttackStrengthShare = 0.5;
            return t;
        }

        private static FactionState Npc(string tag, string personality)
        {
            return new FactionState { Tag = tag, PersonalityId = personality, RngSeed = 1 };
        }

        private static FactionState Player(string tag)
        {
            return new FactionState { Tag = tag, IsPlayerFaction = true, RngSeed = 2 };
        }

        private static PendingFleetAction Fleet(string actor, string id, ActionKind kind = ActionKind.Raid, float dps = 5000, string target = null)
        {
            return new PendingFleetAction
            {
                ActorTag = actor, FleetId = id, Kind = kind, TargetTag = target,
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = dps, RangeM = 800 } },
            };
        }

        private static int _nextId;

        private static void Raided(FactionState npc, FactionState player, int raids, DateTime at, FactionTuning t, float dps = 5000)
        {
            for (int i = 0; i < raids; i++)
                Assert.True(WarLedger.RecordIncoming(npc, player, Fleet(player.Tag, "in" + (++_nextId), dps: dps), at, t));
        }

        private static void Answered(FactionState npc, string player, int raids, DateTime at, FactionTuning t,
                                     IList<FactionState> states = null)
        {
            for (int i = 0; i < raids; i++)
                Assert.True(WarLedger.RecordOutgoing(npc, Fleet(npc.Tag, "out" + (++_nextId), target: player), at, t, states));
        }

        private static SpatialNode PlayerNode(WorldModel w, string id, string owner)
        {
            SpatialNode n = w.Graph.Add(new Vec3(10, 0, 0), 0.6, id);
            n.OwnerFactionTag = owner; n.HoldStrength = 0.9; n.Radius = 40;
            return n;
        }

        // ---- counting ----------------------------------------------------------------------------

        [Fact]
        public void ARaid_CountsOnce_HoweverManySiegeRoundsItFights()
        {
            FactionTuning t = Tuning();
            FactionState sprt = Npc("SPRT", "raider"), nbs = Player("NBS");
            PendingFleetAction raid = Fleet("NBS", "A1");

            Assert.True(WarLedger.RecordIncoming(sprt, nbs, raid, T0, t));
            Assert.False(WarLedger.RecordIncoming(sprt, nbs, raid, T0.AddMinutes(7), t));
            Assert.True(WarLedger.RecordIncoming(sprt, nbs, Fleet("NBS", "A2"), T0.AddMinutes(8), t));

            Assert.Equal(2, WarLedger.Standing(sprt, "NBS", new[] { sprt, nbs }, T0.AddMinutes(9), t).Received);
        }

        [Fact]
        public void OnlyAPlayersRaidOnAnNpc_OpensAWar()
        {
            FactionTuning t = Tuning();
            FactionState sprt = Npc("SPRT", "raider"), memn = Npc("MEMN", "merchant"), nbs = Player("NBS");

            Assert.False(WarLedger.RecordIncoming(sprt, memn, Fleet("MEMN", "M1"), T0, t));
            Assert.False(WarLedger.RecordIncoming(nbs, nbs, Fleet("NBS", "N1"), T0, t));
            Assert.False(WarLedger.RecordIncoming(sprt, nbs, Fleet("NBS", "N2", ActionKind.Trade), T0, t));
            Assert.Empty(sprt.WarRaids);
        }

        // ---- the allowance -----------------------------------------------------------------------

        [Fact]
        public void Calm_TheOwnerGapStillHolds()
        {
            FactionTuning t = Tuning();
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState fctm = Npc("FCTM", "factorum"), nbs = Player("NBS");
            SpatialNode n = PlayerNode(w, "N1", "NBS");
            nbs.LastNodeAttackLandedUtc = T0.AddHours(-1);

            Assert.Equal("owner_gap", NodeRaidGuard.Refusal(fctm, n, ActionKind.Raid, new[] { fctm, nbs }, T0, t));
        }

        [Fact]
        public void AtWar_TheAllowanceIsTheRaidsReceived_PastTheGapAndTheOneInFlight()
        {
            FactionTuning t = Tuning();
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState fctm = Npc("FCTM", "factorum"), nbs = Player("NBS");
            SpatialNode n = PlayerNode(w, "N1", "NBS");
            nbs.LastNodeAttackLandedUtc = T0.AddHours(-1);
            Raided(fctm, nbs, 5, T0.AddHours(-2), t);
            var states = new[] { fctm, nbs };

            Answered(fctm, "NBS", 4, T0.AddHours(-1), t);
            Assert.Null(NodeRaidGuard.Refusal(fctm, n, ActionKind.Raid, states, T0, t));

            Answered(fctm, "NBS", 1, T0.AddMinutes(-1), t);
            Assert.Equal("war_allowance", NodeRaidGuard.Refusal(fctm, n, ActionKind.Conquer, states, T0, t));
            Assert.Null(NodeRaidGuard.Refusal(fctm, n, ActionKind.Retaliate, states, T0, t));
        }

        [Fact]
        public void OneRaid_IsAnsweredAtTheCalmFloorOfTwo_NotMore()
        {
            FactionTuning t = Tuning();
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState fctm = Npc("FCTM", "factorum"), small = Player("SMOL");
            SpatialNode n = PlayerNode(w, "S1", "SMOL");
            Raided(fctm, small, 1, T0.AddHours(-3), t);
            var states = new[] { fctm, small };

            WarStanding s = WarLedger.Standing(fctm, "SMOL", states, T0, t);
            Assert.Equal(1, s.Received);
            Assert.Equal(2, s.Allowance);
            Answered(fctm, "SMOL", 2, T0.AddHours(-1), t);
            Assert.Equal("war_allowance", NodeRaidGuard.Refusal(fctm, n, ActionKind.Raid, states, T0, t));
        }

        [Fact]
        public void PactPartners_ShareOneAllowance_AndAFleetHunterWithoutAPactDoesNot()
        {
            FactionTuning t = Tuning();
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState sprt = Npc("SPRT", "raider"), igsl = Npc("IGSL", "mercantile"),
                         fctm = Npc("FCTM", "factorum"), nbs = Player("NBS");
            sprt.PactWith.Add("IGSL"); igsl.PactWith.Add("SPRT");
            SpatialNode n = PlayerNode(w, "N1", "NBS");
            var states = new[] { sprt, igsl, fctm, nbs };
            Raided(sprt, nbs, 3, T0.AddHours(-2), t);

            WarStanding partner = WarLedger.Standing(igsl, "NBS", states, T0, t);
            Assert.True(partner.AtWar);
            Assert.Equal(3, partner.Allowance);
            // FCTM hunts fleets as SPRT does but holds no pact with it: SPRT's raids are not its war.
            Assert.False(WarLedger.Standing(fctm, "NBS", states, T0, t).AtWar);

            Answered(sprt, "NBS", 2, T0.AddHours(-1), t, states);
            Assert.Null(NodeRaidGuard.Refusal(igsl, n, ActionKind.Raid, states, T0, t));
            Answered(igsl, "NBS", 1, T0.AddHours(-1), t, states);
            // Three raids received, three answers from the pair: shared, so both are spent.
            Assert.Equal("war_allowance", NodeRaidGuard.Refusal(igsl, n, ActionKind.Raid, states, T0, t));
            Assert.Equal("war_allowance", NodeRaidGuard.Refusal(sprt, n, ActionKind.Raid, states, T0, t));
            // FCTM keeps the calm rule against NBS.
            Assert.NotEqual("war_allowance", NodeRaidGuard.Refusal(fctm, n, ActionKind.Raid, states, T0, t));
        }

        /// <summary>The allowance lifts pacing only; a partner at friendly standing with the player never
        /// chooses its nodes (IGSL stands at 1.0 with NBS on production, 2026-12-16).</summary>
        /// <summary>Operator, 2026-12-16: the raided NPC and its pact partners strike back. IGSL stands at 1.0
        /// with NBS and has a peace offer open; while NBS raids SPRT, NBS is a permitted target for IGSL's
        /// answer, until the shared allowance is spent or the war ages out. Its standing is not touched.</summary>
        [Fact]
        public void APartnerFriendlyWithThePlayer_StrikesBack_WhileTheSharedAllowanceLasts()
        {
            FactionTuning t = Tuning();
            t.HostileRelationThreshold = -0.3;
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState sprt = Npc("SPRT", "raider"), igsl = Npc("IGSL", "mercantile"), nbs = Player("NBS");
            sprt.PactWith.Add("IGSL"); igsl.PactWith.Add("SPRT");
            igsl.Relations["NBS"] = 1.0;
            igsl.Proposals["NBS"] = new DiplomacyMessage { IssuedUtc = T0 };
            var states = new[] { sprt, igsl, nbs };
            SpatialNode n = PlayerNode(w, "N1", "NBS");

            WarLedger.RefreshAnswerTargets(igsl, states, T0, t);
            Assert.False(TerrorCampaigns.IsRaidable(igsl, n, t, T0));          // calm: its standing decides

            Raided(sprt, nbs, 3, T0, t);
            WarLedger.RefreshAnswerTargets(igsl, states, T0, t);
            Assert.True(WarLedger.MayAnswer(igsl, "NBS", T0));
            Assert.True(TerrorCampaigns.IsRaidable(igsl, n, t, T0));
            Assert.Equal(1.0, igsl.RelationTo("NBS"));

            Answered(sprt, "NBS", 2, T0, t, states);
            Answered(igsl, "NBS", 1, T0, t, states);                              // 3 of 3, SPRT's war
            WarLedger.RefreshAnswerTargets(igsl, states, T0, t);
            Assert.False(TerrorCampaigns.IsRaidable(igsl, n, t, T0));

            Raided(sprt, nbs, 1, T0.AddMinutes(1), t);
            WarLedger.RefreshAnswerTargets(igsl, states, T0.AddMinutes(1), t);
            Assert.True(TerrorCampaigns.IsRaidable(igsl, n, t, T0.AddMinutes(1)));

            WarLedger.RefreshAnswerTargets(igsl, states, T0.AddHours(25), t);  // aged out
            Assert.False(TerrorCampaigns.IsRaidable(igsl, n, t, T0.AddHours(25)));
        }

        [Fact]
        public void APactOrATruceWithThePlayer_StillForbidsTheAnswer()
        {
            FactionTuning t = Tuning();
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState sprt = Npc("SPRT", "raider"), igsl = Npc("IGSL", "mercantile"), nbs = Player("NBS");
            sprt.PactWith.Add("IGSL"); igsl.PactWith.Add("SPRT");
            igsl.Relations["NBS"] = 1.0;
            var states = new[] { sprt, igsl, nbs };
            SpatialNode n = PlayerNode(w, "N1", "NBS");
            Raided(sprt, nbs, 3, T0, t);
            WarLedger.RefreshAnswerTargets(igsl, states, T0, t);
            Assert.True(TerrorCampaigns.IsRaidable(igsl, n, t, T0));

            igsl.PactWith.Add("NBS");
            Assert.False(WarLedger.MayAnswer(igsl, "NBS", T0));
            Assert.False(TerrorCampaigns.IsRaidable(igsl, n, t, T0));
            igsl.PactWith.Remove("NBS");

            igsl.TruceUntil["NBS"] = T0.AddDays(1);
            Assert.False(WarLedger.MayAnswer(igsl, "NBS", T0));
            Assert.False(TerrorCampaigns.IsRaidable(igsl, n, t, T0));
        }

        [Fact]
        public void AnUninvolvedNpc_KeepsTheCalmRule()
        {
            FactionTuning t = Tuning();
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState sprt = Npc("SPRT", "raider"), memn = Npc("MEMN", "merchant"), nbs = Player("NBS");
            SpatialNode n = PlayerNode(w, "N1", "NBS");
            nbs.LastNodeAttackLandedUtc = T0.AddHours(-1);
            Raided(sprt, nbs, 30, T0.AddHours(-2), t);

            Assert.False(WarLedger.Standing(memn, "NBS", new[] { sprt, memn, nbs }, T0, t).AtWar);
            Assert.Equal("owner_gap", NodeRaidGuard.Refusal(memn, n, ActionKind.Raid, new[] { sprt, memn, nbs }, T0, t));
        }

        [Fact]
        public void TheWarEnds_AsThePlayersRaidsAgeOut()
        {
            FactionTuning t = Tuning();
            FactionState fctm = Npc("FCTM", "factorum"), nbs = Player("NBS");
            Raided(fctm, nbs, 10, T0, t);
            var states = new[] { fctm, nbs };

            Assert.Equal(10, WarLedger.Standing(fctm, "NBS", states, T0.AddHours(23), t).Allowance);
            Assert.False(WarLedger.Standing(fctm, "NBS", states, T0.AddHours(24).AddMinutes(1), t).AtWar);
        }

        [Fact]
        public void WithTheWindowOff_ThereIsNoWar()
        {
            FactionTuning t = Tuning();
            FactionState fctm = Npc("FCTM", "factorum"), nbs = Player("NBS");
            Raided(fctm, nbs, 3, T0, t);
            t.ActiveWarWindowMinutes = 0;
            Assert.False(WarLedger.Standing(fctm, "NBS", new[] { fctm, nbs }, T0, t).AtWar);
        }

        // ---- size --------------------------------------------------------------------------------

        [Fact]
        public void AnAnswer_IsNoStrongerThanTheRaidItAnswers()
        {
            FactionTuning t = Tuning();
            FactionState fctm = Npc("FCTM", "factorum"), nbs = Player("NBS");

            Raided(fctm, nbs, 1, T0, t, dps: 5000);
            Assert.Equal(5000, WarLedger.SizeLimit(WarLedger.Standing(fctm, "NBS", new[] { fctm, nbs }, T0, t)), 3);
            Raided(fctm, nbs, 1, T0, t, dps: 7000);
            Assert.Equal(7000, WarLedger.SizeLimit(WarLedger.Standing(fctm, "NBS", new[] { fctm, nbs }, T0, t)), 3);
            Assert.Equal(double.MaxValue, WarLedger.SizeLimit(new WarStanding()));
        }

        /// <summary>Review, 2026-12-17: the allowance belongs to the raided NPC's war. A is in a pact with B
        /// and with C, which hold none with each other; one raid on A is answered twice in all, not twice by
        /// each partner.</summary>
        [Fact]
        public void OneRaid_OnAnNpcWithTwoUnrelatedPartners_IsAnsweredTwiceInAll()
        {
            FactionTuning t = Tuning();
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState a = Npc("AAA", "raider"), b = Npc("BBB", "raider"), c = Npc("CCC", "raider"), nbs = Player("NBS");
            a.PactWith.Add("BBB"); b.PactWith.Add("AAA");
            a.PactWith.Add("CCC"); c.PactWith.Add("AAA");
            SpatialNode n = PlayerNode(w, "N1", "NBS");
            var states = new[] { a, b, c, nbs };
            Raided(a, nbs, 1, T0.AddHours(-2), t);

            int answers = 0;
            for (int round = 0; round < 4; round++)
                foreach (FactionState s in new[] { b, c })
                {
                    if (NodeRaidGuard.Refusal(s, n, ActionKind.Raid, states, T0, t) != null) continue;
                    Answered(s, "NBS", 1, T0.AddHours(-1), t, states);
                    answers++;
                }

            Assert.Equal(2, answers);
            Assert.All(b.WarRaids.Concat(c.WarRaids).Where(r => !r.Incoming), r => Assert.Equal("AAA", r.ForVictim));
            foreach (FactionState s in new[] { a, b, c })
                Assert.Equal("war_allowance", NodeRaidGuard.Refusal(s, n, ActionKind.Raid, states, T0, t));
        }

        /// <summary>A partner raided in its own right answers for itself once its partner's war is spent:
        /// each war is answered to its own allowance.</summary>
        [Fact]
        public void APartnerRaidedItself_AnswersItsOwnWarOnceItsPartnersIsSpent()
        {
            FactionTuning t = Tuning();
            WorldModel w = TestSupport.World(); w.UtcNow = T0;
            FactionState a = Npc("AAA", "raider"), b = Npc("BBB", "raider"), nbs = Player("NBS");
            a.PactWith.Add("BBB"); b.PactWith.Add("AAA");
            SpatialNode n = PlayerNode(w, "N1", "NBS");
            var states = new[] { a, b, nbs };
            Raided(a, nbs, 3, T0.AddHours(-2), t);
            Raided(b, nbs, 1, T0.AddHours(-2), t);

            int answers = 0;
            while (answers < 10 && NodeRaidGuard.Refusal(b, n, ActionKind.Raid, states, T0, t) == null)
            {
                Answered(b, "NBS", 1, T0.AddHours(-1), t, states);
                answers++;
            }
            Assert.Equal(3 + 2, answers);
            Assert.Equal(3, b.WarRaids.Count(r => !r.Incoming && r.ForVictim == "AAA"));
            Assert.Equal(2, b.WarRaids.Count(r => !r.Incoming && r.ForVictim == null));
        }

        /// <summary>Review, 2026-12-17: an NPC's attacks away together stay within half its whole strength,
        /// parked and in flight, calm or at war; the second attack is measured against the first.</summary>
        [Fact]
        public void NpcAttacks_TogetherLeaveHalfTheWholeStrengthHome()
        {
            FactionState us, them;
            WorldModel w = ManagerWorld(out us, out them);
            w.Graph.Nodes["HOME"].ShipStock["Gunship"] = 10;                 // 5,000 DPS
            FactionTuning t = Tuning();
            var log = new List<string>();

            PendingFleetAction first;
            Assert.True(Send(us, "T1", 4000, w, t, log, out first));
            Assert.Equal(2500, ShipPool.TotalDps(first.WeaponBands), 3);      // half of 5,000, not the 4,000 asked
            Assert.Equal(5, w.Graph.Nodes["HOME"].ShipStock["Gunship"]);

            PendingFleetAction second;
            Assert.False(Send(us, "T2", 500, w, t, log, out second));         // 2,500 away of 5,000
            Assert.Single(us.PendingFleets);
            Assert.Equal(5, w.Graph.Nodes["HOME"].ShipStock["Gunship"]);
            Assert.Contains(log, l => l.StartsWith("US RAID_REFUSED kind=Raid") && l.Contains("why=reserve")
                                      && l.Contains("awayDps=2500 wholeDps=5000"));

            // Refused every pass while it is spent; written once per quarter hour.
            var reports = new OffensiveDispatch.BlockedFleetReports();
            log.Clear();
            for (int m = 0; m < 20; m++)
            {
                w.UtcNow = T0.AddMinutes(m);
                Assert.False(Send(us, "T" + (1 + m % 3), 500, w, t, log, out second, reports));
            }
            Assert.Equal(2, log.Count(l => l.Contains("why=reserve")));
        }

        [Fact]
        public void APlayerFaction_IsNotHeldToTheReserve()
        {
            FactionState us, them;
            WorldModel w = ManagerWorld(out us, out them);
            w.Graph.Nodes["HOME"].ShipStock["Gunship"] = 10;
            us.IsPlayerFaction = true;
            FactionTuning t = Tuning();
            PendingFleetAction fleet;
            Assert.True(Send(us, "T1", 4000, w, t, new List<string>(), out fleet));
            Assert.Equal(4000, ShipPool.TotalDps(fleet.WeaponBands), 3);
        }

        private static bool Send(FactionState st, string target, double dps, WorldModel w, FactionTuning t,
                                 List<string> log, out PendingFleetAction fleet,
                                 OffensiveDispatch.BlockedFleetReports reports = null)
        {
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = target, TargetFactionTag = "THEM" };
            return OffensiveDispatch.Dispatch(st, intent, w, t, immediate: false, prefabCatalogue: w.PrefabCatalogue,
                itemVolumes: null, itemMasses: null, blockedReports: reports, log: log.Add, eventWriter: null,
                fleet: out fleet, targetDps: dps, sizeToTarget: true);
        }

        // ---- through the manager -----------------------------------------------------------------

        private static WorldModel ManagerWorld(out FactionState us, out FactionState them)
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            w.SetTreasury("US", 5000000);
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "HOME");
            home.OwnerFactionTag = "US"; home.HoldStrength = 0.9; home.Radius = 40;
            foreach (string id in new[] { "T1", "T2", "T3" })
            {
                SpatialNode n = w.Graph.Add(new Vec3(10 * (id[1] - '0'), 0, 0), 0.6, id);
                n.OwnerFactionTag = "THEM"; n.HoldStrength = 0.9; n.Radius = 40;
                w.Graph.Connect("HOME", id);
            }
            w.PrefabCatalogue = new Cat();
            home.ShipStock["Gunship"] = 6;
            us = new FactionState { Tag = "US", RngSeed = 1, PersonalityId = "factorum" };
            us.Relations["THEM"] = -0.9;
            them = Player("THEM");
            them.LastNodeAttackLandedUtc = T0.AddHours(-1);
            var objective = new CampaignObjective { Kind = CampaignObjectiveKind.Terrorise, Cause = CampaignCause.Predation };
            objective.Candidates.Add("T1"); objective.Candidates.Add("T2"); objective.Candidates.Add("T3");
            var focus = new CampaignFocus
            {
                Id = "raid:test", CenterNodeId = "HOME", SetAtUtc = T0, ExpiresAtUtc = T0.AddDays(2),
            };
            focus.RegionMembers.Add("HOME");
            focus.Objectives.Add(objective);
            us.CampaignFoci.Add(focus);
            return w;
        }

        [Fact]
        public void TheManager_AnswersAWarPastTheOwnerGap_AndLogsTheNumbers()
        {
            FactionState us, them;
            WorldModel w = ManagerWorld(out us, out them);
            FactionTuning t = Tuning();
            Raided(us, them, 3, T0.AddHours(-2), t);

            var log = new List<string>();
            var fm = new FleetManager();
            fm.Tick(new[] { us, them }, w, t, log);

            Assert.Contains(log, l => l.StartsWith("US WAR_RESPONSE_OPEN target=THEM received=3 sent=0 allowance=3"));
            Assert.Equal(5000, us.MusterThreatDps);   // what the planner musters against (FAC-686)
            Assert.Contains(log, l => l.StartsWith("US WAR_RESPONSE target=THEM node=T"));
            Assert.Single(us.PendingFleets.Where(f => f.Kind == ActionKind.Raid));
            Assert.Single(us.WarRaids.Where(r => !r.Incoming));

            // A hunter with a node raid in flight is cooling down (HuntPolicy), but a war answer is
            // paced by its allowance instead: a second raid goes at another node.
            w.UtcNow = T0.AddMinutes(30);
            Assert.True(HuntPolicy.InNodeRaidCooldown(us, w.UtcNow, t));
            fm.Tick(new[] { us, them }, w, t, log);
            Assert.Equal(2, us.PendingFleets.Count(f => f.Kind == ActionKind.Raid));

            // Aged out: the war closes, and the cooldown holds the hunter again.
            w.UtcNow = T0.AddHours(23);
            log.Clear();
            fm.Tick(new[] { us, them }, w, t, log);
            Assert.Contains(log, l => l.StartsWith("US WAR_RESPONSE_ENDED target=THEM received=0"));
            Assert.Equal(0, us.MusterThreatDps);
            Assert.Equal(2, us.PendingFleets.Count(f => f.Kind == ActionKind.Raid));
        }

        /// <summary>Review, 2026-12-17: the war bookkeeping walks every ledger per player, so the pass reruns
        /// it only when a ledger moved, or once a minute for raids ageing out.</summary>
        [Fact]
        public void TheManager_RedoesTheWarBookkeeping_OnlyWhenALedgerMovesOrAMinutePasses()
        {
            FactionState us, them;
            WorldModel w = ManagerWorld(out us, out them);
            FactionTuning t = Tuning();
            Raided(us, them, 1, T0.AddHours(-2), t);
            var fm = new FleetManager();
            var states = new[] { us, them };
            fm.Tick(states, w, t, new List<string>());
            Assert.Equal(5000, us.MusterThreatDps);

            w.UtcNow = T0.AddSeconds(5);
            Raided(us, them, 1, w.UtcNow, t, dps: 9000);
            fm.Tick(states, w, t, new List<string>());
            Assert.Equal(9000, us.MusterThreatDps);                 // a ledger moved

            us.MusterThreatDps = 0;
            w.UtcNow = T0.AddSeconds(10);
            fm.Tick(states, w, t, new List<string>());
            Assert.Equal(0, us.MusterThreatDps);                    // nothing moved: not redone

            w.UtcNow = T0.AddSeconds(70);
            fm.Tick(states, w, t, new List<string>());
            Assert.Equal(9000, us.MusterThreatDps);                 // a minute on
        }

        [Fact]
        public void TheManager_RefusesAnAnswerStrongerThanTheRaidItAnswers()
        {
            FactionState us, them;
            WorldModel w = ManagerWorld(out us, out them);
            FactionTuning t = Tuning();
            Raided(us, them, 3, T0.AddHours(-2), t, dps: 100);   // a 100-DPS raid; one Gunship is 500

            var log = new List<string>();
            new FleetManager().Tick(new[] { us, them }, w, t, log);

            Assert.Empty(us.PendingFleets.Where(f => f.Kind == ActionKind.Raid));
            Assert.Contains(log, l => l.Contains("RAID_REFUSED") && l.Contains("why=war_size haveDps=500 limitDps=100"));
            Assert.Equal(6, w.Graph.Nodes["HOME"].ShipStock["Gunship"]);
        }

        // ---- persistence -------------------------------------------------------------------------

        /// <summary>Review, 2026-12-17: the answer permits are rebuilt at load, not left empty until the
        /// first fleet pass; and an answer keeps the war it was counted against across a restart.</summary>
        [Fact]
        public void AfterARestart_APartnerMayStrikeBack_AndItsAnswersStayCountedAgainstThePartnersWar()
        {
            FactionTuning t = Tuning();
            FactionState sprt = Npc("SPRT", "raider"), igsl = Npc("IGSL", "mercantile"), nbs = Player("NBS");
            sprt.PactWith.Add("IGSL"); igsl.PactWith.Add("SPRT");
            Raided(sprt, nbs, 3, T0, t);
            Answered(igsl, "NBS", 1, T0, t, new[] { sprt, igsl, nbs });

            var back = new List<FactionState>();
            foreach (FactionState s in new[] { sprt, igsl })
            {
                string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(s, new SpatialNode[0], 10));
                back.Add(FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph()));
            }
            back.Add(nbs);
            Assert.False(WarLedger.MayAnswer(back[1], "NBS", T0));
            WarLedger.RefreshAll(back, T0.AddMinutes(1), t);
            Assert.True(WarLedger.MayAnswer(back[1], "NBS", T0.AddMinutes(1)));
            Assert.Equal("SPRT", back[1].WarRaids.Single(r => !r.Incoming).ForVictim);
            Assert.Equal(1, WarLedger.Standing(back[0], "NBS", back, T0.AddMinutes(1), t).Sent);
        }

        [Fact]
        public void TheLedger_SurvivesARestart()
        {
            FactionTuning t = Tuning();
            FactionState fctm = Npc("FCTM", "factorum"), nbs = Player("NBS");
            Raided(fctm, nbs, 2, T0, t);
            Answered(fctm, "NBS", 1, T0, t);

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(fctm, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());

            WarStanding s = WarLedger.Standing(back, "NBS", new[] { back, nbs }, T0.AddHours(1), t);
            Assert.Equal(2, s.Received);
            Assert.Equal(1, s.Sent);
            Assert.Equal(5000, s.AttackerDps);
            Assert.DoesNotContain("WarRaids", JsonConvert.SerializeObject(FactionStore.ToBrainDoc(Npc("X", null), new SpatialNode[0], 10)));
        }
    }
}
