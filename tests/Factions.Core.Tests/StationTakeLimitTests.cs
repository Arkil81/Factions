using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-685, operator rulings of 2026-12-16: NPCs together take no more of one player
    /// faction's stations in a rolling day than it took from NPCs, at least one; a station a player took
    /// from an NPC is open inside its grace to that NPC and its pact partners.</summary>
    public class StationTakeLimitTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private static FactionTuning Tuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.NpcCaptureWindowMinutes = 1440;
            t.NpcCaptureFloor = 1;
            t.NodeRaidGraceMinutes = 1440;
            t.NodeRaidOwnerGapMinutes = 0;
            t.ActiveWarWindowMinutes = 0;
            return t;
        }

        private static WorldModel World(FactionTuning t)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.UtcNow = T0;
            return w;
        }

        private static SpatialNode Node(WorldModel w, string id, string owner, double x = 0)
        {
            SpatialNode n = w.Graph.Add(new Vec3(x, 0, 0), 0.6, id);
            n.OwnerFactionTag = owner; n.HoldStrength = 0.9; n.Radius = 40;
            return n;
        }

        private static FactionState Npc(string tag) { return new FactionState { Tag = tag, RngSeed = 1 }; }
        private static FactionState Player(string tag) { return new FactionState { Tag = tag, IsPlayerFaction = true, RngSeed = 2 }; }

        [Fact]
        public void APlayerThatTookNothing_LosesAtMostOneStationADay()
        {
            FactionTuning t = Tuning();
            WorldModel w = World(t);
            FactionState fctm = Npc("FCTM"), nbs = Player("NBS");
            var states = new[] { fctm, nbs };
            Node(w, "P1", "NBS"); Node(w, "P2", "NBS", 100);

            Assert.True(StationTakeLimit.MayTake(w, states, fctm, nbs, 0, t));
            Assert.NotNull(w.CaptureNode("FCTM", "P1"));
            Assert.False(StationTakeLimit.MayTake(w, states, fctm, nbs, 0, t));
            Assert.Single(nbs.StationTakes);
            Assert.False(nbs.StationTakes[0].ByPlayer);

            // A day later the take has aged out.
            w.UtcNow = T0.AddHours(25);
            Assert.True(StationTakeLimit.MayTake(w, states, fctm, nbs, 0, t));
        }

        // FAC-696: the loser of a node knows it lost it, and to whom, whatever its sensors reach.
        [Fact]
        public void AFactionThatLostANode_KnowsWhoHoldsItNow()
        {
            FactionTuning t = Tuning();
            WorldModel w = World(t);
            FactionState sprt = Npc("SPRT"), nbs = Player("NBS");
            var states = new[] { sprt, nbs };
            Node(w, "S0", "SPRT", 5000).ShipStock["Fighter"] = 3;
            w.PrefabCatalogue = new ArmedYard.ArmedCatalogue().Add("Fighter", 1000, "Small");
            w.CaptureNode("NBS", "S0");
            StationTakeLimit.Absorb(w, states, t);
            KnownNode seen;
            Assert.True(sprt.Knowledge.TryGetSnapshot("S0", w.UtcNow, t.DiscoveryHorizon, out seen));
            Assert.Equal("NBS", seen.OwnerTag);
            // And what it had parked there, now the taker's: its own ships, known at Armament.
            double dps;
            Assert.True(KnowledgeView.TryKnownDefenceDps("SPRT", new List<FactionKnowledge> { sprt.Knowledge },
                w.Graph.Nodes["S0"], w.UtcNow, t, out dps));
            Assert.Equal(CombatStrength.OfNodeDefence(w.Graph.Nodes["S0"], w.PrefabCatalogue, t), dps, 0);
            Assert.True(dps >= 3000);
        }

        [Fact]
        public void ThePlayersCapturesFromNpcs_RaiseTheLimit_AndOpenThoseNodesToTheirLoserAndItsPartners()
        {
            FactionTuning t = Tuning();
            WorldModel w = World(t);
            FactionState sprt = Npc("SPRT"), igsl = Npc("IGSL"), fctm = Npc("FCTM"), nbs = Player("NBS");
            sprt.PactWith.Add("IGSL"); igsl.PactWith.Add("SPRT");
            var states = new[] { sprt, igsl, fctm, nbs };
            for (int i = 0; i < 3; i++) Node(w, "S" + i, "SPRT", i * 100);
            Node(w, "P1", "NBS", 1000);
            SpatialNode founded = Node(w, "P2", "NBS", 1100);
            founded.OwnedSinceUtc = T0;
            for (int i = 0; i < 3; i++) w.CaptureNode("NBS", "S" + i);
            StationTakeLimit.Absorb(w, states, t);

            Assert.Equal(3, StationTakeLimit.Allowance(nbs, T0, t));
            SpatialNode taken = w.Graph.Nodes["S0"];
            Assert.Equal("SPRT", taken.RetakeBy);
            Assert.True(NodeRaidGuard.InGrace(taken, T0, t));
            Assert.False(NodeRaidGuard.GraceHolds(sprt, taken, T0, t));   // the loser
            Assert.False(NodeRaidGuard.GraceHolds(igsl, taken, T0, t));   // its pact partner
            Assert.True(NodeRaidGuard.GraceHolds(fctm, taken, T0, t));    // anyone else
            Assert.Null(NodeRaidGuard.Refusal(sprt, taken, ActionKind.Conquer, states, T0, t));
            Assert.Equal("grace", NodeRaidGuard.Refusal(fctm, taken, ActionKind.Conquer, states, T0, t));
            // A node the player founded keeps its whole grace, against the loser too.
            Assert.Equal("grace", NodeRaidGuard.Refusal(sprt, founded, ActionKind.Conquer, states, T0, t));

            // Retaking counts: three retakes spend the limit.
            for (int i = 0; i < 3; i++)
            {
                Assert.True(StationTakeLimit.MayTake(w, states, sprt, nbs, 0, t));
                w.CaptureNode("SPRT", "S" + i);
            }
            Assert.False(StationTakeLimit.MayTake(w, states, sprt, nbs, 0, t));
            Assert.Null(w.Graph.Nodes["S0"].RetakeBy);
        }

        [Fact]
        public void ConquestsInFlight_AreRefusedAtDispatchOnceTheyWouldReachTheLimit_RaidsAreNot()
        {
            FactionTuning t = Tuning();
            WorldModel w = World(t);
            FactionState fctm = Npc("FCTM"), sprt = Npc("SPRT"), nbs = Player("NBS");
            var states = new[] { fctm, sprt, nbs };
            SpatialNode n = Node(w, "P1", "NBS");
            Assert.Null(NodeRaidGuard.Refusal(fctm, n, ActionKind.Conquer, states, T0, t));
            sprt.PendingFleets.Add(new PendingFleetAction
            {
                ActorTag = "SPRT", FleetId = "c1", Kind = ActionKind.Conquer, TargetTag = "NBS", TargetNodeId = "P1",
            });
            Assert.Equal("capture_limit", NodeRaidGuard.Refusal(fctm, n, ActionKind.Conquer, states, T0, t));
            Assert.Null(NodeRaidGuard.Refusal(fctm, n, ActionKind.Raid, states, T0, t));
        }

        /// <summary>Two conquests in flight together: the second is checked after the first capture is on
        /// the ledger, strips the node as a raid would, and does not take it.</summary>
        [Fact]
        public void ACaptureWithTheLimitSpent_StripsTheNodeButDoesNotTakeIt()
        {
            FactionTuning t = Tuning();
            t.ConquerHoldCeiling = 0.15;
            WorldModel w = World(t);
            FactionState fctm = Npc("FCTM"), nbs = Player("NBS");
            var states = new[] { fctm, nbs };
            SpatialNode a = Node(w, "P1", "NBS"), b = Node(w, "P2", "NBS", 100);
            a.HoldStrength = 0.1; b.HoldStrength = 0.1;

            bool first = StationTakeLimit.MayTake(w, states, fctm, nbs, 0, t);
            w.Conquer("FCTM", "P1", 1.0, first);
            bool second = StationTakeLimit.MayTake(w, states, fctm, nbs, 0, t);
            w.Conquer("FCTM", "P2", 1.0, second);

            Assert.True(first);
            Assert.False(second);
            Assert.Equal("FCTM", a.OwnerFactionTag);
            Assert.Equal("NBS", b.OwnerFactionTag);
            Assert.True(b.HoldStrength <= t.ConquerHoldCeiling);
        }

        [Fact]
        public void AStationDestroyedUnderAttack_Counts_AndWithTheLimitSpentItStaysWithItsOwner()
        {
            FactionTuning t = Tuning();
            t.HoldZeroGraceSeconds = 0;
            WorldModel w = World(t);
            FactionState fctm = Npc("FCTM"), nbs = Player("NBS");
            var states = new[] { fctm, nbs };
            SpatialNode a = Node(w, "P1", "NBS"), b = Node(w, "P2", "NBS", 100);
            foreach (SpatialNode n in new[] { a, b })
            {
                n.HoldStrength = 0.0; n.LastReinforcedUtc = DateTime.MinValue;
                n.ContestedUntilUtc = T0.AddHours(1); n.ContestedByTag = "FCTM";
            }
            w.DecayInfluence(0.01, 0.01, states, 60);
            StationTakeLimit.Absorb(w, states, t);

            int lost = (a.OwnerFactionTag == NeutralFaction.Tag ? 1 : 0) + (b.OwnerFactionTag == NeutralFaction.Tag ? 1 : 0);
            Assert.Equal(1, lost);
            Assert.Single(nbs.StationTakes);
            SpatialNode kept = a.OwnerFactionTag == "NBS" ? a : b;
            Assert.Equal(t.NpcCaptureHeldHold, kept.HoldStrength, 6);
            Assert.Single(w.DrainCaptureHeld());
        }

        /// <summary>Review, 2026-12-17: a held station decays back to zero every pass while the attack
        /// stands; it is reported once per contest, and again only in a new one.</summary>
        [Fact]
        public void AHeldStation_IsReportedOncePerContest()
        {
            FactionTuning t = Tuning();
            t.HoldZeroGraceSeconds = 0;
            WorldModel w = World(t);
            FactionState fctm = Npc("FCTM"), nbs = Player("NBS");
            var states = new[] { fctm, nbs };
            nbs.StationTakes.Add(new StationTake { Utc = T0, NodeId = "OLD", OtherTag = "FCTM" });   // limit spent
            SpatialNode a = Node(w, "P1", "NBS");
            a.LastReinforcedUtc = DateTime.MinValue;
            a.ContestedUntilUtc = T0.AddHours(1); a.ContestedByTag = "FCTM";

            int held = 0;
            for (int i = 0; i < 5; i++)
            {
                w.UtcNow = T0.AddMinutes(i);
                a.HoldStrength = 0;
                w.DecayInfluence(0.01, 0.01, states, 60);
                held += w.DrainCaptureHeld().Count;
            }
            Assert.Equal(1, held);
            Assert.Equal("NBS", a.OwnerFactionTag);

            w.UtcNow = T0.AddHours(2);                    // the contest lapsed
            w.DecayInfluence(0.01, 0.01, states, 60);
            a.ContestedUntilUtc = T0.AddHours(3);         // a new one
            a.HoldStrength = 0;
            w.DecayInfluence(0.01, 0.01, states, 60);
            Assert.Single(w.DrainCaptureHeld());
        }

        /// <summary>Review, 2026-12-17: a destruction is on the player's ledger when the decay pass that did it
        /// returns, so a save before the next fleet pass keeps it.</summary>
        [Fact]
        public void ADestruction_IsOnTheLedgerBeforeTheNextFleetPass()
        {
            FactionTuning t = Tuning();
            t.HoldZeroGraceSeconds = 0;
            WorldModel w = World(t);
            FactionState fctm = Npc("FCTM"), nbs = Player("NBS");
            SpatialNode a = Node(w, "P1", "NBS");
            a.HoldStrength = 0.0; a.LastReinforcedUtc = DateTime.MinValue;
            a.ContestedUntilUtc = T0.AddHours(1); a.ContestedByTag = "FCTM";

            w.DecayInfluence(0.01, 0.01, new[] { fctm, nbs }, 60);

            Assert.Equal(NeutralFaction.Tag, a.OwnerFactionTag);
            Assert.Empty(w.PendingCaptures);
            Assert.Single(nbs.StationTakes);
            Assert.False(nbs.StationTakes[0].ByPlayer);
        }

        [Fact]
        public void ADefectionOrAnAbandonment_IsNotATake()
        {
            FactionTuning t = Tuning();
            WorldModel w = World(t);
            FactionState fctm = Npc("FCTM"), nbs = Player("NBS");
            var states = new[] { fctm, nbs };
            Node(w, "P1", "NBS");
            Node(w, "P2", "NBS", 100);
            w.CaptureNode("FCTM", "P1", false);
            w.Withdraw(nbs, "P2");
            StationTakeLimit.Absorb(w, states, t);
            Assert.Empty(nbs.StationTakes);
            Assert.True(StationTakeLimit.MayTake(w, states, fctm, nbs, 0, t));
        }

        [Fact]
        public void TheLedgerAndTheRetakeMark_SurviveARestart()
        {
            FactionTuning t = Tuning();
            WorldModel w = World(t);
            FactionState sprt = Npc("SPRT"), nbs = Player("NBS");
            Node(w, "S1", "SPRT");
            w.CaptureNode("NBS", "S1");
            StationTakeLimit.Absorb(w, new[] { sprt, nbs }, t);

            SpatialNode[] owned = w.Graph.Nodes.Values.Where(n => n.OwnerFactionTag == "NBS").ToArray();
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(nbs, owned, 10));
            var graph = new SpatialGraph();
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), graph);

            Assert.Single(back.StationTakes);
            Assert.True(back.StationTakes[0].ByPlayer);
            Assert.Equal("SPRT", back.StationTakes[0].OtherTag);
            Assert.Equal("SPRT", graph.Nodes["S1"].RetakeBy);
            Assert.DoesNotContain("StationTakes", JsonConvert.SerializeObject(FactionStore.ToBrainDoc(Npc("X"), new SpatialNode[0], 10)));
        }
    }
}
