using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A resurgent faction (SPRT) is beaten down but never stays gone: abandoned ground and
    /// undefended backwaters turn pirate, faster the weaker it is, after a quiet period that a wipe
    /// buys (FAC-632). Every roll is a hash of node and clock, so each fixture fixes the clock and
    /// drives the chance to 0 or 1 where it needs a certain outcome.</summary>
    public class ResurgenceTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private sealed class Fixture
        {
            public WorldModel W;
            public FactionTuning T;
            public FactionState Sprt, Metc, Fctm, Unkn, Player;
            public List<FactionState> Roster;
            public readonly List<ResurgenceEvent> Events = new List<ResurgenceEvent>();

            public void Step(Func<string, IList<string>> hulls = null)
            {
                FactionLifecycle.Step(Roster, W, T, null, Events.Add, hulls);
            }

            public void Advance(double minutes) { W.UtcNow = W.UtcNow.AddMinutes(minutes); }

            public IEnumerable<string> Lines(ResurgenceEventKind kind)
            {
                return Events.Where(e => e.Kind == kind).Select(e => e.Line);
            }
        }

        /// <summary>SPRT landless and past its quiet period — awake and fully beaten down (b = 1).</summary>
        private static Fixture Make(bool sprtAwaiting = true)
        {
            var f = new Fixture();
            f.W = TestSupport.World();
            f.T = f.W.Tuning;
            f.W.UtcNow = T0;
            f.Sprt = new FactionState { Tag = "SPRT" };
            f.Metc = new FactionState { Tag = "METC" };
            f.Fctm = new FactionState { Tag = "FCTM" };
            f.Unkn = new FactionState { Tag = NeutralFaction.Tag };
            f.Player = new FactionState { Tag = "PLYR", IsPlayerFaction = true };
            f.Roster = new List<FactionState> { f.Sprt, f.Metc, f.Fctm, f.Unkn, f.Player };
            foreach (FactionState s in f.Roster) f.W.SetTreasury(s.Tag, 500000);
            if (sprtAwaiting)
            {
                f.Sprt.DormantUntilUtc = T0.AddHours(-1);
                f.Sprt.ResurgenceWipesUtc.Add(T0.AddHours(-73));
            }
            return f;
        }

        /// <summary>An undefended backwater by default: low hold, never visited, never changed hands.</summary>
        private static SpatialNode Node(Fixture f, string id, string owner, double hold = 0.2, double xKm = 0)
        {
            SpatialNode n = f.W.Graph.Add(new Vec3(xKm, 0, 0), 0.5, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = hold;
            return n;
        }

        private static IList<string> NoPool(string tag) { return null; }

        /// <summary>Records a patrol of <paramref name="by"/> sent through <paramref name="nodeId"/>
        /// <paramref name="hoursAgo"/> hours ago, the way FleetManager stamps a circuit.</summary>
        private static void Patrolled(Fixture f, FactionState by, string nodeId, double hoursAgo)
        {
            by.PatrolNodeCooldowns[nodeId] = f.W.UtcNow.AddHours(-hoursAgo) + f.T.PatrolNodeCooldown;
        }

        // ---- rout and quiet period -------------------------------------------------------------

        [Fact]
        public void LosingTheLastNode_RoutsSprt_ForTheQuietPeriod_AndLeavesOthersAwake()
        {
            Fixture f = Make(sprtAwaiting: false);
            f.W.SetTreasury("METC", f.T.InsolvencyFloor + 1);   // landless and solvent: not a collapse

            f.Step();

            Assert.Equal(T0.AddHours(f.T.ResurgenceQuietHours), f.Sprt.DormantUntilUtc);
            Assert.True(FactionLifecycle.IsDormant(f.Sprt, T0));
            Assert.Single(f.Sprt.ResurgenceWipesUtc);
            Assert.Contains("FACTION_ROUTED SPRT quiet_h=72.0 wipes=1 until=2026-01-04T00:00:00Z",
                f.Lines(ResurgenceEventKind.Routed));
            Assert.False(FactionLifecycle.IsDormant(f.Metc, T0));   // the rule is SPRT's alone
        }

        [Fact]
        public void LandlessAtTheFloor_SprtGetsAQuietPeriod_NotTheIndefiniteCollapse()
        {
            Fixture f = Make(sprtAwaiting: false);
            f.W.SetTreasury("SPRT", f.T.InsolvencyFloor);
            f.W.SetTreasury("METC", f.T.InsolvencyFloor);

            f.Step();

            Assert.Equal(T0.AddHours(f.T.ResurgenceQuietHours), f.Sprt.DormantUntilUtc);
            Assert.Equal(DateTime.MaxValue, f.Metc.DormantUntilUtc);   // an ordinary faction still collapses
        }

        [Fact]
        public void ACollapseStampedByAnOlderBuild_BecomesAFiniteQuietPeriod()
        {
            Fixture f = Make(sprtAwaiting: false);
            f.Sprt.DormantUntilUtc = DateTime.MaxValue;

            f.Step();

            Assert.Equal(T0.AddHours(f.T.ResurgenceQuietHours), f.Sprt.DormantUntilUtc);
        }

        [Fact]
        public void RepeatWipes_LengthenTheQuietPeriod_UpToTheCap()
        {
            Fixture f = Make(sprtAwaiting: false);
            f.Sprt.ResurgenceWipesUtc.Add(T0.AddDays(-2));
            f.Step();
            Assert.Equal(T0.AddHours(72.0 * 1.5), f.Sprt.DormantUntilUtc);

            Fixture g = Make(sprtAwaiting: false);
            for (int i = 6; i >= 1; i--) g.Sprt.ResurgenceWipesUtc.Add(T0.AddDays(-i));
            g.Step();
            Assert.Equal(T0.AddHours(72.0 * 4.0), g.Sprt.DormantUntilUtc);

            Fixture h = Make(sprtAwaiting: false);
            h.Sprt.ResurgenceWipesUtc.Add(T0.AddDays(-30));   // outside the window: forgotten
            h.Step();
            Assert.Equal(T0.AddHours(72.0), h.Sprt.DormantUntilUtc);
            Assert.Single(h.Sprt.ResurgenceWipesUtc);
        }

        [Fact]
        public void DuringTheQuietPeriod_NothingTurnsPirate()
        {
            Fixture f = Make(sprtAwaiting: false);
            f.T.ResurgenceHandoffMaxChance = 1.0;
            f.T.MutinyChancePerDay = 1.0;
            Node(f, "N1", "METC");
            Node(f, "N2", "METC");
            f.Step();                                         // routed: quiet for 72 h
            Assert.True(FactionLifecycle.IsDormant(f.Sprt, f.W.UtcNow));

            f.W.Withdraw(f.Metc, "N2");
            for (int i = 0; i < 48; i++) { f.Advance(61); f.Step(); }

            Assert.Equal("METC", f.W.Graph.Nodes["N1"].OwnerFactionTag);
            Assert.Equal(NeutralFaction.Tag, f.W.Graph.Nodes["N2"].OwnerFactionTag);
            Assert.Empty(f.Lines(ResurgenceEventKind.Mutinied));
            Assert.Empty(f.Lines(ResurgenceEventKind.TurnedPirate));
        }

        // ---- handoff -------------------------------------------------------------------------

        [Fact]
        public void AbandonedGround_TurnsPirate_AndTheFirstNodeReequipsSprt()
        {
            Fixture f = Make();
            f.T.ResurgenceHandoffMaxChance = 1.0;
            Node(f, "N1", "METC");
            Node(f, "N2", "METC");                            // METC keeps one, so it stays a faction
            f.W.SetTreasury("SPRT", 1000);

            f.W.Withdraw(f.Metc, "N1");
            f.Step();

            SpatialNode n = f.W.Graph.Nodes["N1"];
            Assert.Equal("SPRT", n.OwnerFactionTag);
            Assert.Null(n.AbandonedByTag);
            Assert.Equal(DateTime.MinValue, f.Sprt.DormantUntilUtc);
            Assert.Equal(f.T.ResurgenceTreasury, f.W.GetTreasury("SPRT"));
            Assert.Equal(f.T.ResurgenceExpandCharges * f.T.ExpandItemCostProcessedGood,
                f.W.GetInventory("SPRT", ItemKind.ProcessedGood));
            Assert.Contains("NODE_TURNED_PIRATE N1 -> SPRT from=METC b=1.00", f.Lines(ResurgenceEventKind.TurnedPirate));
            Assert.Single(f.Lines(ResurgenceEventKind.Resurged));
            Assert.StartsWith("FACTION_RESURGED SPRT node=N1 via=abandoned", f.Lines(ResurgenceEventKind.Resurged).Single());
        }

        [Fact]
        public void TheFirstNode_BringsCombatHulls_FromSprtsOwnPool()
        {
            Fixture f = Make();
            f.T.ResurgenceHandoffMaxChance = 1.0;
            var cat = new ReinforceMissionSupport.ArmedCatalogue();
            cat.Armed.Add("PirateGunship");
            f.W.PrefabCatalogue = cat;
            Node(f, "N1", "METC");
            Node(f, "N2", "METC");

            f.W.Withdraw(f.Metc, "N1");
            f.Step(tag => tag == "SPRT" ? new List<string> { "Hauler", "PirateGunship" } : null);

            Assert.Equal(f.T.ResurgenceShips, f.W.Graph.Nodes["N1"].ShipStock["PirateGunship"]);
            Assert.False(f.W.Graph.Nodes["N1"].ShipStock.ContainsKey("Hauler"));   // unarmed: never granted
        }

        [Fact]
        public void ALaterNode_DoesNotReequipAgain()
        {
            Fixture f = Make();
            f.T.ResurgenceHandoffMaxChance = 1.0;
            f.T.ResurgenceFullStrengthNodes = 1000;
            Node(f, "S1", "SPRT", hold: 1.0);
            Node(f, "N1", "METC");
            Node(f, "N2", "METC");
            f.W.SetTreasury("SPRT", 1000);

            f.W.Withdraw(f.Metc, "N1");
            f.Step();

            Assert.Equal("SPRT", f.W.Graph.Nodes["N1"].OwnerFactionTag);
            Assert.Equal(1000, f.W.GetTreasury("SPRT"));
            Assert.Empty(f.Lines(ResurgenceEventKind.Resurged));
        }

        [Fact]
        public void GroundSprtGaveUpItself_NeverComesStraightBack()
        {
            Fixture f = Make();
            f.T.ResurgenceHandoffMaxChance = 1.0;
            Node(f, "S1", "SPRT", hold: 1.0);
            Node(f, "S2", "SPRT", hold: 1.0);

            f.W.Withdraw(f.Sprt, "S2");
            f.Step();

            Assert.Equal(NeutralFaction.Tag, f.W.Graph.Nodes["S2"].OwnerFactionTag);
        }

        [Fact]
        public void AtFullStrength_AbandonedGroundStaysDerelict()
        {
            Fixture f = Make();
            f.T.ResurgenceHandoffMaxChance = 1.0;
            f.T.ResurgenceFullStrengthNodes = 2;
            Node(f, "S1", "SPRT", hold: 1.0, xKm: 500);
            Node(f, "S2", "SPRT", hold: 1.0, xKm: 600);
            Node(f, "N1", "METC");
            Node(f, "N2", "METC");

            f.W.Withdraw(f.Metc, "N1");
            f.Step();

            Assert.Equal(NeutralFaction.Tag, f.W.Graph.Nodes["N1"].OwnerFactionTag);
        }

        [Fact]
        public void GroundInsideADomainAnotherFactionHolds_StaysDerelict()
        {
            Fixture f = Make();
            f.T.ResurgenceHandoffMaxChance = 1.0;
            f.W.Features = new WorldFeaturePlacement(new[]
            {
                new WorldFeature { Name = "Nest", Shape = WorldFeatureShape.Sphere,
                                   Center = new Vec3(2000, 0, 0), OuterRadiusKm = 750.0, Domain = true },
            }, null);
            for (int i = 0; i < 3; i++)
            {
                SpatialNode n = Node(f, "F" + i, "FCTM", hold: 1.0, xKm: 2000 + 100 * i);
                n.FeatureKey = "Nest";
            }

            f.W.Withdraw(f.Fctm, "F2");
            f.Step();

            Assert.Equal("FCTM", f.W.DomainHolderOf("Nest"));
            Assert.Equal(NeutralFaction.Tag, f.W.Graph.Nodes["F2"].OwnerFactionTag);
        }

        [Fact]
        public void TheAbandonmentListIsDrained_EvenWithNoResurgentFaction()
        {
            Fixture f = Make();
            f.T.ResurgentTags = new string[0];
            Node(f, "N1", "METC");
            Node(f, "N2", "METC");
            f.W.Withdraw(f.Metc, "N1");
            Assert.Single(f.W.RecentAbandonments);

            f.Step();

            Assert.Empty(f.W.RecentAbandonments);
            Assert.Equal(NeutralFaction.Tag, f.W.Graph.Nodes["N1"].OwnerFactionTag);
        }

        // ---- mutiny --------------------------------------------------------------------------

        [Fact]
        public void AnUndefendedBackwater_Mutinies_OnceAPassIsDue()
        {
            Fixture f = Make();
            f.T.MutinyChancePerDay = 1.0;
            Node(f, "N1", "METC");
            Node(f, "N2", "METC", xKm: 1000);
            Patrolled(f, f.Metc, "N2", 2);

            f.Step();                                         // first pass only starts the clock
            Assert.Equal("METC", f.W.Graph.Nodes["N1"].OwnerFactionTag);

            f.Advance(61);
            f.Step();

            Assert.Equal("SPRT", f.W.Graph.Nodes["N1"].OwnerFactionTag);
            Assert.Equal("METC", f.W.Graph.Nodes["N2"].OwnerFactionTag);
            Assert.Contains("NODE_MUTINIED METC N1 -> SPRT hold=0.20 b=1.00", f.Lines(ResurgenceEventKind.Mutinied));
            Assert.Single(f.Lines(ResurgenceEventKind.Mutinied));
            Assert.StartsWith("FACTION_RESURGED SPRT node=N1 via=mutiny", f.Lines(ResurgenceEventKind.Resurged).Single());
        }

        [Fact]
        public void APassBeforeItIsDue_DoesNothing()
        {
            Fixture f = Make();
            f.T.MutinyChancePerDay = 1.0;
            Node(f, "N1", "METC");

            f.Step();
            f.Advance(30);
            f.Step();

            Assert.Equal("METC", f.W.Graph.Nodes["N1"].OwnerFactionTag);
        }

        [Fact]
        public void AtMostMutinyMaxPerPass_GoOverInOnePass()
        {
            Fixture f = Make();
            f.T.MutinyChancePerDay = 1.0;
            for (int i = 0; i < 5; i++) Node(f, "N" + i, "METC", xKm: 100 * i);

            f.Step();
            f.Advance(61);
            f.Step();

            Assert.Equal(1, f.W.Graph.Nodes.Values.Count(n => n.OwnerFactionTag == "SPRT"));
            Assert.Equal("SPRT", f.W.Graph.Nodes["N0"].OwnerFactionTag);   // ordinal order: deterministic
        }

        [Fact]
        public void AtFullStrength_NothingMutinies()
        {
            Fixture f = Make();
            f.T.MutinyChancePerDay = 1.0;
            f.T.ResurgenceFullStrengthNodes = 1;
            Node(f, "S1", "SPRT", hold: 1.0, xKm: 900);
            Node(f, "N1", "METC");

            f.Step();
            f.Advance(61);
            f.Step();

            Assert.Equal("METC", f.W.Graph.Nodes["N1"].OwnerFactionTag);
        }

        [Fact]
        public void OnlyUndefendedBackwatersOfNpcFactions_AreCandidates()
        {
            Fixture f = Make();
            DateTime now = f.W.UtcNow;
            Func<SpatialNode, bool> eligible = n => Resurgence.IsMutinyCandidate(n, "SPRT", f.Roster, f.W, f.T, now);

            Assert.True(eligible(Node(f, "N_PLAIN", "METC")));                     // the control
            Assert.False(eligible(Node(f, "G1234", "METC")));                      // a scan-backed station

            Assert.True(eligible(Node(f, "N_HELD", "METC", hold: 1.0)));             // hold is not a defence
            Assert.False(eligible(Node(f, "N_OWNSPRT", "SPRT")));
            Assert.False(eligible(Node(f, "N_DERELICT", NeutralFaction.Tag)));
            Assert.False(eligible(Node(f, "N_PLAYER", "PLYR")));
            Assert.False(eligible(Node(f, "N_BOSS", "FCTM")));
            Assert.False(eligible(Node(f, "N_STRANGER", "NOBODY")));                 // not in the roster

            SpatialNode haul = Node(f, "N_HAUL", "METC");                          // cargo traffic is not a patrol
            haul.LastHaulArrivedUtc = now.AddHours(-2);
            haul.ShipActivityAtUtc = now.AddHours(-1);
            Assert.True(eligible(haul));
            SpatialNode fresh = Node(f, "N_FRESH", "METC");
            fresh.OwnedSinceUtc = now.AddHours(-1);
            Assert.False(eligible(fresh));

            // Patrols, each probe far from the others so one stamp covers only its own probe.
            SpatialNode watchedHere = Node(f, "N_PATROLLED", "METC", xKm: 20000);
            Patrolled(f, f.Metc, "N_PATROLLED", 2);
            Assert.False(eligible(watchedHere));
            SpatialNode nearPatrol = Node(f, "N_NEARPATROL", "METC", xKm: 30000);
            Node(f, "N_PATROLSTOP", "STCG", xKm: 30040);                           // 40 km off, another faction's ground
            Patrolled(f, f.Metc, "N_PATROLSTOP", 2);
            Assert.False(eligible(nearPatrol));
            SpatialNode farPatrol = Node(f, "N_FARPATROL", "METC", xKm: 40000);
            Node(f, "N_FARSTOP", "METC", hold: 1.0, xKm: 40060);                  // 60 km off
            Patrolled(f, f.Metc, "N_FARSTOP", 2);
            Assert.True(eligible(farPatrol));
            SpatialNode oldPatrol = Node(f, "N_OLDPATROL", "METC", xKm: 50000);
            Patrolled(f, f.Metc, "N_OLDPATROL", 25);
            Assert.True(eligible(oldPatrol));
            SpatialNode pirateWatch = Node(f, "N_PIRATEWATCH", "METC", xKm: 60000);
            Patrolled(f, f.Sprt, "N_PIRATEWATCH", 1);                              // the pirates' own patrol watches nothing
            Assert.True(eligible(pirateWatch));

            SpatialNode armed = Node(f, "N_ARMED", "METC");
            ReinforceMissionSupport.Stock(f.W, armed, 1, "Gunship");
            Assert.False(eligible(armed));
            SpatialNode unarmed = Node(f, "N_UNARMED", "METC");
            unarmed.ShipStock["Hauler"] = 3;
            Assert.True(eligible(unarmed));

            SpatialNode guarded = Node(f, "N_GUARDED", "METC");
            f.Metc.PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Guard, TargetNodeId = "N_GUARDED" });
            Assert.False(eligible(guarded));

            SpatialNode watched = Node(f, "N_WATCHED", "METC", xKm: 5000);
            f.W.PlayersPresent.Add(new PlayerPresence { IdentityId = 1, PositionKm = new Vec3(5050, 0, 0) });
            Assert.False(eligible(watched));
            Assert.True(eligible(Node(f, "N_FAR", "METC", xKm: 9000)));
        }

        [Fact]
        public void Describe_ReportsTheCandidatePool_AndTheRateItImplies()
        {
            Fixture f = Make();
            Node(f, "N1", "METC");
            Node(f, "N2", "METC");
            Node(f, "N3", "METC", xKm: 1000);
            Patrolled(f, f.Metc, "N3", 1);

            string line = Resurgence.Describe(f.Roster, f.W, f.T);

            Assert.StartsWith("SPRT: nodes=0 b=1.00 state=landless, awake wipes=1 handoff_chance=0.50 mutiny_candidates=2 ", line);
            Assert.Contains("next_pass=clock not started", line);
            f.T.ResurgentTags = new string[0];
            Assert.Equal("resurgence: off (ResurgentTags is empty)", Resurgence.Describe(f.Roster, f.W, f.T));
        }

        // ---- persistence and the roll --------------------------------------------------------

        [Fact]
        public void TheWipeHistory_RoundTripsThroughTheBrainDoc_AndIsOmittedWhenEmpty()
        {
            var s = new FactionState { Tag = "SPRT" };
            s.ResurgenceWipesUtc.Add(T0);
            s.ResurgenceWipesUtc.Add(T0.AddDays(3));
            BrainDoc doc = FactionStore.ToBrainDoc(s, Enumerable.Empty<SpatialNode>(), 10);
            FactionState back = FactionStore.ApplyBrainDoc(doc, new SpatialGraph());
            Assert.Equal(s.ResurgenceWipesUtc, back.ResurgenceWipesUtc);

            Assert.Null(FactionStore.ToBrainDoc(new FactionState { Tag = "G" }, Enumerable.Empty<SpatialNode>(), 10)
                .ResurgenceWipesUtc);
            Assert.Empty(FactionStore.ApplyBrainDoc(new BrainDoc { Tag = "G" }, new SpatialGraph()).ResurgenceWipesUtc);
        }

        [Fact]
        public void HalfChance_TurnsRoughlyHalfTheAbandonedGround()
        {
            Fixture f = Make();
            f.T.ResurgenceHandoffMaxChance = 0.5;
            f.T.ResurgenceFullStrengthNodes = 1000000;          // b stays ~1 as SPRT grows
            f.T.MutinyChancePerDay = 0;
            for (int i = 0; i < 400; i++) Node(f, "N" + i.ToString("000"), "METC", xKm: 10 * i);
            Node(f, "KEEP", "METC", xKm: -100);
            for (int i = 0; i < 400; i++) f.W.Withdraw(f.Metc, "N" + i.ToString("000"));

            Assert.Equal(WorldModel.RecentAbandonmentCap, f.W.RecentAbandonments.Count);   // bounded: oldest dropped
            f.Step();

            int turned = f.W.Graph.Nodes.Values.Count(n => n.OwnerFactionTag == "SPRT");
            int offered = WorldModel.RecentAbandonmentCap;
            Assert.InRange(turned, (int)(offered * 0.4), (int)(offered * 0.6));
            Assert.Equal(NeutralFaction.Tag, f.W.Graph.Nodes["N000"].OwnerFactionTag);         // dropped, never rolled
        }
    }
}
