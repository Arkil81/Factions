using System;
using System.Collections.Generic;
using System.Reflection;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-696: a commit gate predicts the other side's stance from what the asking NPC, or an active
    /// pact partner, has seen that side fight with, or neutral; never from the other side's learned memory or
    /// personality.</summary>
    public class ObservedTacticsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

        private static FightRecord Fight(string opponent, bool attacking, TacticArm atk, TacticArm def, DateTime at)
        {
            return new FightRecord
            {
                Utc = at, Kind = ActionKind.Raid, Attacking = attacking, OpponentTag = opponent,
                Tactic = new DuelTactic
                {
                    AttackerArm = atk, AttackerBreakOff = BreakOffLevel.Low,
                    DefenderArm = def, DefenderBreakOff = BreakOffLevel.High,
                },
            };
        }

        [Fact]
        public void NothingSeen_IsNeutral()
        {
            bool seen;
            DuelStance s = ObservedTactics.Predict(new FactionState { Tag = "A" }, null, "B", 3.0, out seen);
            Assert.False(seen);
            Assert.Equal(TacticArm.Standoff, s.Arm);
            Assert.Equal(BreakOffLevel.Mid, s.BreakOff);
            Assert.Equal(3.0, s.Mobility);
        }

        [Fact]
        public void TheOtherSideOfOurOwnFights_TheMostRecentWins()
        {
            var a = new FactionState { Tag = "A" };
            a.Fights.Add(Fight("B", true, TacticArm.Brawl, TacticArm.Kite, T0));                   // we attacked: B kited
            a.Fights.Add(Fight("B", false, TacticArm.AttackRun, TacticArm.Brawl, T0.AddHours(1))); // B attacked us
            a.Fights.Add(Fight("C", true, TacticArm.Brawl, TacticArm.Brawl, T0.AddHours(2)));      // someone else
            bool seen;
            DuelStance s = ObservedTactics.Predict(a, null, "B", 1.0, out seen);
            Assert.True(seen);
            Assert.Equal(TacticArm.AttackRun, s.Arm);
            Assert.Equal(BreakOffLevel.Low, s.BreakOff);

            a.Fights.RemoveAt(1);
            s = ObservedTactics.Predict(a, null, "B", 1.0, out seen);
            Assert.Equal(TacticArm.Kite, s.Arm);
            Assert.Equal(BreakOffLevel.High, s.BreakOff);
        }

        [Fact]
        public void AnAllysFightsAreShared_AStrangersAreNot()
        {
            var a = new FactionState { Tag = "A" };
            var c = new FactionState { Tag = "C" };
            c.Fights.Add(Fight("B", true, TacticArm.Brawl, TacticArm.Kite, T0));
            var states = new List<FactionState> { a, c };
            bool seen;
            Assert.Equal(TacticArm.Standoff, ObservedTactics.Predict(a, states, "B", 1.0, out seen).Arm);
            Assert.False(seen);
            a.PactWith.Add("C");
            Assert.Equal(TacticArm.Kite, ObservedTactics.Predict(a, states, "B", 1.0, out seen).Arm);
            Assert.True(seen);
        }

        private static WorldModel World(out FactionState a, out FactionState b, out SpatialNode target,
            out PendingFleetAction squadron, bool learning)
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            w.TacticLearning = learning;
            w.PrefabCatalogue = new RaidExpectedOutcomeTests.LiveBands();
            target = w.Graph.Add(new Vec3(4000, 0, 0), 0.6, "MARK");
            target.OwnerFactionTag = "B"; target.HoldStrength = 1.0; target.Radius = 40;
            target.ShipStock["Nagamaki"] = 4;
            a = new FactionState { Tag = "A", PersonalityId = "factorum" };
            b = new FactionState { Tag = "B", PersonalityId = "mercantile" };   // its own pick is Kite
            squadron = new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "A", ShipPrefabId = "DS_FactorumCorvette", ConvoySize = 4,
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 6000, RangeM = 800 } },
            };
            return w;
        }

        /// <summary>The raid gate: the defender B is mercantile and kites by its own pick, which the attacker has
        /// never seen, so it predicts neutral; once it has seen B brawl, it predicts Brawl. Both with tactic
        /// learning on and off.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void TheRaidGate_PredictsTheDefenderFromWhatTheAttackerSaw(bool learning)
        {
            FactionState a, b; SpatialNode target; PendingFleetAction squadron;
            WorldModel w = World(out a, out b, out target, out squadron, learning);
            var states = new List<FactionState> { a, b };
            DuelMatchup m = FleetManager.RaidMatchup(w, states, target, squadron, a, w.Tuning, null);
            Assert.Equal(TacticArm.Standoff, m.Defender.Arm);
            Assert.Equal(BreakOffLevel.Mid, m.Defender.BreakOff);

            a.Fights.Add(Fight("B", true, TacticArm.Brawl, TacticArm.Brawl, T0.AddHours(-1)));
            m = FleetManager.RaidMatchup(w, states, target, squadron, a, w.Tuning, null);
            Assert.Equal(TacticArm.Brawl, m.Defender.Arm);
            Assert.True(m.Defender.Mobility > 0);
        }

        /// <summary>The Guard gate, the other way round: the defender B predicts the raider A, a factorum,
        /// as neutral until it has seen A fight.</summary>
        [Fact]
        public void TheGuardGate_PredictsTheRaiderFromWhatTheDefenderSaw()
        {
            FactionState a, b; SpatialNode target; PendingFleetAction squadron;
            WorldModel w = World(out a, out b, out target, out squadron, true);
            var states = new List<FactionState> { a, b };
            squadron.TargetNodeId = "MARK";
            MethodInfo guardMatchup = typeof(FleetManager).GetMethod("GuardMatchup", BindingFlags.NonPublic | BindingFlags.Static);
            var m = (DuelMatchup)guardMatchup.Invoke(null, new object[] { w, states, target, squadron, b, new List<string> { "Nagamaki" } });
            Assert.Equal(TacticArm.Standoff, m.Attacker.Arm);

            b.Fights.Add(Fight("A", false, TacticArm.AttackRun, TacticArm.Kite, T0.AddHours(-1)));
            m = (DuelMatchup)guardMatchup.Invoke(null, new object[] { w, states, target, squadron, b, new List<string> { "Nagamaki" } });
            Assert.Equal(TacticArm.AttackRun, m.Attacker.Arm);
        }
    }
}
