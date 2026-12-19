using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The stack-read schedule of one stall and the FACTIONS_STALL_STACK text. One tick is one
    /// millisecond here.</summary>
    public class StallStackTests
    {
        private static StallWatch Stuck(long enterAt, out long seq)
        {
            var w = new StallWatch(2000, 10000, 1000, new double[] { 10000, 30000 });
            w.Arm();
            w.Enter("base", enterAt - 1);
            w.Enter(StallWatch.Outside, enterAt);
            string s; double e;
            w.StackDue(enterAt, out seq, out s, out e);
            return w;
        }

        [Fact]
        public void No_stall_no_read()
        {
            long seq;
            var w = Stuck(1000, out seq);
            Assert.Equal(-1, seq);
            for (long t = 1250; t < 60000; t += 250)
            {
                w.Enter("base", t - 10);
                w.Enter(StallWatch.Outside, t - 5);
                w.Poll(t, 0);
                string s; double e;
                Assert.Equal(0, w.StackDue(t, out seq, out s, out e));
            }
        }

        [Fact]
        public void One_stall_reads_once_at_each_age_and_no_more()
        {
            long seq; string section; double elapsed;
            var w = Stuck(1000, out seq);
            var shots = new List<long>();
            for (long t = 1250; t <= 60000; t += 250)
            {
                w.Poll(t, 0);
                int shot = w.StackDue(t, out seq, out section, out elapsed);
                if (shot == 0) continue;
                shots.Add(t);
                Assert.Equal(shots.Count, shot);
                Assert.Equal(StallWatch.Outside, section);
                Assert.True(w.StillIn(seq));
            }
            Assert.Equal(new long[] { 11000, 31000 }, shots.ToArray());
            Assert.Equal(2, w.StackShots);
        }

        [Fact]
        public void The_next_stall_reads_again()
        {
            long seq; string section; double elapsed;
            var w = Stuck(1000, out seq);
            w.Poll(11000, 0);
            Assert.Equal(1, w.StackDue(11000, out seq, out section, out elapsed));
            long first = seq;
            w.Enter("base", 12000);
            Assert.False(w.StillIn(first));
            Assert.Equal(StallEventKind.End, w.Poll(12250, 0).Kind);
            Assert.Equal(0, w.StackDue(12250, out seq, out section, out elapsed));

            w.Enter("agent.relay", 12300);
            Assert.Equal(StallEventKind.Stall, w.Poll(14500, 0).Kind);
            Assert.Equal(0, w.StackDue(14500, out seq, out section, out elapsed));
            w.Poll(22300, 0);
            Assert.Equal(1, w.StackDue(22300, out seq, out section, out elapsed));
            Assert.Equal("agent.relay", section);
            Assert.Equal(10000, elapsed, 0);
        }

        /// <summary>A watchdog that was itself held past both ages takes one read, the later one.</summary>
        [Fact]
        public void A_late_poll_takes_one_read_not_two()
        {
            long seq; string section; double elapsed;
            var w = Stuck(1000, out seq);
            Assert.Equal(StallEventKind.Stall, w.Poll(3000, 0).Kind);
            w.Poll(40000, 0);
            Assert.Equal(2, w.StackDue(40000, out seq, out section, out elapsed));
            w.Poll(40250, 0);
            Assert.Equal(0, w.StackDue(40250, out seq, out section, out elapsed));
        }

        [Fact]
        public void Without_ages_nothing_is_ever_due()
        {
            var w = new StallWatch(2000, 10000, 1000);
            w.Arm();
            w.Enter("base", 1);
            w.Poll(5000, 0);
            long seq; string section; double elapsed;
            Assert.Equal(0, w.StackDue(60000, out seq, out section, out elapsed));
            Assert.Equal(0, w.StackShots);
        }

        [Fact]
        public void The_header_carries_the_discriminating_values_and_frames_follow()
        {
            string text = StallStack.Format("outside", 10012.4, 1, 2, "Running", "Wait/UserRequest", 0.84, "ok",
                new[] { "Sandbox.Engine.Networking.Foo.Send(Int64) [IL_0012]", "Sandbox.MySandboxGame.Update() [IL_0000]" });
            Assert.Equal("FACTIONS_STALL_STACK section=outside elapsedMs=10012 shot=1/2 managed=Running"
                         + " native=Wait/UserRequest suspendMs=0.8 frames=2 result=ok"
                         + "\n  at Sandbox.Engine.Networking.Foo.Send(Int64) [IL_0012]"
                         + "\n  at Sandbox.MySandboxGame.Update() [IL_0000]", text);
        }

        [Fact]
        public void A_failed_read_is_one_line()
        {
            Assert.Equal("FACTIONS_STALL_STACK section=bridge elapsedMs=30000 shot=2/2 managed=Running native=- suspendMs=0.0"
                         + " frames=0 result=failed:ThreadStateException",
                StallStack.Format("bridge", 30000, 2, 2, "Running", "-", 0, "failed:ThreadStateException", null));
        }

        [Fact]
        public void A_deep_stack_is_capped()
        {
            var frames = new List<string>();
            for (int i = 0; i < StallStack.MaxFrames + 5; i++) frames.Add("F" + i + "()");
            string text = StallStack.Format("outside", 10000, 1, 2, "Running", "Running", 1, "ok", frames);
            string[] lines = text.Split('\n');
            Assert.Equal(1 + StallStack.MaxFrames + 1, lines.Length);
            Assert.Contains(" frames=" + (StallStack.MaxFrames + 5) + " ", lines[0]);
            Assert.Equal("  ... 5 more", lines[lines.Length - 1]);
        }

        [Fact]
        public void A_frame_names_type_method_and_parameter_types()
        {
            List<string> frames = StallStack.Frames(Here(7));
            Assert.StartsWith("Factions.Core.Tests.StallStackTests.Here(Int32)", frames[0]);
            Assert.Empty(StallStack.Frames(null));
            Assert.Equal("<null>", StallStack.Frame(null));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static StackTrace Here(int unused)
        {
            return new StackTrace(false);
        }
    }
}
