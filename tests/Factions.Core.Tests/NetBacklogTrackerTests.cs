using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public sealed class NetBacklogTrackerTests
    {
        private const ulong A = 76561198000000001UL;
        private const ulong B = 76561198000000002UL;

        private static NetBacklogTracker.Sample Quiet(ulong id, string name = "Carol")
        {
            return new NetBacklogTracker.Sample
            {
                SteamId = id, Name = name,
                SessionKnown = true, SteamBytes = 512, SteamPackets = 1,
                ReplicationKnown = true, Unacked = 4, Dirty = 3, Replicables = 400,
            };
        }

        private static List<string> Step(NetBacklogTracker t, double now, params NetBacklogTracker.Sample[] samples)
        {
            var lines = new List<string>();
            t.OnSamples(now, samples, lines);
            return lines;
        }

        [Fact]
        public void AQuietPlayerWritesOnlyTheWindowLine_WithTheWindowsMaxima()
        {
            var t = new NetBacklogTracker();
            var all = new List<string>();
            for (int s = 0; s <= 10; s++)
            {
                NetBacklogTracker.Sample q = Quiet(A);
                if (s == 4) { q.SteamBytes = 20 * 1024; q.Streaming = 2; }   // under the threshold
                t.OnFrameGap(s, s == 6 ? 180 : 16);
                all.AddRange(Step(t, s, q));
            }

            Assert.Single(all);
            string w = all[0];
            Assert.StartsWith("NET_QUEUE steam=76561198000000001 name=Carol win=10s", w);
            Assert.Contains(" steamKB=0.5/20.0 ", w);
            Assert.Contains(" streaming=2 ", w);
            Assert.Contains(" maxGap=180ms", w);
        }

        [Fact]
        public void ABacklogIsOneEpisode_FromTheSampleItCrossesToTheFirstDrainedOne()
        {
            var t = new NetBacklogTracker();
            Assert.Empty(Step(t, 0, Quiet(A)));

            NetBacklogTracker.Sample big = Quiet(A);
            big.SteamBytes = 300 * 1024; big.SteamPackets = 260; big.Streaming = 1;
            List<string> start = Step(t, 1, big);
            Assert.Single(start);
            Assert.StartsWith("NET_BACKLOG_START steam=76561198000000001 name=Carol steamKB=300.0 pkts=260", start[0]);
            Assert.EndsWith(" priorStall=none", start[0]);

            big.SteamBytes = 600 * 1024;
            Assert.Empty(Step(t, 2, big));       // still in the episode: no line per sample

            List<string> end = Step(t, 3, Quiet(A));
            Assert.Single(end);
            Assert.StartsWith("NET_BACKLOG_END steam=76561198000000001 name=Carol secs=2 end=drained peakKB=600.0 peakPkts=260", end[0]);
            Assert.Contains(" peakStreaming=1 ", end[0]);
        }

        [Fact]
        public void AFrozenAckWindowIsABacklog_EvenWithSteamsQueueEmpty()
        {
            // State sync stopped by SE's ack window queues nothing in Steam: the transport layer reads
            // idle while the client receives no state at all.
            var t = new NetBacklogTracker();
            NetBacklogTracker.Sample frozen = Quiet(A);
            frozen.SteamBytes = 0; frozen.SteamPackets = 0;
            frozen.AckFrozen = true; frozen.Unacked = 249; frozen.Dirty = 900;

            List<string> lines = Step(t, 0, frozen);
            Assert.Single(lines);
            Assert.Contains(" steamKB=0.0 pkts=0 unacked=249 frozen=1 dirty=900 ", lines[0]);

            frozen.AckFrozen = false; frozen.Unacked = 70;   // still a second's acks behind
            Assert.Empty(Step(t, 1, frozen));
            List<string> end = Step(t, 2, Quiet(A));
            Assert.Contains(" frozenSecs=1 ", end.Single());
            Assert.Contains(" peakUnacked=249 ", end.Single());
        }

        [Fact]
        public void AfterAFrameStall_EveryPlayerIsWrittenEverySample_ForThirtySamples()
        {
            var t = new NetBacklogTracker();
            Step(t, 0, Quiet(A), Quiet(B, "X Fluffy"));
            t.OnFrameGap(0.4, 2400);

            var after = new List<string>();
            for (int s = 1; s <= 31; s++)
                after.AddRange(Step(t, s, Quiet(A), Quiet(B, "X Fluffy")).Where(l => l.StartsWith("NET_AFTER_STALL")));

            Assert.Equal(2 * NetBacklogTracker.FollowSamples, after.Count);
            Assert.StartsWith("NET_AFTER_STALL gap=2400ms t=+1s steam=76561198000000001 name=Carol", after[0]);
            Assert.Contains("name=X_Fluffy", after[1]);
            Assert.StartsWith("NET_AFTER_STALL gap=2400ms t=+30s", after[after.Count - 1]);
        }

        [Fact]
        public void AStallBelowTheThresholdIsNotFollowed()
        {
            var t = new NetBacklogTracker();
            t.OnFrameGap(0, NetBacklogTracker.StallMs - 1);
            Assert.DoesNotContain(Step(t, 1, Quiet(A)), l => l.StartsWith("NET_AFTER_STALL"));
        }

        [Fact]
        public void AnEpisodeNamesTheLargestStallInTheThirtySecondsBeforeIt_AndNotAnOlderOne()
        {
            var t = new NetBacklogTracker();
            t.OnFrameGap(0, 5000);       // too old by the time the backlog starts
            t.OnFrameGap(20, 900);
            t.OnFrameGap(25, 1500);
            Step(t, 31, Quiet(A));

            NetBacklogTracker.Sample big = Quiet(A);
            big.SteamBytes = 64 * 1024;
            string start = Step(t, 32, big).Single(l => l.StartsWith("NET_BACKLOG_START"));
            Assert.EndsWith(" priorStall=1500ms@-7s", start);
        }

        [Fact]
        public void APlayerWhoLeavesMidEpisodeClosesIt()
        {
            var t = new NetBacklogTracker();
            NetBacklogTracker.Sample big = Quiet(A);
            big.SteamBytes = 64 * 1024;
            Step(t, 0, big, Quiet(B));
            string end = Step(t, 4, Quiet(B)).Single(l => l.StartsWith("NET_BACKLOG_END"));
            Assert.Contains("steam=76561198000000001", end);
            Assert.Contains(" secs=4 end=left ", end);
        }

        [Fact]
        public void AnUnreadableLayerPrintsDashes_AndCannotStartAnEpisode()
        {
            var t = new NetBacklogTracker();
            var s = new NetBacklogTracker.Sample { SteamId = A, Name = "Carol", SteamBytes = 999999, Unacked = 249, AckFrozen = true };
            Assert.False(NetBacklogTracker.IsBacklogged(s));

            var all = new List<string>();
            for (int i = 0; i <= 10; i++) all.AddRange(Step(t, i, s));
            string w = all.Single();
            Assert.Contains(" steamKB=- pkts=- relay=- unacked=- frozenSecs=- ", w);
        }

        [Fact]
        public void TheWindowSumsWhatFactionsSentEachPlayer_AndTheAssemblyPastes()
        {
            var t = new NetBacklogTracker();
            var all = new List<string>();
            for (int s = 0; s <= 10; s++)
            {
                NetBacklogTracker.Sample a = Quiet(A);
                a.FactionsBytes = 2048; a.FactionsMessages = 3;
                NetBacklogTracker.Sample b = Quiet(B, "X Fluffy");
                if (s == 5) t.OnAssemblyPastes(4, 64);
                all.AddRange(Step(t, s, a, b));
            }
            string wa = all.Single(l => l.Contains("steam=76561198000000001"));
            string wb = all.Single(l => l.Contains("steam=76561198000000002"));
            Assert.Contains(" factionsKB=22.0 factionsMsgs=33 asmPastes=4 asmBlocks=64 ", wa);   // 11 samples in the first window
            Assert.Contains(" factionsKB=0.0 factionsMsgs=0 asmPastes=4 asmBlocks=64 ", wb);

            for (int s = 11; s <= 20; s++) all.AddRange(Step(t, s, Quiet(A), Quiet(B)));
            Assert.Contains(" asmPastes=0 asmBlocks=0 ", all[all.Count - 1]);
        }

        [Fact]
        public void AnEpisodeEndSaysHowMuchFactionsSentDuringIt()
        {
            var t = new NetBacklogTracker();
            NetBacklogTracker.Sample big = Quiet(A);
            big.SteamBytes = 200 * 1024; big.FactionsBytes = 50 * 1024;
            string start = Step(t, 0, big).Single();
            Assert.EndsWith(" factionsKB=50.0 priorStall=none", start);
            Step(t, 1, big);
            string end = Step(t, 2, Quiet(A)).Single();
            Assert.Contains(" factionsKB=100.0 ", end);
        }

        [Fact]
        public void ASampleIsDueOncePerSecond()
        {
            var t = new NetBacklogTracker();
            Assert.True(t.SampleDue(0));
            Step(t, 0, Quiet(A));
            Assert.False(t.SampleDue(0.99));
            Assert.True(t.SampleDue(1.0));
        }

        [Fact]
        public void ResetForgetsAnOpenEpisode()
        {
            var t = new NetBacklogTracker();
            NetBacklogTracker.Sample big = Quiet(A);
            big.SteamBytes = 64 * 1024;
            Step(t, 0, big);
            t.Reset();
            Assert.Empty(Step(t, 1, Quiet(A)));
        }
    }
}
