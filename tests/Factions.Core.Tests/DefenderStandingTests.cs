using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Attacking a faction's ships costs standing with that faction even when it was defending
    /// someone else's node. The attacker pays the defender a share of a raid's relation hit equal to
    /// the share of the defending force the meeting destroyed; the target's owner pays nothing extra
    /// (its incident already charged the raid); nobody else's standing moves; and one mission costs a
    /// third-party defender at most one raid's worth.
    /// </summary>
    public class DefenderStandingTests
    {
        private sealed class FixedRandom : IRandom
        {
            private readonly double _v;
            public FixedRandom(double v) { _v = v; }
            public double NextDouble() { return _v; }
        }

        private static List<WeaponBand> Bands(float dps)
        {
            return new List<WeaponBand> { new WeaponBand { Dps = dps, RangeM = 2000 } };
        }

        private static WorldModel World()
        {
            WorldModel w = TestSupport.World(1);
            SpatialNode n = w.Graph.Add(new Vec3(5, 0, 0), 0.6, "MERC1");
            n.OwnerFactionTag = "MERC";
            n.HoldStrength = 0.8;
            n.Radius = 40;
            return w;
        }

        private static PendingFleetAction Guard(DateTime now, string tag, List<WeaponBand> bands = null)
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = tag, TargetNodeId = "MERC1", FleetId = "G" + tag,
                DepartedUtc = now.AddMinutes(-5), EstimatedArrivalUtc = now.AddMinutes(-5),
                Resolved = true, WeaponBands = bands,
            };
        }

        private static PendingFleetAction Raid(DateTime now, ActionKind kind = ActionKind.Raid)
        {
            return new PendingFleetAction
            {
                Kind = kind, ActorTag = "RVN", TargetTag = "MERC", TargetNodeId = "MERC1", FleetId = "R00001",
                OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(5, 0, 0),
                DepartedUtc = now, EstimatedArrivalUtc = now, WeaponBands = Bands(1000), LastResolvedSegment = -1,
            };
        }

        private static List<string> Drain(IList<FactionState> states, WorldModel w)
        {
            var lines = new List<string>();
            Diplomacy.ApplyIncidents(states, w, w.Tuning, lines.Add);
            return lines;
        }

        /// <summary>MERC owns MERC1; ALLY, its pact partner, stands Guard there; RVN raids it and
        /// destroys the guard. FRND is RVN's pact partner and takes no part.</summary>
        private static List<FactionState> AllyDefends(WorldModel w, string guardTag, out FactionState merc,
                                                       out FactionState ally, out FactionState rvn, out FactionState frnd)
        {
            DateTime now = w.UtcNow;
            merc = new FactionState { Tag = "MERC" };
            ally = new FactionState { Tag = "ALLY" };
            rvn  = new FactionState { Tag = "RVN" };
            frnd = new FactionState { Tag = "FRND" };
            merc.PactWith.Add("ALLY"); ally.PactWith.Add("MERC");
            rvn.PactWith.Add("FRND");  frnd.PactWith.Add("RVN");
            FactionState guardOwner = guardTag == "MERC" ? merc : ally;
            guardOwner.PendingFleets.Add(Guard(now, guardTag));
            rvn.PendingFleets.Add(Raid(now));
            return new List<FactionState> { merc, ally, rvn, frnd };
        }

        [Fact]
        public void AThirdPartyGuardDestroyed_CostsTheAttackerTheDefendersStanding_OnTheRaidScale()
        {
            WorldModel w = World();
            FactionState merc, ally, rvn, frnd;
            List<FactionState> states = AllyDefends(w, "ALLY", out merc, out ally, out rvn, out frnd);
            var log = new List<string>();
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(1.0), log);

            Assert.Contains(log, l => l.StartsWith("SHIP_LOST [GALLY] ALLY", StringComparison.Ordinal)
                                      && l.Contains("why=guard_destroyed by=RVN"));
            RaidIncident def = Assert.Single(w.Incidents, i => i.Defending);
            Assert.Equal("RVN", def.Attacker);
            Assert.Equal("ALLY", def.Victim);
            Assert.Equal("MERC1", def.NodeId);
            Assert.Equal(ActionKind.Raid, def.Kind);
            Assert.Equal(1.0, def.Share, 6);
            Assert.DoesNotContain(w.Incidents, i => i.Defending && i.Victim == "MERC");

            List<string> dip = Drain(states, w);
            Assert.Equal(-w.Tuning.RaidRelationHit, ally.RelationTo("RVN"), 6);
            Assert.Equal(-w.Tuning.RaidRelationHit, ally.EarnedRelationTo("RVN"), 6);
            Assert.Equal(w.UtcNow, ally.LastHostileActUtc["RVN"]);
            Assert.Contains("DEFENCE_LOST RVN -> ALLY @ MERC1 share=1.00 rel="
                            + (-w.Tuning.RaidRelationHit).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture), dip);
            // The owner was the target and pays exactly one raid, as before.
            Assert.Equal(-w.Tuning.RaidRelationHit, merc.RelationTo("RVN"), 6);
            // A count of attacks on a faction must not read the defender's loss as one.
            Assert.DoesNotContain(dip, l => l.StartsWith("RAID RVN -> ALLY", StringComparison.Ordinal)
                                            || l.StartsWith("ATTACK_REPELLED RVN -> ALLY", StringComparison.Ordinal));
        }

        /// <summary>The mirror case: an NPC attacks a player faction's node and the player's NPC ally
        /// loses its guard there. The ally is charged exactly as above; the player faction's own stance
        /// is its leader's and does not move.</summary>
        [Fact]
        public void AnNpcAllyDefendingAPlayerFactionsNode_IsChargedTheSameWay()
        {
            WorldModel w = World();
            FactionState merc, ally, rvn, frnd;
            List<FactionState> states = AllyDefends(w, "ALLY", out merc, out ally, out rvn, out frnd);
            merc.IsPlayerFaction = true;
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(1.0), new List<string>());
            Drain(states, w);

            Assert.Equal(-w.Tuning.RaidRelationHit, ally.RelationTo("RVN"), 6);
            Assert.Equal(0.0, merc.RelationTo("RVN"), 6);
            Assert.Equal(-w.Tuning.RaidRelationHit, merc.EarnedRelationTo("RVN"), 6);
        }

        [Fact]
        public void AnOwnerDefendingItsOwnNode_PaysOnlyTheOrdinaryIncident()
        {
            WorldModel w = World();
            FactionState merc, ally, rvn, frnd;
            List<FactionState> states = AllyDefends(w, "MERC", out merc, out ally, out rvn, out frnd);
            var log = new List<string>();
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(1.0), log);

            Assert.Contains(log, l => l.StartsWith("SHIP_LOST [GMERC] MERC", StringComparison.Ordinal));
            Assert.DoesNotContain(w.Incidents, i => i.Defending);
            Drain(states, w);
            Assert.Equal(-w.Tuning.RaidRelationHit, merc.RelationTo("RVN"), 6);
        }

        /// <summary>Who pays: the attacker, and only in the defender's eyes. Neither the defender nor
        /// the target's owner loses standing with the attacker's ally, the attacker's ally thinks
        /// nothing new of anyone, and the attacker's own standing toward the defender is unmoved.</summary>
        [Fact]
        public void NoOneButTheDefendersViewOfTheAttackerMoves()
        {
            WorldModel w = World();
            FactionState merc, ally, rvn, frnd;
            List<FactionState> states = AllyDefends(w, "ALLY", out merc, out ally, out rvn, out frnd);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(1.0), new List<string>());
            Drain(states, w);

            Assert.Empty(frnd.Relations);
            Assert.Empty(frnd.EarnedRelations);
            Assert.False(ally.Relations.ContainsKey("FRND"));
            Assert.False(merc.Relations.ContainsKey("FRND"));
            Assert.False(rvn.Relations.ContainsKey("ALLY"));
            Assert.False(rvn.Relations.ContainsKey("MERC"));
            Assert.False(merc.Relations.ContainsKey("ALLY"));
        }

        [Fact]
        public void OneMissionCostsADefenderAtMostOneRaid()
        {
            WorldModel w = World();
            FactionState merc, ally, rvn, frnd;
            List<FactionState> states = AllyDefends(w, "ALLY", out merc, out ally, out rvn, out frnd);
            PendingFleetAction raid = rvn.PendingFleets[0];
            raid.DefenceCharged = new Dictionary<string, double> { { "ALLY", 0.6 } };
            rvn.PendingFleets[0] = raid;
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(1.0), new List<string>());

            RaidIncident def = Assert.Single(w.Incidents, i => i.Defending);
            Assert.Equal(0.4, def.Share, 6);
            Assert.Equal(1.0, raid.DefenceCharged["ALLY"], 6);
            Drain(states, w);
            Assert.Equal(-0.4 * w.Tuning.RaidRelationHit, ally.RelationTo("RVN"), 6);
        }

        [Fact]
        public void AMissionThatHasSpentItsCapChargesNothingMore()
        {
            WorldModel w = World();
            FactionState merc, ally, rvn, frnd;
            List<FactionState> states = AllyDefends(w, "ALLY", out merc, out ally, out rvn, out frnd);
            PendingFleetAction raid = rvn.PendingFleets[0];
            raid.DefenceCharged = new Dictionary<string, double> { { "ALLY", 1.0 } };
            rvn.PendingFleets[0] = raid;
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(1.0), new List<string>());

            Assert.DoesNotContain(w.Incidents, i => i.Defending);
        }

        [Fact]
        public void AGuardThatLosesNoHullChargesNothing()
        {
            WorldModel w = World();
            DateTime now = w.UtcNow;
            var merc = new FactionState { Tag = "MERC" };
            var ally = new FactionState { Tag = "ALLY" };
            var rvn  = new FactionState { Tag = "RVN" };
            ally.PendingFleets.Add(Guard(now, "ALLY", Bands(600)));
            PendingFleetAction raid = Raid(now);
            raid.WeaponBands = Bands(60);
            rvn.PendingFleets.Add(raid);
            var states = new List<FactionState> { merc, ally, rvn };
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(0.0), new List<string>());

            Assert.DoesNotContain(w.Incidents, i => i.Defending);
            Assert.Contains(w.Incidents, i => i.Victim == "MERC");
        }

        [Fact]
        public void TheDrainScalesByShare_AndAConquestByTheConquestScale()
        {
            WorldModel w = World();
            var ally = new FactionState { Tag = "ALLY" };
            var rvn  = new FactionState { Tag = "RVN" };
            var states = new List<FactionState> { ally, rvn };
            w.RecordDefenceLoss("RVN", "ALLY", "MERC1", ActionKind.Raid, 0.5);
            w.RecordDefenceLoss("RVN", "ALLY", "MERC1", ActionKind.Conquer, 0.25);
            // Guards: none of these files anything.
            w.RecordDefenceLoss("RVN", "RVN", "MERC1", ActionKind.Raid, 1.0);
            w.RecordDefenceLoss("RVN", NeutralFaction.Tag, "MERC1", ActionKind.Raid, 1.0);
            w.RecordDefenceLoss("RVN", "ALLY", "MERC1", ActionKind.Raid, 0.0);
            w.RecordDefenceLoss(null, "ALLY", "MERC1", ActionKind.Raid, 1.0);
            Assert.Equal(2, w.Incidents.Count);

            List<string> dip = Drain(states, w);
            double expected = -(0.5 * w.Tuning.RaidRelationHit + 0.25 * w.Tuning.ConquerRelationHit);
            Assert.Equal(expected, ally.RelationTo("RVN"), 6);
            Assert.Equal(0.5 * w.Tuning.RaidFatigue + 0.25 * w.Tuning.ConquerFatigue, ally.FatigueTo("RVN"), 9);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            // Each line carries the defender's standing toward the attacker after that hit.
            Assert.Equal(new[]
            {
                "DEFENCE_LOST RVN -> ALLY @ MERC1 share=0.50 rel=" + (-0.5 * w.Tuning.RaidRelationHit).ToString("0.000", inv),
                "DEFENCE_LOST RVN -> ALLY @ MERC1 share=0.25 rel=" + expected.ToString("0.000", inv),
            }, dip);
        }

        /// <summary>A player faction defending an ally's node: the act goes on its ledger, but its
        /// stance is its leader's and does not move — the same rule a direct raid on it follows.</summary>
        [Fact]
        public void APlayerFactionDefender_KeepsItsLeadersStance_AndRecordsTheAct()
        {
            WorldModel w = World();
            var ply = new FactionState { Tag = "PLY", IsPlayerFaction = true };
            ply.Relations["RVN"] = 0.5;
            var states = new List<FactionState> { ply, new FactionState { Tag = "RVN" } };
            w.RecordDefenceLoss("RVN", "PLY", "MERC1", ActionKind.Raid, 1.0);
            Drain(states, w);

            Assert.Equal(0.5, ply.RelationTo("RVN"), 6);
            Assert.Equal(0.5 - w.Tuning.RaidRelationHit, ply.EarnedRelationTo("RVN"), 6);
        }

        [Fact]
        public void DefenceCharged_RoundTrips_AndIsOmittedWhenEmpty()
        {
            var st = new FactionState { Tag = "RVN" };
            PendingFleetAction raid = Raid(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            raid.DefenceCharged = new Dictionary<string, double> { { "ALLY", 0.75 } };
            st.PendingFleets.Add(raid);
            st.PendingFleets.Add(Raid(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());

            Assert.Equal(0.75, back.PendingFleets[0].DefenceCharged["ALLY"], 6);
            Assert.Null(back.PendingFleets[1].DefenceCharged);
            Assert.Equal(1, json.Split(new[] { "DefenceCharged" }, StringSplitOptions.None).Length - 1);
        }

        // ---- trade warmth after a loss ---------------------------------------------------------

        [Fact]
        public void ALostDefence_StartsTheLossClock_ForEveryFactionInTheForce_AndNotTheAttacker()
        {
            WorldModel w = World();
            FactionState merc, ally, rvn, frnd;
            List<FactionState> states = AllyDefends(w, "ALLY", out merc, out ally, out rvn, out frnd);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(1.0), new List<string>());
            Assert.Contains(w.ShipLosses, l => l.Loser == "ALLY" && l.Destroyer == "RVN");
            Drain(states, w);

            Assert.Equal(w.UtcNow, ally.LastShipLossUtc["RVN"]);
            Assert.Empty(rvn.LastShipLossUtc);
            Assert.Empty(w.ShipLosses);
            Assert.True(Diplomacy.TradeWarmthSuspended(ally, "RVN", w.UtcNow.AddHours(47), w.Tuning));
            Assert.False(Diplomacy.TradeWarmthSuspended(ally, "RVN", w.UtcNow.AddHours(49), w.Tuning));
            // The attacker has no loss clock, but the pair exchanged blows: its warmth is held by that, for the same window.
            Assert.True(Diplomacy.TradeWarmthSuspended(rvn, "ALLY", w.UtcNow.AddHours(47), w.Tuning));
            Assert.False(Diplomacy.TradeWarmthSuspended(rvn, "ALLY", w.UtcNow.AddHours(49), w.Tuning));
            Assert.False(Diplomacy.TradeWarmthSuspended(frnd, "ALLY", w.UtcNow, w.Tuning));
        }

        /// <summary>A direct raid: the owner's own guard dies, and its clock starts too, even though
        /// its standing is charged by the ordinary incident and not by a share.</summary>
        [Fact]
        public void AnOwnerLosingItsOwnGuard_StartsItsLossClock()
        {
            WorldModel w = World();
            FactionState merc, ally, rvn, frnd;
            List<FactionState> states = AllyDefends(w, "MERC", out merc, out ally, out rvn, out frnd);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(1.0), new List<string>());
            Drain(states, w);
            Assert.Equal(w.UtcNow, merc.LastShipLossUtc["RVN"]);
        }

        [Fact]
        public void AConquestThatTakesParkedHulls_StartsTheVictimsLossClock_AndOneThatTakesNoneDoesNot()
        {
            foreach (bool parked in new[] { true, false })
            {
                WorldModel w = World();
                SpatialNode n = w.Graph.Nodes["MERC1"];
                n.HoldStrength = 0.01;
                if (parked) n.ShipStock["Tanto"] = 2;
                var merc = new FactionState { Tag = "MERC" };
                var rvn = new FactionState { Tag = "RVN" };
                Assert.Equal("MERC", w.Conquer("RVN", "MERC1", 1.0));
                Assert.Equal("RVN", n.OwnerFactionTag);
                Diplomacy.ApplyIncidents(new List<FactionState> { merc, rvn }, w, w.Tuning);
                Assert.Equal(parked, merc.LastShipLossUtc.ContainsKey("RVN"));
            }
        }

        [Fact]
        public void TradeLiftsNothingInsideTheWindow_ButAHitStillLands_AndTheDestroyerStillWarms()
        {
            FactionTuning t = TestSupport.Tuning();
            DateTime now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
            var loser = new FactionState { Tag = "IGSL" };
            var destroyer = new FactionState { Tag = "NBS" };
            loser.Relations["NBS"] = 0.5; loser.EarnedRelations["NBS"] = 0.5;
            loser.LastShipLossUtc["NBS"] = now.AddHours(-47);

            Assert.False(Diplomacy.LiftFromTrade(loser, "NBS", 0.01, now, t));
            Assert.Equal(0.5, loser.RelationTo("NBS"), 9);
            Assert.Equal(0.5, loser.EarnedRelationTo("NBS"), 9);
            Diplomacy.HitRelation(loser, "NBS", 0.004);   // what trade lowers, it still lowers
            Assert.Equal(0.496, loser.RelationTo("NBS"), 9);
            Assert.True(Diplomacy.LiftFromTrade(destroyer, "IGSL", 0.01, now, t));
            Assert.Equal(0.01, destroyer.RelationTo("IGSL"), 9);

            Assert.True(Diplomacy.LiftFromTrade(loser, "NBS", 0.01, now.AddHours(2), t));   // 49 h after the loss
            Assert.Equal(0.506, loser.RelationTo("NBS"), 9);

            t.TradeWarmthLossWindowSeconds = 0;   // disabled
            loser.LastShipLossUtc["NBS"] = now;
            Assert.True(Diplomacy.LiftFromTrade(loser, "NBS", 0.01, now, t));
        }

        [Fact]
        public void LastShipLossUtc_RoundTrips_AndIsOmittedWhenEmpty()
        {
            DateTime at = new DateTime(2026, 12, 12, 18, 39, 20, DateTimeKind.Utc);
            var st = new FactionState { Tag = "IGSL" };
            Assert.DoesNotContain("LastShipLossUtc", JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10)));
            st.LastShipLossUtc["NBS"] = at;
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());
            Assert.Equal(at, back.LastShipLossUtc["NBS"]);
        }

        // ---- concluding an alliance with a faction still being fought ---------------------------

        /// <summary>IGSL (NPC) offered NBS (a player faction) an alliance; one minute later NBS sank
        /// IGSL's ships. The player then proposes an alliance back. IGSL must not conclude it inside
        /// the window, and does once the window has passed.</summary>
        [Theory]
        [InlineData(1.0 / 60.0, false)]   // a minute after the loss: barred
        [InlineData(49.0, true)]          // past the 48 h window: concludes
        public void AnNpcOfferMadeBeforeTheFighting_IsNotConcludedInsideTheWindow(double hoursSinceLoss, bool allied)
        {
            WorldModel w = TestSupport.World();
            FactionTuning t = TestSupport.Tuning();
            var igsl = new FactionState { Tag = "IGSL" };
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            Diplomacy.Propose(igsl, "NBS", new[] { new DiplomacyTerm { Verb = DiplomacyVerb.Alliance } }, w.UtcNow.AddMinutes(-2));
            igsl.LastShipLossUtc["NBS"] = w.UtcNow.AddHours(-hoursSinceLoss);
            Assert.True(PlayerDiplomacy.Propose(nbs, igsl, DiplomacyVerb.Alliance, t, w.UtcNow).Done);

            Diplomacy.ProcessProposals(new List<FactionState> { igsl, nbs }, w, t);

            Assert.Equal(allied, Diplomacy.InPactWith(igsl, "NBS"));
            Assert.Equal(allied, Diplomacy.InPactWith(nbs, "IGSL"));
            if (!allied) Assert.False(igsl.Proposals.ContainsKey("NBS"));   // the NPC withdrew its offer
        }

        [Fact]
        public void ALoss_WithdrawsTheNpcsAllianceOffer_ButNotAPeaceOffer()
        {
            WorldModel w = TestSupport.World();
            var igsl = new FactionState { Tag = "IGSL" };
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            var rvn = new FactionState { Tag = "RVN" };
            Diplomacy.Propose(igsl, "NBS", new[] { new DiplomacyTerm { Verb = DiplomacyVerb.Alliance } }, w.UtcNow);
            Diplomacy.OfferPeace(igsl, "RVN", w.UtcNow);
            Diplomacy.Propose(nbs, "IGSL", new[] { new DiplomacyTerm { Verb = DiplomacyVerb.Alliance } }, w.UtcNow);
            w.RecordShipLoss("IGSL", "NBS");
            w.RecordShipLoss("IGSL", "RVN");
            w.RecordShipLoss("NBS", "IGSL");

            Diplomacy.ApplyIncidents(new List<FactionState> { igsl, nbs, rvn }, w, w.Tuning);

            Assert.False(igsl.Proposals.ContainsKey("NBS"));
            Assert.True(igsl.Proposals.ContainsKey("RVN"));    // peace offer stands
            Assert.True(nbs.Proposals.ContainsKey("IGSL"));    // a player faction's offer is its leader's
        }

        /// <summary>Peace still concludes inside the window: the NPC's truce offer and the player's
        /// non-aggression proposal form a truce an hour after the loss.</summary>
        [Fact]
        public void PeaceStillConcludesInsideTheWindow()
        {
            WorldModel w = TestSupport.World();
            FactionTuning t = TestSupport.Tuning();
            var igsl = new FactionState { Tag = "IGSL" };
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            igsl.LastShipLossUtc["NBS"] = w.UtcNow.AddHours(-1);
            igsl.LastHostileActUtc["NBS"] = w.UtcNow.AddHours(-1);
            Diplomacy.OfferPeace(igsl, "NBS", w.UtcNow);
            Assert.True(PlayerDiplomacy.Propose(nbs, igsl, DiplomacyVerb.NonAggression, t, w.UtcNow).Done);

            Diplomacy.ProcessProposals(new List<FactionState> { igsl, nbs }, w, t);

            Assert.True(Diplomacy.UnderTruce(igsl, "NBS", w.UtcNow));
        }

        // ---- pact proposals ------------------------------------------------------------------

        private static Decision ThinkWithBlowsAt(TimeSpan? sinceBlow, out FactionTuning t)
        {
            var brain = new FactionBrain();
            t = TestSupport.Tuning();
            var w = TestSupport.World();
            var mine = w.Graph.Add(new Vec3(0, 0, 0), 0.7, "A1"); mine.OwnerFactionTag = "A"; mine.HoldStrength = 0.9; mine.Radius = 40;
            var his  = w.Graph.Add(new Vec3(20, 0, 0), 0.7, "B1"); his.OwnerFactionTag  = "B"; his.HoldStrength = 0.9; his.Radius  = 40;
            w.SetTreasury("A", 200000);

            var s = new FactionState { Tag = "A", RngSeed = 1 };
            s.Relations["B"] = t.AllyRelationThreshold + 0.05;
            if (sinceBlow.HasValue) s.LastHostileActUtc["B"] = w.UtcNow - sinceBlow.Value;

            var p = new Personality { Temperature = 0.5, Traits = new Traits { Mercantilism = 0.8, Aggression = 0.1 } };
            p.Weights[Drive.Security] = 2.0;
            return brain.Think(TestSupport.KnowingAll(s, w), p, w, new SeededRandom(1), t);
        }

        [Fact]
        public void NoPactIsProposedToAFactionWeAreStillFighting_HoweverWarmTheStanding()
        {
            FactionTuning t;
            Decision d = ThinkWithBlowsAt(TimeSpan.FromHours(47), out t);
            Assert.Equal(48.0 * 3600.0, t.PactProposalQuietSeconds);
            Assert.DoesNotContain(d.Scored, c => c.Intent.Kind == ActionKind.ProposePact);
        }

        [Fact]
        public void APactIsProposedOnceTheQuietWindowHasPassed()
        {
            FactionTuning t;
            Decision d = ThinkWithBlowsAt(TimeSpan.FromSeconds(TestSupport.Tuning().PactProposalQuietSeconds + 60), out t);
            Assert.Contains(d.Scored, c => c.Intent.Kind == ActionKind.ProposePact && c.Intent.TargetFactionTag == "B");
        }
    }
}
