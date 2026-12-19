using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// FAC-564: a node in its first day is not attacked by anyone; a player faction's nodes take one
    /// landed Raid or Conquer per owner gap, and a raid on a player's node is sized to what stands
    /// there rather than to the attacker's posture.
    /// </summary>
    public class NodeRaidGuardTests
    {
        private sealed class Cat : IPrefabCatalogue
        {
            public readonly Dictionary<string, float> Dps = new Dictionary<string, float>();
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                float dps;
                return Dps.TryGetValue(prefabId, out dps)
                    ? new[] { new WeaponBand { Dps = dps, RangeM = 800 } }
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

        private static FactionTuning ManagerTuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.NpcAttackStrengthShare = 0;   // the attack reserve is ActiveWarTests'
            t.FleetSpeedKmPerMin = 1200.0;
            t.RaidCost = 1000;
            t.ConquerCost = 2000;
            t.ConquerHoldCeiling = 0.15;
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
            return t;
        }

        private static SpatialNode AddNode(WorldModel w, string id, string owner, Vec3 pos, double hold = 0.9)
        {
            SpatialNode n = w.Graph.Add(pos, 0.6, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = hold;
            n.Radius = 40;
            return n;
        }

        /// <summary>US with a stocked home, and THEM holding T1 and T2. THEM's state is returned so a
        /// test can make it a player faction.</summary>
        private static WorldModel World(out FactionState us, out FactionState them, out Cat cat)
        {
            WorldModel w = TestSupport.World();
            w.SetTreasury("US", 5000000);
            SpatialNode home = AddNode(w, "HOME", "US", new Vec3(0, 0, 0));
            AddNode(w, "T1", "THEM", new Vec3(10, 0, 0));
            AddNode(w, "T2", "THEM", new Vec3(20, 0, 0));
            w.Graph.Connect("HOME", "T1");
            w.Graph.Connect("HOME", "T2");
            cat = new Cat();
            cat.Dps["Gunship"] = 500f;
            w.PrefabCatalogue = cat;
            home.ShipStock["Gunship"] = 6;
            us = new FactionState { Tag = "US", RngSeed = 1 };
            us.Relations["THEM"] = -0.9;
            them = new FactionState { Tag = "THEM", RngSeed = 2 };
            return w;
        }

        private static void GiveObjective(FactionState st, CampaignObjectiveKind kind, CampaignCause cause,
            DateTime nowUtc, bool playerIssued, params string[] candidates)
        {
            var objective = new CampaignObjective { Kind = kind, Cause = cause };
            foreach (string c in candidates) objective.Candidates.Add(c);
            var focus = new CampaignFocus
            {
                Id = (kind == CampaignObjectiveKind.SeizeRegion ? "conquest:" : "raid:") + "test",
                CenterNodeId = "HOME",
                SetAtUtc = nowUtc,
                ExpiresAtUtc = nowUtc.AddHours(2),
                PlayerIssued = playerIssued,
            };
            focus.RegionMembers.Add("HOME");
            focus.Objectives.Add(objective);
            st.CampaignFoci.Add(focus);
        }

        private static List<PendingFleetAction> Attacks(FactionState st)
        {
            return st.PendingFleets.Where(f => OffensiveDispatch.IsCombatFleetAction(f.Kind)).ToList();
        }

        // ---- grace -------------------------------------------------------------------------------

        [Fact]
        public void Grace_HoldsANewNode_AndTheRaidGoesToTheNextCandidate()
        {
            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            FactionTuning t = ManagerTuning();
            w.Graph.Nodes["T1"].OwnedSinceUtc = w.UtcNow.AddHours(-1);
            GiveObjective(us, CampaignObjectiveKind.Terrorise, CampaignCause.Predation, w.UtcNow, false, "T1", "T2");

            var log = new List<string>();
            new FleetManager().Tick(new[] { us, them }, w, t, log);

            PendingFleetAction raid = Assert.Single(Attacks(us));
            Assert.Equal("T2", raid.TargetNodeId);
            string held = Assert.Single(log.Where(l => l.Contains("NODE_RAID_HELD")));
            Assert.Contains("US NODE_RAID_HELD T1 owner=THEM why=grace until=", held);
        }

        [Fact]
        public void Grace_EndsAfterADay()
        {
            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            FactionTuning t = ManagerTuning();
            w.Graph.Nodes["T1"].OwnedSinceUtc = w.UtcNow.AddMinutes(-1441);
            GiveObjective(us, CampaignObjectiveKind.Terrorise, CampaignCause.Predation, w.UtcNow, false, "T1");

            new FleetManager().Tick(new[] { us, them }, w, t, new List<string>());

            Assert.Equal("T1", Assert.Single(Attacks(us)).TargetNodeId);
        }

        [Theory]
        [InlineData(CampaignObjectiveKind.Terrorise, CampaignCause.Retaliation, false)]
        [InlineData(CampaignObjectiveKind.Terrorise, CampaignCause.Directive, true)]
        [InlineData(CampaignObjectiveKind.SeizeRegion, CampaignCause.Predation, false)]
        public void Grace_HoldsEveryKindOfAttack_PlayerDirectivesIncluded(CampaignObjectiveKind kind,
            CampaignCause cause, bool playerIssued)
        {
            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            FactionTuning t = ManagerTuning();
            SpatialNode t1 = w.Graph.Nodes["T1"];
            t1.OwnedSinceUtc = w.UtcNow.AddHours(-1);
            t1.HoldStrength = 0.1;   // a conquest would send Conquer
            GiveObjective(us, kind, cause, w.UtcNow, playerIssued, "T1");

            new FleetManager().Tick(new[] { us, them }, w, t, new List<string>());

            Assert.Empty(Attacks(us));
        }

        [Fact]
        public void Grace_ZeroTurnsItOff()
        {
            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            FactionTuning t = ManagerTuning();
            t.NodeRaidGraceMinutes = 0;
            w.Graph.Nodes["T1"].OwnedSinceUtc = w.UtcNow.AddHours(-1);
            GiveObjective(us, CampaignObjectiveKind.Terrorise, CampaignCause.Predation, w.UtcNow, false, "T1");

            new FleetManager().Tick(new[] { us, them }, w, t, new List<string>());

            Assert.Single(Attacks(us));
        }

        [Fact]
        public void Grace_NeverHoldsAbandonedGround()
        {
            var t = ManagerTuning();
            var n = new SpatialNode { Id = "X", OwnerFactionTag = NeutralFaction.Tag, OwnedSinceUtc = new DateTime(2026, 1, 1) };
            Assert.False(NodeRaidGuard.InGrace(n, new DateTime(2026, 1, 1, 1, 0, 0), t));
        }

        [Fact]
        public void EveryChangeOfHands_StampsOwnedSince()
        {
            WorldModel w = TestSupport.World();
            FactionTuning t = ManagerTuning();
            SpatialNode seeded = w.SeedNodeAt("US", new Vec3(100, 0, 0));
            Assert.NotNull(seeded);
            Assert.Equal(w.UtcNow, seeded.OwnedSinceUtc);

            SpatialNode held = AddNode(w, "C1", "THEM", new Vec3(300, 0, 0));
            w.UtcNow = w.UtcNow.AddMinutes(5);
            Assert.Equal("THEM", w.CaptureNode("US", "C1"));
            Assert.Equal(w.UtcNow, held.OwnedSinceUtc);

            SpatialNode neutral = AddNode(w, "N1", NeutralFaction.Tag, new Vec3(500, 0, 0));
            w.UtcNow = w.UtcNow.AddMinutes(5);
            Assert.True(w.TryClaim("US", "N1", true));
            Assert.Equal(w.UtcNow, neutral.OwnedSinceUtc);
            Assert.True(NodeRaidGuard.InGrace(neutral, w.UtcNow, t));
        }

        // ---- the owner gap -----------------------------------------------------------------------

        [Fact]
        public void OwnerGap_HoldsEveryNodeOfAPlayerFaction_ForTwelveHoursAfterALandedAttack()
        {
            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            FactionTuning t = ManagerTuning();
            them.IsPlayerFaction = true;
            them.LastNodeAttackLandedUtc = w.UtcNow.AddHours(-11);
            GiveObjective(us, CampaignObjectiveKind.Terrorise, CampaignCause.Predation, w.UtcNow, false, "T1", "T2");

            var log = new List<string>();
            new FleetManager().Tick(new[] { us, them }, w, t, log);

            Assert.Empty(Attacks(us));
            Assert.Contains(log, l => l.Contains("NODE_RAID_HELD T1 owner=THEM why=owner_gap until="));

            them.LastNodeAttackLandedUtc = w.UtcNow.AddMinutes(-721);
            new FleetManager().Tick(new[] { us, them }, w, t, new List<string>());
            Assert.Single(Attacks(us));
        }

        [Fact]
        public void OwnerGap_HoldsConquer_ButNotRetaliation()
        {
            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            FactionTuning t = ManagerTuning();
            them.IsPlayerFaction = true;
            them.LastNodeAttackLandedUtc = w.UtcNow.AddHours(-1);
            w.Graph.Nodes["T1"].HoldStrength = 0.1;
            GiveObjective(us, CampaignObjectiveKind.SeizeRegion, CampaignCause.Predation, w.UtcNow, false, "T1");
            new FleetManager().Tick(new[] { us, them }, w, t, new List<string>());
            Assert.Empty(Attacks(us));

            FactionState us2, them2; Cat cat2;
            WorldModel w2 = World(out us2, out them2, out cat2);
            them2.IsPlayerFaction = true;
            them2.LastNodeAttackLandedUtc = w2.UtcNow.AddHours(-1);
            GiveObjective(us2, CampaignObjectiveKind.Terrorise, CampaignCause.Retaliation, w2.UtcNow, false, "T1");
            new FleetManager().Tick(new[] { us2, them2 }, w2, t, new List<string>());
            Assert.Equal(ActionKind.Retaliate, Assert.Single(Attacks(us2)).Kind);
        }

        [Fact]
        public void OwnerGap_DoesNotApplyToAnNpcOwner()
        {
            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            FactionTuning t = ManagerTuning();
            them.LastNodeAttackLandedUtc = w.UtcNow.AddHours(-1);   // never written for an NPC; ignored if it were
            GiveObjective(us, CampaignObjectiveKind.Terrorise, CampaignCause.Predation, w.UtcNow, false, "T1");

            new FleetManager().Tick(new[] { us, them }, w, t, new List<string>());

            Assert.Single(Attacks(us));
        }

        [Fact]
        public void OwnerGap_HoldsASecondAttacker_WhileAnotherAttackIsInFlightAtThatPlayer()
        {
            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            FactionTuning t = ManagerTuning();
            them.IsPlayerFaction = true;
            var other = new FactionState { Tag = "OTHR", RngSeed = 3 };
            other.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "OTHR", TargetTag = "THEM", TargetNodeId = "T2",
                DepartedUtc = w.UtcNow, EstimatedArrivalUtc = w.UtcNow.AddMinutes(10),
                FleetId = "OTHR-1", LastResolvedSegment = -1,
            });
            GiveObjective(us, CampaignObjectiveKind.Terrorise, CampaignCause.Predation, w.UtcNow, false, "T1");

            var log = new List<string>();
            new FleetManager().Tick(new[] { us, them, other }, w, t, log);

            Assert.Empty(Attacks(us));
            Assert.Contains(log, l => l.Contains("NODE_RAID_HELD T1 owner=THEM why=owner_in_flight"));
        }

        [Fact]
        public void RecordLanded_StampsOnlyAPlayerFaction_AndOnlyForRaidOrConquer()
        {
            var now = new DateTime(2026, 11, 30, 8, 0, 0, DateTimeKind.Utc);
            var player = new FactionState { Tag = "P", IsPlayerFaction = true };
            var npc = new FactionState { Tag = "N" };

            NodeRaidGuard.RecordLanded(player, ActionKind.Retaliate, now);
            Assert.Equal(default(DateTime), player.LastNodeAttackLandedUtc);
            NodeRaidGuard.RecordLanded(player, ActionKind.Raid, now);
            Assert.Equal(now, player.LastNodeAttackLandedUtc);
            NodeRaidGuard.RecordLanded(player, ActionKind.Conquer, now.AddHours(1));
            Assert.Equal(now.AddHours(1), player.LastNodeAttackLandedUtc);
            NodeRaidGuard.RecordLanded(npc, ActionKind.Raid, now);
            Assert.Equal(default(DateTime), npc.LastNodeAttackLandedUtc);
        }

        // ---- sizing --------------------------------------------------------------------------

        // The FAC-564 failure: a 24-Dps player node drew the attacker's whole posture roster. A
        // player's node now draws what its defence needs; an NPC's still draws the posture roster.
        [Fact]
        public void APlayerNode_DrawsASquadronSizedToItsDefence_NotThePostureRoster()
        {
            FactionState npcUs, npcThem; Cat npcCat;
            WorldModel npcWorld = World(out npcUs, out npcThem, out npcCat);
            FactionTuning t = ManagerTuning();
            npcUs.MilitaryPosture = 1.0;
            GiveObjective(npcUs, CampaignObjectiveKind.Terrorise, CampaignCause.Predation, npcWorld.UtcNow, false, "T1");
            new FleetManager().Tick(new[] { npcUs, npcThem }, npcWorld, t, new List<string>());
            int postureHulls = Assert.Single(Attacks(npcUs)).Squadron.Count;
            Assert.True(postureHulls > 1, "the control must draw more than one hull, or it tests nothing");

            FactionState us, them; Cat cat;
            WorldModel w = World(out us, out them, out cat);
            them.IsPlayerFaction = true;
            us.MilitaryPosture = 1.0;
            GiveObjective(us, CampaignObjectiveKind.Terrorise, CampaignCause.Predation, w.UtcNow, false, "T1");
            new FleetManager().Tick(new[] { us, them }, w, t, new List<string>());

            Assert.Single(Assert.Single(Attacks(us)).Squadron);
        }

        // ---- persistence -------------------------------------------------------------------------

        [Fact]
        public void Stamps_RoundTrip_AndAnUnstampedPlayerNodeGetsItsGraceOnLoad()
        {
            var graph = new SpatialGraph();
            SpatialNode stamped = graph.Add(new Vec3(0, 0, 0), 0.5, "S1");
            stamped.OwnerFactionTag = "PLYR";
            stamped.OwnedSinceUtc = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
            SpatialNode unstamped = graph.Add(new Vec3(50, 0, 0), 0.5, "S2");
            unstamped.OwnerFactionTag = "PLYR";
            var player = new FactionState { Tag = "PLYR", RngSeed = 1, IsPlayerFaction = true,
                LastNodeAttackLandedUtc = new DateTime(2026, 11, 30, 7, 10, 0, DateTimeKind.Utc) };

            var npcGraph = new SpatialGraph();
            SpatialNode npcNode = npcGraph.Add(new Vec3(0, 0, 0), 0.5, "N1");
            npcNode.OwnerFactionTag = "NPC";
            var npc = new FactionState { Tag = "NPC", RngSeed = 2 };

            string dir = Path.Combine(Path.GetTempPath(), "factions-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FactionStore(dir);
                store.SaveBrain(FactionStore.ToBrainDoc(player, graph.OwnedBy("PLYR"), FactionStore.DefaultLogCap));
                store.SaveBrain(FactionStore.ToBrainDoc(npc, npcGraph.OwnedBy("NPC"), FactionStore.DefaultLogCap));
                Assert.DoesNotContain("LastNodeAttackLandedUtc", File.ReadAllText(Directory.GetFiles(dir, "NPC*", SearchOption.AllDirectories).Single()));

                DateTime before = DateTime.UtcNow;
                var graph2 = new SpatialGraph();
                FactionState player2 = FactionStore.ApplyBrainDoc(store.LoadBrain("PLYR"), graph2);
                var npcGraph2 = new SpatialGraph();
                FactionStore.ApplyBrainDoc(store.LoadBrain("NPC"), npcGraph2);

                Assert.Equal(player.LastNodeAttackLandedUtc, player2.LastNodeAttackLandedUtc);
                Assert.Equal(stamped.OwnedSinceUtc, graph2.Nodes["S1"].OwnedSinceUtc);
                Assert.True(graph2.Nodes["S2"].OwnedSinceUtc >= before, "a pre-FAC-564 player node starts its grace on load");
                Assert.Equal(default(DateTime), npcGraph2.Nodes["N1"].OwnedSinceUtc);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
