using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Covers <see cref="RestartCountdown"/>, the restart that saves after its countdown and restarts only
    /// once that save has succeeded (FAC-676). The failure it exists for: a save issued with the countdown's
    /// first second is the last one to complete, so everything players do during the warning is lost.
    /// </summary>
    public class RestartCountdownTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 15, 19, 52, 9, DateTimeKind.Utc);

        /// <summary>Ticks once per <paramref name="stepMs"/> from T0 until the save step, collecting every step.</summary>
        private static List<KeyValuePair<double, RestartStep>> Run(RestartCountdown c, int stepMs, int limitSeconds)
        {
            var steps = new List<KeyValuePair<double, RestartStep>>();
            for (int ms = 0; ms <= (limitSeconds + 2) * 1000; ms += stepMs)
            {
                RestartStep s = c.Tick(T0.AddMilliseconds(ms));
                if (s.Kind != RestartStepKind.None) steps.Add(new KeyValuePair<double, RestartStep>(ms / 1000.0, s));
                if (s.Kind == RestartStepKind.Save) break;
            }
            return steps;
        }

        [Fact]
        public void TheSaveComesAtZeroAndNotBefore()
        {
            var c = new RestartCountdown();
            Assert.True(c.Start(T0, 300));

            List<KeyValuePair<double, RestartStep>> steps = Run(c, 16, 300);

            KeyValuePair<double, RestartStep> last = steps[steps.Count - 1];
            Assert.Equal(RestartStepKind.Save, last.Value.Kind);
            Assert.InRange(last.Key, 300.0, 300.05);
            Assert.Equal(1, steps.FindAll(s => s.Value.Kind == RestartStepKind.Save).Count);
            Assert.Equal(RestartCountdown.Phase.Saving, c.State);
        }

        [Fact]
        public void FiveMinutesAnnouncesEachMinuteThenTheLastTenSeconds()
        {
            var c = new RestartCountdown();
            c.Start(T0, 300);

            var texts = new List<string>();
            foreach (KeyValuePair<double, RestartStep> s in Run(c, 16, 300))
                if (s.Value.Kind == RestartStepKind.Announce) texts.Add(s.Value.Text);

            Assert.Equal(new[]
            {
                "Restarting server in 5 minutes.", "Restarting server in 4 minutes.",
                "Restarting server in 3 minutes.", "Restarting server in 2 minutes.",
                "Restarting server in 1 minute.",
                "Restarting server in 10 seconds.", "Restarting server in 9 seconds.",
                "Restarting server in 8 seconds.", "Restarting server in 7 seconds.",
                "Restarting server in 6 seconds.", "Restarting server in 5 seconds.",
                "Restarting server in 4 seconds.", "Restarting server in 3 seconds.",
                "Restarting server in 2 seconds.", "Restarting server in 1 second.",
            }, texts.ToArray());
        }

        [Theory]
        [InlineData(7200, "Restarting server in 2 hours.")]
        [InlineData(3600, "Restarting server in 1 hour.")]
        [InlineData(2700, "Restarting server in 45 minutes.")]
        [InlineData(900, "Restarting server in 15 minutes.")]
        [InlineData(600, "Restarting server in 10 minutes.")]
        [InlineData(540, "Restarting server in 9 minutes.")]
        [InlineData(60, "Restarting server in 1 minute.")]
        [InlineData(10, "Restarting server in 10 seconds.")]
        [InlineData(1, "Restarting server in 1 second.")]
        public void AnnouncedSecondsFollowTorchsCadence(int secondsLeft, string expected)
        {
            Assert.Equal(expected, RestartCountdown.Announcement(secondsLeft));
        }

        [Theory]
        [InlineData(5400)]   // 90 min: hourly only on the hour
        [InlineData(1200)]   // 20 min: quarter-hours only
        [InlineData(720)]    // 12 min: every minute starts at 10
        [InlineData(59)]
        [InlineData(11)]
        [InlineData(0)]
        public void OtherSecondsAnnounceNothing(int secondsLeft)
        {
            Assert.Null(RestartCountdown.Announcement(secondsLeft));
        }

        [Fact]
        public void ZeroSecondsSavesOnTheFirstTick()
        {
            var c = new RestartCountdown();
            c.Start(T0, 0);

            RestartStep s = c.Tick(T0);

            Assert.Equal(RestartStepKind.Save, s.Kind);
            Assert.Equal(RestartCountdown.SavingText, s.Text);
        }

        [Fact]
        public void AStalledFrameAnnouncesOnlyTheLatestSecond()
        {
            var c = new RestartCountdown();
            c.Start(T0, 30);
            Assert.Equal(RestartStepKind.None, c.Tick(T0.AddSeconds(1)).Kind);

            // One frame lands at 5.5 s left, having crossed 10..6.
            RestartStep s = c.Tick(T0.AddSeconds(24.5));

            Assert.Equal("Restarting server in 6 seconds.", s.Text);
            Assert.Equal(RestartStepKind.None, c.Tick(T0.AddSeconds(24.6)).Kind);
        }

        [Fact]
        public void AStallAcrossAnAnnouncedSecondStillAnnouncesIt()
        {
            var c = new RestartCountdown();
            c.Start(T0, 120);
            c.Tick(T0);                                   // "2 minutes"

            // From 61 s left straight to 58.5 s: 60 was crossed inside the stall.
            Assert.Equal(RestartStepKind.None, c.Tick(T0.AddSeconds(59)).Kind);
            RestartStep s = c.Tick(T0.AddSeconds(61.5));

            Assert.Equal("Restarting server in 1 minute.", s.Text);
        }

        [Fact]
        public void ASuccessfulSaveRestarts()
        {
            var c = new RestartCountdown();
            c.Start(T0, 0);
            c.Tick(T0);

            Assert.True(c.SaveFinished(true));
            Assert.False(c.Active);
        }

        [Fact]
        public void AFailedSaveDoesNotRestart()
        {
            var c = new RestartCountdown();
            c.Start(T0, 0);
            c.Tick(T0);

            Assert.False(c.SaveFinished(false));
            Assert.False(c.Active);
        }

        [Fact]
        public void CancellingDuringTheSaveStopsTheRestart()
        {
            var c = new RestartCountdown();
            c.Start(T0, 0);
            c.Tick(T0);

            Assert.True(c.Cancel());
            Assert.False(c.SaveFinished(true));
        }

        [Fact]
        public void CancellingStopsTheCountdown()
        {
            var c = new RestartCountdown();
            c.Start(T0, 60);

            Assert.True(c.Cancel());
            Assert.Equal(RestartStepKind.None, c.Tick(T0.AddSeconds(61)).Kind);
            Assert.False(c.Cancel());
        }

        [Fact]
        public void ASecondStartIsRefusedWhileOneRuns()
        {
            var c = new RestartCountdown();
            Assert.True(c.Start(T0, 60));
            Assert.False(c.Start(T0, 10));
            Assert.Equal(60, c.SecondsLeft(T0));
        }

        [Theory]
        [InlineData("300", true, 300)]
        [InlineData("0", true, 0)]
        [InlineData("86400", true, 86400)]
        [InlineData("86401", false, 0)]
        [InlineData("-5", false, 0)]
        [InlineData("5m", false, 0)]
        [InlineData("", false, 0)]
        public void SecondsParseAsAWholeNumberUpToADay(string text, bool ok, int expected)
        {
            int seconds;
            Assert.Equal(ok, RestartCountdown.TryParseSeconds(text, out seconds));
            Assert.Equal(expected, seconds);
        }
    }
}
