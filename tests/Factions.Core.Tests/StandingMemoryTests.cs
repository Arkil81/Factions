using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Standings follow conduct that continues. The conduct ledger fades toward 0; a pair that is fighting
    /// earns no warmth from trade or gifts; a gift is aimed by the recipient's view of the giver; a pact
    /// between NPCs ends when either holds the other below neutral.
    /// </summary>
    public class StandingMemoryTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static Personality Persona(double aggr = 0.1)
        {
            var p = new Personality { Temperature = 0.01, Traits = new Traits { Aggression = aggr } };
            for (int i = 0; i < DriveVector.Count; i++) p.Weights[(Drive)i] = 1.0;
            p.Weights[Drive.Security] = 2.0;
            return p;
        }

        // ---- the ledger fades ----------------------------------------------------------------

        [Fact]
        public void TheLedger_IsAtATwentiethAfterTheMemory_AndTheFirstPassOnlyStartsTheClock()
        {
            FactionTuning t = TestSupport.Tuning();
            Assert.Equal(7.0, t.ConductMemoryDays);
            var s = new FactionState { Tag = "A" };
            s.EarnedRelations["B"] = 1.0;
            s.EarnedRelations["C"] = -0.5;

            Diplomacy.FadeConduct(s, T0, t);
            Assert.Equal(1.0, s.EarnedRelations["B"]);
            Assert.Equal(T0, s.ConductFadedUtc);

            Diplomacy.FadeConduct(s, T0.AddDays(7), t);
            Assert.Equal(0.05, s.EarnedRelations["B"], 9);
            Assert.Equal(-0.025, s.EarnedRelations["C"], 9);
            Assert.Equal(T0.AddDays(7), s.ConductFadedUtc);
        }

        [Fact]
        public void TheFade_IsTheSameInOneStepOrInEveryPass()
        {
            FactionTuning t = TestSupport.Tuning();
            var once = new FactionState { Tag = "A" };
            var often = new FactionState { Tag = "A" };
            once.EarnedRelations["B"] = 0.8;
            often.EarnedRelations["B"] = 0.8;
            Diplomacy.FadeConduct(once, T0, t);
            Diplomacy.FadeConduct(often, T0, t);

            DateTime end = T0.AddDays(3);
            Diplomacy.FadeConduct(once, end, t);
            int passes = 0;
            for (DateTime now = T0.AddSeconds(30); now <= end; now = now.AddSeconds(30)) { Diplomacy.FadeConduct(often, now, t); passes++; }

            Assert.Equal(3 * 24 * 120, passes);
            Assert.True(once.EarnedRelations["B"] < 0.8 * 0.5, "three days is past the half-life");
            Assert.Equal(once.EarnedRelations["B"], often.EarnedRelations["B"], 9);
        }

        [Fact]
        public void AFadedEntry_IsKept_SoItStillReadsAsARecordAndNotAsTheStanding()
        {
            FactionTuning t = TestSupport.Tuning();
            var s = new FactionState { Tag = "A" };
            s.Relations["B"] = 0.4;
            s.EarnedRelations["B"] = 0.00001;
            Diplomacy.FadeConduct(s, T0, t);
            Diplomacy.FadeConduct(s, T0.AddDays(30), t);

            Assert.True(s.EarnedRelations.ContainsKey("B"));
            Assert.Equal(0.0, s.EarnedRelations["B"]);
            Assert.Equal(0.0, s.EarnedRelationTo("B"));
        }

        [Fact]
        public void WithTheMemoryOff_NothingFades_AndTheClockStillRuns()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ConductMemoryDays = 0;
            var s = new FactionState { Tag = "A" };
            s.EarnedRelations["B"] = 1.0;
            Diplomacy.FadeConduct(s, T0, t);
            Diplomacy.FadeConduct(s, T0.AddDays(30), t);
            Assert.Equal(1.0, s.EarnedRelations["B"]);
            Assert.Equal(T0.AddDays(30), s.ConductFadedUtc);

            // Switched on later, it fades from then, not for the time it was off.
            t.ConductMemoryDays = 7;
            Diplomacy.FadeConduct(s, T0.AddDays(30).AddSeconds(30), t);
            Assert.True(s.EarnedRelations["B"] > 0.999);
        }

        [Fact]
        public void Drift_FadesTheLedgerAndPostsTheStandings_ForALeaderHeldStanceToo()
        {
            FactionTuning t = TestSupport.Tuning();
            foreach (bool player in new[] { false, true })
            {
                var w = new FakeWorld { UtcNow = T0 };
                var s = new FactionState { Tag = "A", IsPlayerFaction = player };
                s.Relations["B"] = 0.3;
                s.EarnedRelations["B"] = 1.0;
                double none;
                Assert.False(w.Standings.TryGet("A", "B", out none));

                Diplomacy.Drift(s, Persona(), w, t);
                w.UtcNow = T0.AddDays(7);
                Diplomacy.Drift(s, Persona(), w, t);

                Assert.Equal(0.05, s.EarnedRelations["B"], 9);
                double posted;
                Assert.True(w.Standings.TryGet("A", "B", out posted));
                Assert.Equal(s.RelationTo("B"), posted);
                Assert.True(w.Standings.TryGet("A", "NOBODY", out posted));
                Assert.Equal(0.0, posted);
            }
        }

        [Fact]
        public void TheFadeClock_SurvivesTheBrainFile_AndIsOmittedUntilItStarts()
        {
            var s = new FactionState { Tag = "A" };
            Assert.Null(FactionStore.ToBrainDoc(s, Enumerable.Empty<SpatialNode>(), 0).ConductFadedUtc);

            s.ConductFadedUtc = T0;
            BrainDoc doc = FactionStore.ToBrainDoc(s, Enumerable.Empty<SpatialNode>(), 0);
            Assert.Equal(T0, doc.ConductFadedUtc);
            Assert.Equal(T0, FactionStore.ApplyBrainDoc(doc, new SpatialGraph()).ConductFadedUtc);
        }

        // ---- a war is not forgotten while it is fought ----------------------------------------

        /// <summary>A at A1 and B at B1, far enough apart that the border adds nothing but a merchant's calm.</summary>
        private static WorldModel Apart()
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            SpatialNode a = w.Graph.Add(new Vec3(0, 0, 0), 0.5, "A1"); a.OwnerFactionTag = "A"; a.HoldStrength = 0.8; a.Radius = 30;
            SpatialNode b = w.Graph.Add(new Vec3(5000, 0, 0), 0.5, "B1"); b.OwnerFactionTag = "B"; b.HoldStrength = 0.8; b.Radius = 30;
            return w;
        }

        [Fact]
        public void AHostileStanding_IsNotEasedBackOverTheWarLine_WhileBlowsAreFresh_AndIsOnceTheyStop()
        {
            FactionTuning t = TestSupport.Tuning();
            double line = t.HostileRelationThreshold;
            double rest = line - Math.Abs(t.RaidRelationHit);
            foreach (bool fighting in new[] { true, false })
            {
                WorldModel w = Apart();
                var a = new FactionState { Tag = "A" };
                a.Relations["B"] = line - 0.02;          // just under the line
                a.EarnedRelations["B"] = line - 0.02;
                if (fighting) Diplomacy.HitFatigue(a, "B", t, T0);
                Personality p = Persona();

                // A day of passes: the ledger alone fades well over the line.
                for (int i = 0; i < 24 * 120; i++) { w.UtcNow = w.UtcNow.AddSeconds(30); Diplomacy.Drift(a, p, w, t); }
                Assert.True(a.EarnedRelations["B"] > line + 0.05, "the ledger must have faded over the line for the hold to be what decides");
                if (fighting) Assert.Equal(rest, a.RelationTo("B"), 3);
                else Assert.True(a.RelationTo("B") > line, "with no blows the standing follows the ledger over the line");

                if (!fighting) continue;
                // Past the window with no further blow, it is released.
                w.UtcNow = T0.AddSeconds(t.TradeWarmthLossWindowSeconds + 60);
                for (int i = 0; i < 200; i++) { w.UtcNow = w.UtcNow.AddSeconds(30); Diplomacy.Drift(a, p, w, t); }
                Assert.True(a.RelationTo("B") > line + 0.1, "released once the blows have stopped for the window");
            }
        }

        [Fact]
        public void AWarAPlayerLeaderDeclared_IsHeldWithNoFighting_UntilTheLeadersStanceLeavesWar()
        {
            FactionTuning t = TestSupport.Tuning();
            double line = t.HostileRelationThreshold;
            WorldModel w = Apart();
            SpatialNode e = w.Graph.Add(new Vec3(0, 5000, 0), 0.5, "E1"); e.OwnerFactionTag = "EXP"; e.HoldStrength = 0.8; e.Radius = 30;
            var npc = new FactionState { Tag = "A" };
            var player = new FactionState { Tag = "EXP", IsPlayerFaction = true };
            var states = new[] { npc, player };
            Personality p = Persona();
            Assert.True(PlayerDiplomacy.DeclareWar(player, npc, t, T0).Done);
            Assert.True(npc.RelationTo("EXP") < line);

            // Thirty days, no blow after the declaration: far past the window and the memory.
            for (int i = 0; i < 30 * 24; i++)
            {
                w.UtcNow = w.UtcNow.AddHours(1);
                Diplomacy.PostStandings(states, w);
                foreach (FactionState s in states) Diplomacy.Drift(s, p, w, t);
                Assert.True(npc.RelationTo("EXP") < line, "held at hour " + i);
            }
            Assert.True(Math.Abs(npc.EarnedRelations["EXP"]) < 0.01, "the declaration itself has faded; the stance is what holds");

            // The leader's stance leaves war (what a concluded truce does to it): the hold goes with it.
            player.Relations["A"] = t.TruceRelation;
            w.UtcNow = w.UtcNow.AddHours(1);
            Diplomacy.PostStandings(states, w);
            for (int i = 0; i < 100; i++) { w.UtcNow = w.UtcNow.AddSeconds(30); foreach (FactionState s in states) Diplomacy.Drift(s, p, w, t); }
            Assert.True(npc.RelationTo("EXP") > line, "released: " + npc.RelationTo("EXP"));
        }

        // ---- a pair that is fighting earns no warmth ------------------------------------------

        [Fact]
        public void APairThatExchangedBlows_EarnsNoTradeWarmth_UntilTheWindowHasPassed()
        {
            FactionTuning t = TestSupport.Tuning();
            Assert.True(t.TradeWarmthLossWindowSeconds > 3600, "the test needs a window longer than an hour");
            var a = new FactionState { Tag = "A" };
            Diplomacy.HitFatigue(a, "B", t, T0);        // the stamp every incident leaves on both sides
            Assert.Empty(a.LastShipLossUtc);

            var lines = new List<string>();
            Assert.False(Diplomacy.LiftFromTrade(a, "B", t.TradeRelationBoost, T0.AddHours(1), t, lines.Add));
            Assert.Equal(0.0, a.EarnedLedgerTo("B"));
            Assert.Equal("TRADE_WARMTH_HELD A partner=B blow_ago_s=3600 window_s="
                         + ((long)t.TradeWarmthLossWindowSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
                         Assert.Single(lines));

            DateTime after = T0.AddSeconds(t.TradeWarmthLossWindowSeconds + 1);
            Assert.True(Diplomacy.LiftFromTrade(a, "B", t.TradeRelationBoost, after, t, lines.Add));
            Assert.Equal(t.TradeRelationBoost, a.EarnedLedgerTo("B"), 12);
            Assert.Single(lines);
        }

        [Fact]
        public void AGift_LiftsNothing_WhileTheRecipientIsBeingFought_AndLiftsAfter()
        {
            FactionTuning t = TestSupport.Tuning();
            var r = new FactionState { Tag = "R" };
            Diplomacy.HitFatigue(r, "S", t, T0);

            Assert.False(Diplomacy.GiftRelation(r, "S", t, T0.AddHours(1)));
            Assert.Equal(0.0, r.RelationTo("S"));

            Assert.True(Diplomacy.GiftRelation(r, "S", t, T0.AddSeconds(t.TradeWarmthLossWindowSeconds + 1)));
            Assert.Equal(t.GiftRelationBoost, r.RelationTo("S"), 12);
        }

        [Fact]
        public void APlayerGift_IsRefusedBeforeMoneyMoves_WhileTheFightingIsRecent()
        {
            FactionTuning t = TestSupport.Tuning();
            Assert.True(t.GiftCost > 0, "the refusal is only meaningful with a positive gift cost");
            WorldModel w = TestSupport.World();
            var npc = new FactionState { Tag = "A", PersonalityId = "settler" };
            var player = new FactionState { Tag = "EXP", IsPlayerFaction = true };
            w.SetTreasury("EXP", t.GiftCost * 3);
            Diplomacy.HitFatigue(npc, "EXP", t, T0);

            LeaderActResult refused = PlayerDiplomacy.Gift(player, npc, w, t, T0.AddHours(1));
            Assert.False(refused.Done);
            Assert.Contains("Nothing was paid", refused.Response);
            Assert.Equal(t.GiftCost * 3, w.GetTreasury("EXP"));
            Assert.Equal(0.0, npc.RelationTo("EXP"));

            // The same gift once the window has passed is taken: the refusal was the fighting, not the fixture.
            LeaderActResult taken = PlayerDiplomacy.Gift(player, npc, w, t, T0.AddSeconds(t.TradeWarmthLossWindowSeconds + 1));
            Assert.True(taken.Done);
            Assert.Equal(t.GiftCost * 2, w.GetTreasury("EXP"));
        }

        // ---- a gift is aimed by the recipient's view -------------------------------------------

        /// <summary>A holds B at <paramref name="ours"/>; B's posted view of A is <paramref name="theirs"/>
        /// (null: nothing posted). Returns whether A's brain nominates a gift to B.</summary>
        private static bool GiftNominated(double ours, double? theirs, Action<FactionState, FakeWorld, FactionTuning> arrange = null)
        {
            var brain = new FactionBrain();
            FactionTuning t = TestSupport.Tuning();
            var w = new FakeWorld { Treasury = 500_000 };
            ((ZeroField)w.Influence).OverrideSample = 0.1;
            SpatialNode a1 = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "A1"); a1.OwnerFactionTag = "A"; a1.HoldStrength = 0.9; a1.Radius = 40;
            SpatialNode b1 = w.Graph.Add(new Vec3(10, 0, 0), 0.6, "B1"); b1.OwnerFactionTag = "B"; b1.HoldStrength = 0.9; b1.Radius = 40;

            var s = new FactionState { Tag = "A", RngSeed = 1 };
            s.Relations["B"] = ours;
            if (theirs.HasValue)
            {
                var b = new FactionState { Tag = "B" };
                b.Relations["A"] = theirs.Value;
                w.Standings.Post(b);
            }
            if (arrange != null) arrange(s, w, t);

            Decision d = brain.Think(TestSupport.KnowingAll(s, w), Persona(), w, new DetRandom(), t);
            return d.Scored.Any(c => c.Intent.Kind == ActionKind.Gift && c.Intent.TargetFactionTag == "B");
        }

        private sealed class DetRandom : IRandom { public double NextDouble() { return 0.01; } }

        [Fact]
        public void AGift_GoesToAFactionThatResentsUs_AndNotToOneThatDoesNot_WhateverWeThinkOfIt()
        {
            // The same giver, the same view of its own: only the recipient's view differs.
            Assert.True(GiftNominated(ours: -0.2, theirs: -0.2));
            Assert.False(GiftNominated(ours: -0.2, theirs: 1.0));
            Assert.False(GiftNominated(ours: -0.2, theirs: -0.04));
        }

        [Fact]
        public void NoGift_ToAFactionAtWarWithUs_OrOneWeAreFighting_OrOneWhoseViewIsNotPosted()
        {
            Assert.True(GiftNominated(-0.2, -0.2));     // the control every refusal below is read against
            Assert.False(GiftNominated(-0.2, TestSupport.Tuning().HostileRelationThreshold - 0.01));
            Assert.False(GiftNominated(-0.2, null));
            Assert.False(GiftNominated(-0.2, -0.2, (s, w, t) => Diplomacy.HitFatigue(s, "B", t, w.UtcNow.AddHours(-1))));
            // Fighting older than the window no longer holds it back.
            Assert.True(GiftNominated(-0.2, -0.2,
                (s, w, t) => Diplomacy.HitFatigue(s, "B", t, w.UtcNow.AddSeconds(-t.TradeWarmthLossWindowSeconds - 1))));
        }

        // ---- a pact ends with the standing ------------------------------------------------------

        private static void Pact(FactionState a, FactionState b) { a.PactWith.Add(b.Tag); b.PactWith.Add(a.Tag); }

        [Fact]
        public void APact_Lapses_WhenEitherNpcHoldsTheOtherBelowNeutral_AndNotBefore()
        {
            FactionTuning t = TestSupport.Tuning();
            WorldModel w = TestSupport.World();
            var a = new FactionState { Tag = "A" };
            var b = new FactionState { Tag = "B" };
            Pact(a, b);
            a.Relations["B"] = 0.0;
            b.Relations["A"] = 0.5;
            var lines = new List<string>();

            Diplomacy.ProcessProposals(new[] { a, b }, w, t, log: lines.Add);
            Assert.Contains("B", a.PactWith);
            Assert.Contains("A", b.PactWith);
            Assert.Empty(lines);

            a.Relations["B"] = -0.01;
            Diplomacy.ProcessProposals(new[] { a, b }, w, t, log: lines.Add);
            Assert.Empty(a.PactWith);
            Assert.Empty(b.PactWith);
            Assert.Equal("PACT_LAPSED A partner=B standing=-0.010", Assert.Single(lines));
        }

        [Fact]
        public void APactWithAPlayerFaction_LapsesOnTheNpcsStanding_AndNotOnThePlayersStance()
        {
            FactionTuning t = TestSupport.Tuning();
            WorldModel w = TestSupport.World();
            var npc = new FactionState { Tag = "A" };
            var player = new FactionState { Tag = "EXP", IsPlayerFaction = true };
            Pact(npc, player);
            npc.Relations["EXP"] = 0.0;
            player.Relations["A"] = -0.2;
            var lines = new List<string>();
            var told = new List<string>();

            // The player's own stance is its leader's: below neutral, it ends nothing here.
            Diplomacy.ProcessProposals(new[] { npc, player }, w, t, log: lines.Add, onPactLapsed: (a, b, why) => told.Add(a + ">" + b + ":" + why));
            Assert.Contains("EXP", npc.PactWith);
            Assert.Contains("A", player.PactWith);
            Assert.Empty(lines);
            Assert.Empty(told);

            npc.Relations["EXP"] = -0.01;
            Diplomacy.ProcessProposals(new[] { npc, player }, w, t, log: lines.Add, onPactLapsed: (a, b, why) => told.Add(a + ">" + b + ":" + why));
            Assert.Empty(npc.PactWith);
            Assert.Empty(player.PactWith);
            Assert.Equal("PACT_LAPSED A partner=EXP standing=-0.010", Assert.Single(lines));
            Assert.Equal("A>EXP:Standing", Assert.Single(told));
        }

        [Fact]
        public void APact_EndsWhenEitherSideIsDormant_NamingTheDormantSide_WhateverTheStanding()
        {
            FactionTuning t = TestSupport.Tuning();
            WorldModel w = TestSupport.World();
            foreach (bool dormantFirst in new[] { true, false })
            {
                var a = new FactionState { Tag = "A", DormantUntilUtc = DateTime.MaxValue };
                var b = new FactionState { Tag = "B" };
                Pact(a, b);
                a.Relations["B"] = 0.8;
                b.Relations["A"] = 0.8;
                var lines = new List<string>();
                var told = new List<string>();

                Diplomacy.ProcessProposals(dormantFirst ? new[] { a, b } : new[] { b, a }, w, t,
                    log: lines.Add, onPactLapsed: (x, y, why) => told.Add(x + ">" + y + ":" + why));

                Assert.Empty(a.PactWith);
                Assert.Empty(b.PactWith);
                Assert.Equal("PACT_LAPSED A partner=B cause=dormant", Assert.Single(lines));
                Assert.Equal("A>B:Dormant", Assert.Single(told));
            }
        }

        [Fact]
        public void APact_EndsInAQuietPeriod_AndHoldsOnceItIsOver()
        {
            FactionTuning t = TestSupport.Tuning();
            WorldModel w = TestSupport.World();
            var a = new FactionState { Tag = "A", DormantUntilUtc = w.UtcNow.AddHours(-1) };
            var b = new FactionState { Tag = "B" };
            Pact(a, b);
            a.Relations["B"] = 0.8;
            b.Relations["A"] = 0.8;
            var lines = new List<string>();

            Diplomacy.ProcessProposals(new[] { a, b }, w, t, log: lines.Add);
            Assert.Contains("B", a.PactWith);
            Assert.Contains("A", b.PactWith);
            Assert.Empty(lines);

            a.DormantUntilUtc = w.UtcNow.AddHours(1);
            Diplomacy.ProcessProposals(new[] { a, b }, w, t, log: lines.Add);
            Assert.Empty(a.PactWith);
            Assert.Empty(b.PactWith);
            Assert.Equal("PACT_LAPSED A partner=B cause=dormant", Assert.Single(lines));
        }

        [Fact]
        public void APlayerFactionsPactWithADormantNpc_Ends_EvenHeldOnThePlayersSideOnly()
        {
            FactionTuning t = TestSupport.Tuning();
            WorldModel w = TestSupport.World();
            var npc = new FactionState { Tag = "A", DormantUntilUtc = DateTime.MaxValue };
            var player = new FactionState { Tag = "EXP", IsPlayerFaction = true };
            player.PactWith.Add("A");
            npc.Relations["EXP"] = 0.8;
            var lines = new List<string>();
            var told = new List<string>();

            Diplomacy.ProcessProposals(new[] { npc, player }, w, t, log: lines.Add, onPactLapsed: (a, b, why) => told.Add(a + ">" + b + ":" + why));

            Assert.Empty(player.PactWith);
            Assert.Equal("PACT_LAPSED A partner=EXP cause=dormant", Assert.Single(lines));
            Assert.Equal("A>EXP:Dormant", Assert.Single(told));
        }

        [Fact]
        public void APartnerWithNoStateInTheRoster_KeepsThePact()
        {
            FactionTuning t = TestSupport.Tuning();
            WorldModel w = TestSupport.World();
            var a = new FactionState { Tag = "A" };
            a.PactWith.Add("B");
            a.Relations["B"] = -0.5;
            var lines = new List<string>();

            Diplomacy.ProcessProposals(new[] { a }, w, t, log: lines.Add);

            Assert.Contains("B", a.PactWith);
            Assert.Empty(lines);
        }

        [Fact]
        public void EndPactsOf_EndsEveryPactTheFactionIsIn_OnBothSides_AndLeavesTheOthers()
        {
            DateTime now = TestSupport.World().UtcNow;
            var gone = new FactionState { Tag = "G" };
            var a = new FactionState { Tag = "A" };
            var heldOneSided = new FactionState { Tag = "B" };
            var c = new FactionState { Tag = "C" };
            var player = new FactionState { Tag = "EXP", IsPlayerFaction = true };
            Pact(gone, a);
            heldOneSided.PactWith.Add("G");
            Pact(gone, player);
            Pact(a, c);
            Diplomacy.Propose(a, "G", new[] { new DiplomacyTerm { Verb = DiplomacyVerb.Truce } }, now);
            var lines = new List<string>();
            var told = new List<string>();

            int ended = Diplomacy.EndPactsOf(gone, new[] { gone, a, heldOneSided, c, player }, lines.Add,
                                             (x, y, why) => told.Add(x + ">" + y + ":" + why));

            Assert.Equal(3, ended);
            Assert.Empty(gone.PactWith);
            Assert.Empty(heldOneSided.PactWith);
            Assert.Empty(player.PactWith);
            Assert.Equal(new[] { "C" }, a.PactWith);
            Assert.Equal(new[] { "A" }, c.PactWith);
            Assert.False(a.Proposals.ContainsKey("G"));
            Assert.Equal(new[]
            {
                "PACT_LAPSED G partner=A cause=removed",
                "PACT_LAPSED G partner=B cause=removed",
                "PACT_LAPSED G partner=EXP cause=removed",
            }, lines);
            Assert.Equal(new[] { "G>A:Removed", "G>B:Removed", "G>EXP:Removed" }, told);

            Assert.Equal(0, Diplomacy.EndPactsOf(gone, new[] { gone, a, c }, lines.Add));
            Assert.Equal(3, lines.Count);
        }

        // ---- grievance --------------------------------------------------------------------------

        [Fact]
        public void Grievance_IsResentmentTimesAggression_AndNothingAtOrAboveNeutral()
        {
            FactionTuning t = TestSupport.Tuning();
            t.HostileRelationThreshold = -0.3;
            Assert.Equal(0.2, FactionBrain.Grievance(-0.15, Persona(aggr: 0.4), t), 12);
            Assert.Equal(0.4, FactionBrain.Grievance(-0.6, Persona(aggr: 0.4), t), 12);   // clamped at the war line
            Assert.Equal(0.0, FactionBrain.Grievance(0.0, Persona(aggr: 0.9), t));
            Assert.Equal(0.0, FactionBrain.Grievance(0.5, Persona(aggr: 0.9), t));
            Assert.Equal(0.0, FactionBrain.Grievance(-0.15, Persona(aggr: 0.0), t));
        }
    }
}
