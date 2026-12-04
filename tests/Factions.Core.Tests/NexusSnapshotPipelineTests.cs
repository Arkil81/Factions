using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Snapshots prepared off the game thread: the newest wins, one preparation at a time,
    /// and an unreadable payload yields nothing.</summary>
    public sealed class NexusSnapshotPipelineTests
    {
        /// <summary>Runs nothing until the test releases it, so the test decides when a preparation ends.</summary>
        private sealed class HeldRunner
        {
            public readonly List<Func<PreparedNodeSnapshot>> Started = new List<Func<PreparedNodeSnapshot>>();
            private readonly List<TaskCompletionSource<PreparedNodeSnapshot>> _done = new List<TaskCompletionSource<PreparedNodeSnapshot>>();

            public Task<PreparedNodeSnapshot> Run(Func<PreparedNodeSnapshot> work)
            {
                Started.Add(work);
                var tcs = new TaskCompletionSource<PreparedNodeSnapshot>();
                _done.Add(tcs);
                return tcs.Task;
            }

            public void Finish(int i) { _done[i].SetResult(Started[i]()); }
        }

        private static byte[] Payload(long sequence, int nodes)
        {
            var g = new SpatialGraph();
            for (int i = 0; i < nodes; i++) g.Add(new Vec3(i * 100.0, 0, 0), 0.5, "N" + i.ToString("D3"));
            var factions = new List<FactionState> { new FactionState { Tag = "SPRT", PersonalityId = "pirate" } };
            return NexusNodeSnapshot.Build(g.Nodes.Values, factions, sequence).Encode();
        }

        [Fact]
        public void Prepare_BuildsWhatTheSwapNeeds()
        {
            byte[] bytes = Payload(7, 3);
            PreparedNodeSnapshot p = PreparedNodeSnapshot.Prepare(bytes, 50.0);

            Assert.NotNull(p);
            Assert.Equal(7, p.Snapshot.Sequence);
            Assert.Equal(3, p.Graph.Nodes.Count);
            Assert.NotNull(p.Index);
            Assert.False(p.Index.IsStaleFor(p.Graph));
            Assert.Single(p.Factions);
            Assert.Equal("SPRT", p.Factions[0].Tag);
            Assert.Equal(bytes.Length, p.Bytes);
        }

        [Fact]
        public void NothingIsReady_UntilThePreparationFinishes()
        {
            var runner = new HeldRunner();
            var pipeline = new NexusSnapshotPipeline(runner.Run);
            int bad;

            pipeline.Offer(Payload(1, 2), 50.0);
            Assert.Single(runner.Started);
            Assert.Null(pipeline.TakeReady(out bad));

            runner.Finish(0);
            PreparedNodeSnapshot p = pipeline.TakeReady(out bad);
            Assert.NotNull(p);
            Assert.Equal(1, p.Snapshot.Sequence);
            Assert.Null(pipeline.TakeReady(out bad));
            Assert.False(pipeline.Busy);
        }

        [Fact]
        public void ArrivalsDuringAPreparation_OnlyTheNewestIsPrepared()
        {
            var runner = new HeldRunner();
            var pipeline = new NexusSnapshotPipeline(runner.Run);
            int bad;

            pipeline.Offer(Payload(1, 2), 50.0);
            pipeline.Offer(Payload(2, 2), 50.0);
            pipeline.Offer(Payload(3, 2), 50.0);
            Assert.Single(runner.Started);            // one at a time
            Assert.Equal(1, pipeline.Superseded);     // 2 was replaced by 3 before it started

            runner.Finish(0);
            Assert.Equal(1, pipeline.TakeReady(out bad).Snapshot.Sequence);
            Assert.Equal(2, runner.Started.Count);    // 3 started as soon as 1 was taken

            runner.Finish(1);
            Assert.Equal(3, pipeline.TakeReady(out bad).Snapshot.Sequence);
            Assert.False(pipeline.Busy);
        }

        [Fact]
        public void AnUnreadablePayload_YieldsNothingAndReportsItsSize()
        {
            var runner = new HeldRunner();
            var pipeline = new NexusSnapshotPipeline(runner.Run);
            byte[] junk = { 1, 2, 3, 4, 5 };
            int bad;

            pipeline.Offer(junk, 50.0);
            runner.Finish(0);

            Assert.Null(pipeline.TakeReady(out bad));
            Assert.Equal(junk.Length, bad);
            Assert.Equal(1, pipeline.Unreadable);
        }

        [Fact]
        public void TheDefaultRunner_PreparesOffTheCallingThread()
        {
            var pipeline = new NexusSnapshotPipeline();
            pipeline.Offer(Payload(5, 4), 50.0);
            int bad;
            PreparedNodeSnapshot p = null;
            DateTime until = DateTime.UtcNow.AddSeconds(10);
            while (p == null && DateTime.UtcNow < until)
            {
                p = pipeline.TakeReady(out bad);
                if (p == null) System.Threading.Thread.Sleep(5);
            }
            Assert.NotNull(p);
            Assert.Equal(4, p.Graph.Nodes.Count);
        }
    }
}
