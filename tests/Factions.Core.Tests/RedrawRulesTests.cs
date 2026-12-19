using System.Collections.Generic;
using FactionsUI.Redraw;
using Xunit;

namespace Factions.Core.Tests
{
    public class RedrawRulesTests
    {
        [Fact]
        public void SettleGate_WaitsForQuiet_ThenFiresOnce()
        {
            var gate = new SettleGate();
            Assert.Null(gate.Observe(0, 0, 5));

            gate.Arm(RedrawTrigger.Spawned, 10);
            Assert.Null(gate.Observe(11, 2, 5));   // still streaming
            Assert.Null(gate.Observe(12, 0, 9));   // grids still arriving
            Assert.Null(gate.Observe(14, 0, 9));
            Assert.Equal(RedrawTrigger.Spawned, gate.Observe(15, 0, 9));
            Assert.Null(gate.Observe(16, 0, 9));
        }

        [Fact]
        public void SettleGate_FiresAtTheCap_WhenLoadingNeverStops()
        {
            var gate = new SettleGate();
            gate.Arm(RedrawTrigger.Spawned, 0);
            for (int s = 1; s < SettleGate.MaxWaitSeconds; s++) Assert.Null(gate.Observe(s, 1, s));
            Assert.Equal(RedrawTrigger.Spawned, gate.Observe(SettleGate.MaxWaitSeconds, 1, 999));
        }

        [Fact]
        public void SettleGate_NewCharacterAfterASwitch_KeepsTheSwitchAndWaitsAgain()
        {
            var gate = new SettleGate();
            gate.Arm(RedrawTrigger.ServerSwitch, 0);
            gate.Observe(1, 0, 3);
            gate.Arm(RedrawTrigger.Spawned, 2);
            Assert.Null(gate.Observe(4, 0, 3));
            Assert.Equal(RedrawTrigger.ServerSwitch, gate.Observe(7, 0, 3));
        }

        [Fact]
        public void UndrawnWatch_LeavesAGridThatIsStillBuildingItsMesh()
        {
            var watch = new UndrawnWatch();
            Assert.Equal(UndrawnWatch.Verdict.None, watch.Observe(1, true, 0, out _));
            Assert.Equal(UndrawnWatch.Verdict.None, watch.Observe(1, true, 4, out _));
            Assert.Equal(UndrawnWatch.Verdict.None, watch.Observe(1, false, 5, out _));
            Assert.Equal(0, watch.Count);
        }

        [Fact]
        public void UndrawnWatch_RebuildsUpToTheCap_ThenGivesUpOnce()
        {
            var watch = new UndrawnWatch();
            var seen = new List<UndrawnWatch.Verdict>();
            int last = 0;
            for (int s = 0; s < 120; s++)
            {
                UndrawnWatch.Verdict v = watch.Observe(1, true, s, out int attempts);
                if (v == UndrawnWatch.Verdict.None) continue;
                seen.Add(v);
                last = attempts;
            }
            Assert.Equal(new[]
            {
                UndrawnWatch.Verdict.Rebuild, UndrawnWatch.Verdict.Rebuild, UndrawnWatch.Verdict.Rebuild,
                UndrawnWatch.Verdict.GaveUp
            }, seen);
            Assert.Equal(UndrawnWatch.MaxAttempts, last);
        }

        [Fact]
        public void UndrawnWatch_ReportsARecovery_AndForgetsGridsThatLeave()
        {
            var watch = new UndrawnWatch();
            watch.Observe(1, true, 0, out _);
            watch.Observe(2, true, 0, out _);
            Assert.Equal(UndrawnWatch.Verdict.Rebuild, watch.Observe(1, true, 6, out int attempt));
            Assert.Equal(1, attempt);
            Assert.Equal(UndrawnWatch.Verdict.Recovered, watch.Observe(1, false, 7, out _));

            watch.Prune(new HashSet<long> { 1 });
            Assert.Equal(0, watch.Count);
        }

        [Fact]
        public void RedrawQueue_TakesNearestFirst_EachOnce()
        {
            var queue = new RedrawQueue();
            Assert.True(queue.Add(1, 300, RedrawTrigger.Key));
            Assert.True(queue.Add(2, 20, RedrawTrigger.Key));
            Assert.True(queue.Add(3, 100, RedrawTrigger.Key));
            Assert.False(queue.Add(3, 100, RedrawTrigger.NothingDrawn, 2));

            Assert.Equal(2, queue.Take().Id);
            RedrawQueue.Item third = queue.Take();
            Assert.Equal(3, third.Id);
            Assert.Equal(RedrawTrigger.Key, third.Trigger);
            Assert.Equal(2, third.Attempt);
            Assert.Equal(1, queue.Take().Id);
            Assert.Null(queue.Take());
        }
    }
}
