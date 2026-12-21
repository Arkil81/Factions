using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-702. A raid flies at no less than the losses its faction accepts -- what it stays in a fight
    /// for, its stance's break-off share -- and takes more hulls, when they are free, up to the size past which
    /// more save none (<see cref="CombatStrength.LeastLossDps"/>). Fixtures are RaidExpectedOutcomeTests': the
    /// N353 defence (four Alsvidr, sixteen Nagamaki) against FCTM's factorum squadron.</summary>
    public class RaidLossSizingTests
    {
        private static readonly RaidExpectedOutcomeTests.LiveBands Cat = new RaidExpectedOutcomeTests.LiveBands();

        private static DuelMatchup Matchup(List<WeaponBand> attack)
        {
            return new DuelMatchup
            {
                AttackerBands = attack,
                Attacker = TacticChoice.For(new FactionState { PersonalityId = "factorum" }, 2.9),
                Defender = TacticChoice.For(new FactionState { PersonalityId = "mercantile" }, 6.5),
            };
        }

        /// <summary>The duel checks break-off only while both sides stand, so a squadron that destroys the defence in
        /// the turn that strips it to 3 per cent is not broken off and read as a win -- the 227k raid in the sim that
        /// expected to lose 98 of 101. Below the share its stance stays in a fight to (factorum: 20 per cent) it is
        /// <c>pyrrhic</c>; at or above it, and without a matchup to read a stance from, it still prevails.</summary>
        [Fact]
        public void AWinThatLeavesLessThanTheStanceStaysFor_IsPyrrhic()
        {
            FactionTuning t = TestSupport.World().Tuning;
            List<WeaponBand> defence = RaidExpectedOutcomeTests.Bands(Cat, "Nagamaki", 4);
            DuelMatchup m = Matchup(RaidExpectedOutcomeTests.Bands(Cat, "DS_Factorum_RailDrone", 10));
            var node = new SpatialNode();
            var won = new ShipDuel.Result { AttackerRatio = 0.03, DefenderDestroyed = true };
            Assert.Equal("prevails", CombatStrength.ExpectedOutcome(won, defence, node, t));
            Assert.Equal("pyrrhic", CombatStrength.ExpectedOutcome(won, defence, node, t, m));
            Assert.Equal("prevails", CombatStrength.ExpectedOutcome(won, defence, node, t, null));
            won.AttackerRatio = TacticChoice.BreakOffLowFraction;
            Assert.Equal("prevails", CombatStrength.ExpectedOutcome(won, defence, node, t, m));
            m.Attacker = TacticChoice.For(new FactionState { PersonalityId = "mercantile" }, 6.5);   // kites, leaves at 50
            won.AttackerRatio = 0.4;
            Assert.Equal("pyrrhic", CombatStrength.ExpectedOutcome(won, defence, node, t, m));
        }

        /// <summary>At the gate: every size the commit gate admits ends the mean roll with at least the share the
        /// stance stays for.</summary>
        [Fact]
        public void TheGate_AdmitsNoSizeThatEndsBelowTheBreakOffShare()
        {
            FactionTuning t = TestSupport.World().Tuning;
            List<WeaponBand> attack = RaidExpectedOutcomeTests.Bands(Cat, "DS_FactorumCorvette", 16, "DS_Factorum_RailDrone", 12, "FactorumScout", 4);
            List<WeaponBand> defence = RaidExpectedOutcomeTests.Bands(Cat, "Alsvidr", 4, "Nagamaki", 16);
            DuelMatchup m = Matchup(attack);
            var node = new SpatialNode();
            double have = ShipPool.TotalDps(attack);
            int admitted = 0;
            for (double d = have; d < have * 64; d *= 1.05)
            {
                if (!CombatStrength.RaidCommits(defence, node, t, d, t.RaidSurvivalMargin, m)) continue;
                admitted++;
                Assert.True(CombatStrength.ExpectedDuel(defence, node, t, d, m).Value.AttackerRatio >= TacticChoice.BreakOffLowFraction);
            }
            Assert.True(admitted > 0);
        }

        /// <summary>Alsvidr's 2,000 m guns fire the first turn whatever is sent, so some hulls are lost at any
        /// size (the floor). The least-loss size reaches that floor; four times it loses the same; a little less
        /// loses more; and it is at least the commit bar.</summary>
        [Fact]
        public void PastTheLeastLossSize_MoreHullsSaveNone()
        {
            FactionTuning t = TestSupport.World().Tuning;
            List<WeaponBand> attack = RaidExpectedOutcomeTests.Bands(Cat, "DS_FactorumCorvette", 16, "DS_Factorum_RailDrone", 12, "FactorumScout", 4);
            List<WeaponBand> defence = RaidExpectedOutcomeTests.Bands(Cat, "Alsvidr", 4, "Nagamaki", 16);
            DuelMatchup m = Matchup(attack);
            var node = new SpatialNode();
            double have = ShipPool.TotalDps(attack);
            double hullDps = have / 32;
            Func<double, List<WeaponBand>> fixedDefence = d => defence;

            int floor = CombatStrength.LossFloor(fixedDefence, node, t, have, hullDps, t.RaidSurvivalMargin, m, false);
            Assert.True(floor > 0, "floor " + floor);
            double least = CombatStrength.LeastLossDps(fixedDefence, node, t, have, hullDps, t.RaidSurvivalMargin, m, false);
            Assert.False(double.IsInfinity(least));
            Assert.True(least >= CombatStrength.CommitDps(defence, node, t, have, t.RaidSurvivalMargin, m));
            Assert.Equal(floor, CombatStrength.ExpectedHullsLost(defence, node, t, least, hullDps, m));
            Assert.Equal(floor, CombatStrength.ExpectedHullsLost(defence, node, t, least * 4, hullDps, m));
            Assert.True(CombatStrength.ExpectedHullsLost(defence, node, t, least * 0.9, hullDps, m) > floor
                        || !CombatStrength.RaidCommits(defence, node, t, least * 0.9, t.RaidSurvivalMargin, m));
            // The search finds it from either side.
            Assert.Equal(least, CombatStrength.LeastLossDps(fixedDefence, node, t, least * 20, hullDps, t.RaidSurvivalMargin, m, false), 0);
        }

        /// <summary>Shields that take the first turn bring a large enough squadron home whole: the floor is zero and
        /// the least-loss size is the no-loss size.</summary>
        [Fact]
        public void WhereTheModelAllowsNoLoss_TheLeastLossSizeLosesNone()
        {
            FactionTuning t = TestSupport.World().Tuning;
            List<WeaponBand> attack = RaidExpectedOutcomeTests.Bands(Cat, "DS_FactorumCorvette", 16, "DS_Factorum_RailDrone", 12, "FactorumScout", 4);
            List<WeaponBand> defence = RaidExpectedOutcomeTests.Bands(Cat, "Nagamaki", 4);
            DuelMatchup m = Matchup(attack);
            m.AttackerShieldFraction = 1.0;
            var node = new SpatialNode();
            double have = ShipPool.TotalDps(attack);
            double hullDps = have / 32;
            Func<double, List<WeaponBand>> fixedDefence = d => defence;

            Assert.Equal(0, CombatStrength.LossFloor(fixedDefence, node, t, have, hullDps, t.RaidSurvivalMargin, m, false));
            double least = CombatStrength.LeastLossDps(fixedDefence, node, t, have, hullDps, t.RaidSurvivalMargin, m, false);
            Assert.Equal(0, CombatStrength.ExpectedHullsLost(defence, node, t, least, hullDps, m));
            Assert.True(CombatStrength.ExpectedHullsLost(defence, node, t, least * 0.8, hullDps, m) > 0
                        || !CombatStrength.RaidCommits(defence, node, t, least * 0.8, t.RaidSurvivalMargin, m));
        }

        /// <summary>With a pool far deeper than the least-loss size and the attack reserve holding half at home, the raid
        /// on the N353 defence takes everything the reserve lets go (operator, 2026-12-19: "take everything free"), not
        /// the least-loss size: what the gate sees is not all that answers.</summary>
        [Fact]
        public void WithHullsFree_TheRaidTakesEverythingTheReserveLetsGo()
        {
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = RaidExpectedOutcomeTests.Raid(out st, out owner, out origin, out target, alsvidr: 4, nagamaki: 16);
            world.Tuning.NpcAttackStrengthShare = 0.5;
            RaidExpectedOutcomeTests.Squadron(origin, corvettes: 16, drones: 2000, scouts: 4);
            double room = AttackReserve.Read(st, world, world.PrefabCatalogue, world.Tuning).RoomDps;
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);

            PendingFleetAction raid = Assert.Single(st.PendingFleets);
            string line = Assert.Single(log, l => l.StartsWith("FLEET_DISPATCH A"));
            double have = ShipPool.TotalDps(raid.WeaponBands);
            double leastLoss = double.Parse(Token(line, "leastLossDps"), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(have > leastLoss * 1.5, "have " + have + " leastLoss " + leastLoss);
            Assert.True(have <= room, "have " + have + " room " + room);
            Assert.True(have > room * 0.9, "have " + have + " room " + room);
        }

        /// <summary>Flown past the bar but short of the least-loss size, the raid still flies, and the raid roster is
        /// told it is too small: a shortfall at that target asking the least-loss strength.</summary>
        [Fact]
        public void BelowTheLeastLossSize_TheRaidStillFlies_AndTheRosterIsToldItIsShort()
        {
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = RaidExpectedOutcomeTests.Raid(out st, out owner, out origin, out target, alsvidr: 4, nagamaki: 16);
            RaidExpectedOutcomeTests.Squadron(origin, corvettes: 16, drones: 600, scouts: 4);
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);

            PendingFleetAction raid = Assert.Single(st.PendingFleets);
            string line = Assert.Single(log, l => l.StartsWith("FLEET_DISPATCH A"));
            double have = ShipPool.TotalDps(raid.WeaponBands);
            double leastLoss = double.Parse(Token(line, "leastLossDps"), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(leastLoss > have, "have " + have + " leastLoss " + leastLoss);
            Assert.True(RaidShortfall.Tracks(st, world.Tuning));
            RaidShortfallRecord r = Assert.Single(st.RaidShortfalls);
            Assert.Equal("node:MARK", r.Target);
            Assert.Equal(leastLoss, r.LeastLossDps, 0);
        }

        private static string Token(string line, string key)
        {
            int i = line.IndexOf(" " + key + "=", StringComparison.Ordinal);
            Assert.True(i >= 0, key + " missing from " + line);
            int s = i + key.Length + 2;
            int e = line.IndexOf(' ', s);
            return e < 0 ? line.Substring(s) : line.Substring(s, e - s);
        }

        // ---- hunts ---------------------------------------------------------------------------------

        /// <summary>A hunt's least-loss size takes its prey without a fight: the prey classes <c>weaker</c>, which
        /// the convoy encounter robs with no duel.</summary>
        [Fact]
        public void AHuntsLeastLossSize_RobsWithoutAFight()
        {
            FactionTuning t = TestSupport.World().Tuning;
            double least = HuntPolicy.LeastLossDps(10000, t);
            Assert.Equal("weaker", PendingFleetResolver.ClassifyConvoy(10000, least, t));
            Assert.NotEqual("weaker", PendingFleetResolver.ClassifyConvoy(10000, least * 0.99, t));
            Assert.True(least > 10000 * t.RaidOverwhelmMargin);
        }
    }
}
