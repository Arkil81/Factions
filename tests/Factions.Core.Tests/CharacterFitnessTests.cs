using System;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Fitness outlives a death at a price, a reported death costs once, and food comes back at
    /// the death value or the floor exactly once.</summary>
    public class CharacterFitnessTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        private const ulong Alice = 76561198000000001UL;
        private const ulong Bob = 76561198000000002UL;
        private static readonly FitnessRules Rules = FitnessRules.From(new FactionTuning());
        private static readonly GearCatalogue Gear = GearCatalogue.Defaults();

        private static NexusFitnessAnswer Arrive(FitnessLedger l, double vanilla = 0, ulong steam = Alice)
        {
            bool changed;
            return FitnessDesk.Answer(new NexusFitnessAsk { Op = FitnessOp.Arrive, Steam = steam, Minutes = vanilla }, l, Rules, Gear, out changed);
        }

        private static NexusFitnessAnswer Active(FitnessLedger l, double minutes)
        {
            bool changed;
            NexusFitnessAnswer a = null;
            for (double left = minutes; left > 0; left -= 1)
                a = FitnessDesk.Answer(new NexusFitnessAsk { Op = FitnessOp.Active, Steam = Alice, Minutes = Math.Min(1, left) }, l, Rules, Gear, out changed);
            return a;
        }

        private static NexusFitnessAnswer Die(FitnessLedger l, double food, DateTime at)
        {
            bool changed;
            return FitnessDesk.Answer(new NexusFitnessAsk { Op = FitnessOp.Death, Steam = Alice, Food = food, Token = at.Ticks }, l, Rules, Gear, out changed);
        }

        [Fact]
        public void LevelsFollowVanillasCurveAndStopAtTheCap()
        {
            var l = new FitnessLedger();
            Assert.Equal(0, Active(l, 44).Level);
            Assert.Equal(1, Active(l, 1).Level);
            NexusFitnessAnswer full = Active(l, 400);
            Assert.Equal(5, full.Level);
            Assert.Equal(225, full.Minutes, 6);
        }

        [Fact]
        public void ADeathCostsTenPercentAndNoMore()
        {
            var l = new FitnessLedger();
            Active(l, 225);
            NexusFitnessAnswer a = Die(l, 1.0, T0);
            Assert.Equal(22.5, a.Lost, 6);
            Assert.Equal(202.5, a.Minutes, 6);
            Assert.Equal(4, a.Level);
        }

        [Fact]
        public void TheSameDeathReportedTwiceCostsOnce()
        {
            var l = new FitnessLedger();
            Active(l, 100);
            Die(l, 0.8, T0);
            NexusFitnessAnswer again = Die(l, 0.8, T0);
            Assert.Equal(0, again.Lost);
            Assert.Equal(90, again.Minutes, 6);
            Assert.Equal(81, Die(l, 0.8, T0.AddSeconds(30)).Minutes, 6);
        }

        [Theory]
        [InlineData(0.0, 0.5)]
        [InlineData(0.5, 0.5)]
        [InlineData(0.83, 0.83)]
        public void FoodReturnsAtTheDeathValueOrTheFloor(double died, double back)
        {
            var l = new FitnessLedger();
            Arrive(l);
            Die(l, died, T0);
            Assert.Equal(back, Arrive(l).Food.Value, 6);
            // The next character is a shard hop, not a respawn.
            Assert.Null(Arrive(l).Food);
        }

        [Fact]
        public void AFirstSpawnOwesNoFood()
        {
            NexusFitnessAnswer a = Arrive(new FitnessLedger());
            Assert.Null(a.Food);
            Assert.Equal(0, a.Level);
        }

        [Fact]
        public void DyingBeforeTheFoodWasSetDoesNotRefillIt()
        {
            var l = new FitnessLedger();
            Die(l, 0.6, T0);
            Die(l, 1.0, T0.AddSeconds(5));
            Assert.Equal(0.6, Arrive(l).Food.Value, 6);
        }

        [Fact]
        public void AVanillaLevelIsTakenOverOnceAndOnlyWithoutARecord()
        {
            var l = new FitnessLedger();
            Assert.Equal(3, Arrive(l, 140).Level);
            Assert.Equal(140, Arrive(l, 225).Minutes, 6);
            Die(l, 1, T0);
            Assert.Equal(126, Arrive(l, 0).Minutes, 6);
        }

        [Fact]
        public void TheLedgerSurvivesItsFileAndLeavesPhantomsOut()
        {
            var l = new FitnessLedger();
            Active(l, 100);
            Die(l, 0.7, T0);
            bool changed;
            FitnessDesk.Answer(new NexusFitnessAsk { Op = FitnessOp.Arrive, Steam = Bob, Phantom = true }, l, Rules, Gear, out changed);

            FitnessLedger read = FitnessLedger.FromJson(l.ToJson());
            Assert.Equal(1, read.PlayerCount);
            Assert.Equal(90, read.Find(Alice).Minutes, 6);
            // The file remembers which deaths counted.
            Assert.Equal(0, Die(read, 0.7, T0).Lost);
            Assert.Equal(0.7, Arrive(read).Food.Value, 6);
        }

        [Fact]
        public void AskAndAnswerSurviveTheRelay()
        {
            NexusFitnessAsk ask;
            Assert.True(NexusFitnessAsk.TryDecode(new NexusFitnessAsk { Id = 7, Op = FitnessOp.Death, Steam = Alice, Food = 0, Token = 99 }.Encode(), out ask));
            Assert.Equal(FitnessOp.Death, ask.Op);
            Assert.Equal(99, ask.Token);
            NexusFitnessAnswer answer;
            Assert.True(NexusFitnessAnswer.TryDecode(new NexusFitnessAnswer { Id = 7, Steam = Alice, Level = 2, Minutes = 100, Food = 0.5 }.Encode(), out answer));
            Assert.Equal(0.5, answer.Food);
            Assert.True(NexusFitnessAnswer.TryDecode(new NexusFitnessAnswer { Id = 8 }.Encode(), out answer));
            Assert.Null(answer.Food);
        }

        [Fact]
        public void TimeCountsUntilTheInputStopsForTheIdleWait()
        {
            var c = new ActivityClock(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15));
            DateTime t = T0;
            long signature = 0;
            for (int i = 0; i < 120; i++, t = t.AddSeconds(1)) c.Sample(++signature, false, false, t);
            for (int i = 0; i < 1200; i++, t = t.AddSeconds(1)) c.Sample(signature, false, false, t);
            Assert.True(c.Idle);
            // 119 s moving, then the 5 min wait.
            Assert.Equal(119 + 300, c.Pending.TotalSeconds, 0);
            c.Sample(signature, true, false, t);
            Assert.False(c.Idle);
        }

        [Fact]
        public void AnOpenTerminalWaitsLongerAndAGapCountsOnlyItsCap()
        {
            var c = new ActivityClock(TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15));
            c.Sample(1, false, true, T0);
            c.Sample(1, false, true, T0.AddMinutes(10));
            Assert.False(c.Idle);
            Assert.Equal(ActivityClock.MaxStep, c.Pending);
            c.Sample(1, false, true, T0.AddMinutes(16));
            Assert.True(c.Idle);
        }

        [Fact]
        public void PlayersReadTheirProgressAndWhatADeathCost()
        {
            Assert.Equal("Fitness level 2 of 5: 113 of 225 active minutes, 22 to the next level. Each death costs 10% of your minutes.",
                FitnessDesk.Describe(113, 2, 45, 0.10));
            Assert.Equal("Fitness level 5 of 5: 225 of 225 active minutes. Each death costs 10% of your minutes.",
                FitnessDesk.Describe(225, 5, 45, 0.10));
            Assert.Null(FitnessDesk.DeathNotice(new NexusFitnessAnswer { Lost = 0.4, Minutes = 4 }));
            Assert.Equal("Dying cost you 12 min of fitness. You keep 108 min, level 2 of 5.",
                FitnessDesk.DeathNotice(new NexusFitnessAnswer { Lost = 12, Minutes = 108, Level = 2 }));
        }
    }
}
