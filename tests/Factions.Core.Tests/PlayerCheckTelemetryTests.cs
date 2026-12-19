using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The default-on decision-log lines that let a production log tell a player-dependent rule's pass,
    /// its failure and its absence apart (operator, 2026-12-17: verifications needing a player ship with enough
    /// telemetry to determine whether they pass).</summary>
    public class PlayerCheckTelemetryTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

        private static FactionState Npc(string tag) { return new FactionState { Tag = tag, RngSeed = 1 }; }
        private static FactionState Player(string tag) { return new FactionState { Tag = tag, IsPlayerFaction = true, RngSeed = 2 }; }

        private static SpatialNode Node(WorldModel w, string id, string owner, double x = 0)
        {
            SpatialNode n = w.Graph.Add(new Vec3(x, 0, 0), 0.6, id);
            n.OwnerFactionTag = owner; n.HoldStrength = 0.9; n.Radius = 40;
            return n;
        }

        [Fact]
        public void DeferredLines_DrainInOrder_AndStopAtTheCap()
        {
            WorldModel w = TestSupport.World();
            w.DeferLine("A");
            w.DeferLine(null);
            w.DeferLine("B");
            Assert.Equal(new[] { "A", "B" }, w.DrainDeferredLines().ToArray());
            Assert.Empty(w.DrainDeferredLines());
            for (int i = 0; i < WorldModel.DeferredLineCap + 10; i++) w.DeferLine("x");
            Assert.Equal(WorldModel.DeferredLineCap, w.DrainDeferredLines().Count);
        }

        [Fact]
        public void EveryAbsorbedTake_IsWritten_WithTheLedgerAfterIt()
        {
            FactionTuning t = TestSupport.Tuning();
            t.NpcCaptureWindowMinutes = 1440; t.NpcCaptureFloor = 1;
            WorldModel w = TestSupport.World();
            w.Tuning = t; w.UtcNow = T0;
            FactionState sprt = Npc("SPRT"), fctm = Npc("FCTM"), nbs = Player("NBS");
            var states = new[] { sprt, fctm, nbs };
            Node(w, "S1", "SPRT"); Node(w, "P1", "NBS", 100);

            w.CaptureNode("NBS", "S1");
            StationTakeLimit.Absorb(w, states, t);
            w.CaptureNode("FCTM", "P1");
            StationTakeLimit.Absorb(w, states, t);

            List<string> lines = w.DrainDeferredLines();
            Assert.Equal(2, lines.Count);
            Assert.Equal("STATION_TAKE NBS node=S1 from=SPRT destroyed=0 retake_by=SPRT taken=0 allowance=1 playerTook=1", lines[0]);
            Assert.Equal("STATION_TAKE NBS node=P1 by=FCTM destroyed=0 taken=1 allowance=1 playerTook=1", lines[1]);
        }

        [Fact]
        public void TheMusterThreat_NamesWhoseSightingItIs_AndWhetherThatIsAPartner()
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            FactionState fctm = Npc("FCTM"), sprt = Npc("SPRT");
            FactionState nbs = Player("NBS");
            fctm.PactWith.Add("SPRT"); sprt.PactWith.Add("FCTM");
            sprt.Sightings.Record("NBS", 250000, T0.AddHours(-1), FactionIntelEstimate.FleetWindow(w.Tuning));

            MusterThreat.Reading r = MusterThreat.Strongest(fctm, new[] { fctm, sprt, nbs }, w, w.Tuning);
            Assert.Equal("SPRT", r.SeenBy);
            Assert.Equal("FCTM MUSTER_THREAT target=NBS source=ally_sighting dps=250000 seen_by=SPRT pact=1",
                         FleetManager.MusterThreatLine(fctm, r));

            // A reading carried to a faction that is not the observer's partner reads pact=0: the leak.
            Assert.EndsWith(" seen_by=SPRT pact=0", FleetManager.MusterThreatLine(Npc("RVN"), r));

            // A source that is not a sighting carries no seen_by.
            var war = new MusterThreat.Reading { Dps = 10, PlayerTag = "NBS", Source = "war" };
            Assert.Equal("FCTM MUSTER_THREAT target=NBS source=war dps=10", FleetManager.MusterThreatLine(fctm, war));
        }

        [Fact]
        public void TheMusterRoster_SaysWhatTheDerivationDidAboutTheThreat()
        {
            WorldModel w = TestSupport.World();
            FactionTuning t = w.Tuning;
            t.WarMusterRatio = 1.5;
            FactionState fctm = Npc("FCTM");
            fctm.MusterThreatDps = 100000; fctm.MusterThreatTag = "NBS";

            // No Raid roster to raise: the muster can add nothing, and the line says why.
            Assert.False(FleetPlanner.MusterForWar(fctm, new List<FleetRoster>(), w, t));
            Assert.Equal("FCTM MUSTER_ROSTER target=NBS goal=150000 planned=0 added=0 raid_roster=0",
                         FleetManager.MusterRosterLine(fctm, t));
        }

        [Fact]
        public void ATradeInsideTheLossWindow_WritesTheAgeAndTheWindow_AndALiftWritesNothing()
        {
            FactionTuning t = TestSupport.Tuning();
            var loser = new FactionState { Tag = "IGSL" };
            loser.LastShipLossUtc["NBS"] = T0.AddHours(-47);
            var lines = new List<string>();

            Assert.False(Diplomacy.LiftFromTrade(loser, "NBS", 0.01, T0, t, lines.Add));
            Assert.Equal("TRADE_WARMTH_HELD IGSL partner=NBS lost_ago_s=169200 window_s=172800", Assert.Single(lines));

            Assert.True(Diplomacy.LiftFromTrade(loser, "NBS", 0.01, T0.AddHours(2), t, lines.Add));
            Assert.Single(lines);
        }

        [Fact]
        public void TheLossClock_IsWrittenWhenItStartsFromCold_NotOnEveryLoss()
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            var igsl = new FactionState { Tag = "IGSL" };
            var nbs = Player("NBS");
            var states = new List<FactionState> { igsl, nbs };
            var lines = new List<string>();

            w.RecordShipLoss("IGSL", "NBS");
            Diplomacy.ApplyIncidents(states, w, w.Tuning, lines.Add);
            w.UtcNow = T0.AddHours(1);
            w.RecordShipLoss("IGSL", "NBS");
            Diplomacy.ApplyIncidents(states, w, w.Tuning, lines.Add);
            string clock = Assert.Single(lines, l => l.StartsWith("SHIP_LOSS_CLOCK ", StringComparison.Ordinal));
            Assert.Equal("SHIP_LOSS_CLOCK IGSL by=NBS trade_window_s=172800 pact_window_s="
                         + ((long)w.Tuning.PactProposalQuietSeconds).ToString(), clock);

            // Past both windows the next loss starts it again.
            w.UtcNow = T0.AddHours(200);
            w.RecordShipLoss("IGSL", "NBS");
            Diplomacy.ApplyIncidents(states, w, w.Tuning, lines.Add);
            Assert.Equal(2, lines.Count(l => l.StartsWith("SHIP_LOSS_CLOCK ", StringComparison.Ordinal)));
        }

        [Fact]
        public void ABarredAlliance_IsWrittenOncePerLoss_WithTheAgeAndTheWindow()
        {
            WorldModel w = TestSupport.World();
            FactionTuning t = TestSupport.Tuning();
            var igsl = new FactionState { Tag = "IGSL" };
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            igsl.LastShipLossUtc["NBS"] = w.UtcNow.AddMinutes(-1);
            Assert.True(PlayerDiplomacy.Propose(nbs, igsl, DiplomacyVerb.Alliance, t, w.UtcNow).Done);
            var lines = new List<string>();

            Diplomacy.ProcessProposals(new List<FactionState> { igsl, nbs }, w, t, null, null, lines.Add);
            Diplomacy.ProcessProposals(new List<FactionState> { igsl, nbs }, w, t, null, null, lines.Add);

            Assert.False(Diplomacy.InPactWith(igsl, "NBS"));
            string line = Assert.Single(lines);
            Assert.Equal("ALLIANCE_BARRED IGSL partner=NBS outcome=unanswered lost_ago_s=60 window_s="
                         + ((long)t.PactProposalQuietSeconds).ToString(), line);
        }

        [Fact]
        public void ARecordedFight_IsWritten_AndAnNpcAttackerIsNot()
        {
            FactionTuning t = TestSupport.Tuning();
            FactionState npc = Npc("IGSL"), nbs = Player("NBS");
            var lines = new List<string>();
            Assert.True(NpcFleetSightings.RecordFought(npc, nbs, 90000, T0, t, lines.Add));
            Assert.False(NpcFleetSightings.RecordFought(npc, nbs, 1000, T0, t, lines.Add));    // a weaker one is not kept
            Assert.False(NpcFleetSightings.RecordFought(npc, Npc("FCTM"), 90000, T0, t, lines.Add));
            Assert.Equal(new[] { "SIGHTING_FOUGHT IGSL player=NBS dps=90000 recorded=1",
                                 "SIGHTING_FOUGHT IGSL player=NBS dps=1000 recorded=0" }, lines.ToArray());
        }

        // ---- a dispatch at a station a player took names its revanchism weight -----------------------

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

        [Theory]
        [InlineData("US", " retake_by=US revanche=0.50")]
        [InlineData("PARTNER", " retake_by=PARTNER revanche=0.20")]
        [InlineData(null, "")]
        public void ADispatchAtARetakeNode_NamesItsWeight(string retakeBy, string suffix)
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            w.PrefabCatalogue = new Cat();
            FactionTuning t = w.Tuning;
            t.FleetSpeedKmPerMin = 1200.0;
            t.NpcAttackStrengthShare = 0;
            SpatialNode home = Node(w, "HOME", "US");
            home.ShipStock["Gunship"] = 6;
            SpatialNode target = Node(w, "T1", "THEM", 10);
            target.RetakeBy = retakeBy;
            w.Graph.Connect("HOME", "T1");
            var us = new FactionState { Tag = "US", RngSeed = 1, PersonalityId = "factorum" };
            us.PactWith.Add("PARTNER");
            var log = new List<string>();
            PendingFleetAction fleet;
            var intent = new FactionIntent { Kind = ActionKind.Raid, TargetNodeId = "T1", TargetFactionTag = "THEM" };

            Assert.True(OffensiveDispatch.Dispatch(us, intent, w, t, immediate: false, prefabCatalogue: w.PrefabCatalogue,
                itemVolumes: null, itemMasses: null, blockedReports: null, log: log.Add, eventWriter: null,
                fleet: out fleet, targetDps: 1000, sizeToTarget: true));
            string dispatch = Assert.Single(log, l => l.StartsWith("FLEET_DISPATCH ", StringComparison.Ordinal));
            if (suffix.Length > 0) Assert.EndsWith(suffix, dispatch);
            else Assert.DoesNotContain("revanche=", dispatch);
        }
    }
}
