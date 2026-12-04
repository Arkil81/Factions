using System;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class HitchLogTests
    {
        private static readonly DateTime At = new DateTime(2026, 12, 3, 18, 39, 21, 400, DateTimeKind.Utc);
        private static readonly string[] Names = { "gameUpdate", "sessionUpdate", "plugins" };

        private static HitchLog.Entry Frame(double ms, int secondsLater = 0)
        {
            return new HitchLog.Entry
            {
                Utc = At.AddSeconds(secondsLater), FrameMs = ms, Cause = "MyPhysics",
                SectionMs = new[] { ms - 2, ms - 10, 0.2 },
                ComponentsMs = ms - 20, TopComponent = "MyPhysics", TopComponentMs = ms - 40,
                PluginsMs = 4, TopPlugin = "FactionsPlugin", TopPluginMs = 3,
                EntityMs = 30, TopEntity = "MyCubeGrid", TopEntityMs = 12, TopEntityGrid = "[NPC] UNGD Haul",
                ParallelWallMs = 2, Gc0 = 1,
            };
        }

        [Fact]
        public void EmptyLogSaysNoneToShow()
        {
            string s = new HitchLog(8, Names).Format(10, 0, 100);
            Assert.Equal("serverperf hitches: 0 frames of 100 ms or more since boot, 0 held; none to show.", s);
        }

        [Fact]
        public void PrintsNewestFirstWithWhereTheFrameWent()
        {
            var log = new HitchLog(8, Names);
            log.Add(Frame(150));
            log.Add(Frame(1277, 5));
            string[] lines = log.Format(10, 0, 100).Split('\n');
            Assert.Equal(3, lines.Length);
            Assert.Equal("serverperf hitches: 2 frames of 100 ms or more since boot, 2 held; newest 2:", lines[0]);
            Assert.Equal("18:39:26.4Z 1277 ms, charged to MyPhysics | component MyPhysics 1237 of 1257"
                         + " | plugin FactionsPlugin 3 of 4 | entity MyCubeGrid 12 of 30 on [NPC] UNGD Haul"
                         + " | parallel wait 2 | gc 1/0/0 | sections gameUpdate 1275 sessionUpdate 1267", lines[1]);
            Assert.StartsWith("18:39:21.4Z 150 ms", lines[2]);
        }

        [Fact]
        public void MinMsFiltersAndTheHeaderCountsWhatMatched()
        {
            var log = new HitchLog(8, Names);
            log.Add(Frame(600));
            log.Add(Frame(120, 1));
            log.Add(Frame(900, 2));
            string[] lines = log.Format(1, 500, 100).Split('\n');
            Assert.Equal("serverperf hitches: 3 frames of 100 ms or more since boot, 3 held, 2 of them 500 ms or more; newest 1:", lines[0]);
            Assert.Equal(2, lines.Length);
            Assert.StartsWith("18:39:23.4Z 900 ms", lines[1]);
        }

        [Fact]
        public void OverwritesTheOldestPastCapacityAndKeepsTheTotal()
        {
            var log = new HitchLog(3, Names);
            for (int i = 0; i < 5; i++) log.Add(Frame(100 + i, i));
            Assert.Equal(3, log.Count);
            Assert.Equal(5, log.Total);
            var newest = log.Newest(10, 0);
            Assert.Equal(new[] { 104.0, 103.0, 102.0 }, newest.ConvertAll(e => e.FrameMs).ToArray());
        }

        [Fact]
        public void ScriptsAndMissingNamesAreHandled()
        {
            var log = new HitchLog(2, Names);
            HitchLog.Entry e = Frame(200);
            e.TopPlugin = null; e.TopEntityGrid = ""; e.ScriptMs = 40; e.TopScriptBlock = "PB Radar"; e.TopScriptMs = 35;
            log.Add(e);
            string row = log.Format(0, 0, 100).Split('\n')[1];
            Assert.Contains("| plugin none 3 of 4 |", row);
            Assert.Contains("| entity MyCubeGrid 12 of 30 | parallel wait", row);
            Assert.Contains("| scripts 40, top PB Radar 35 |", row);
        }

        [Fact]
        public void TheFactionsSectionFollowsThePluginWhenOneRan()
        {
            var log = new HitchLog(2, Names);
            HitchLog.Entry e = Frame(520);
            e.Cause = "Factions"; e.PluginsMs = 501; e.TopPluginMs = 501;
            e.FactionsSection = "agent.materialise.stations"; e.FactionsSectionMs = 487.4;
            log.Add(e);
            string row = log.Format(0, 0, 100).Split('\n')[1];
            Assert.Contains("| plugin FactionsPlugin 501 of 501 | factions agent.materialise.stations 487 | entity", row);
        }

        [Fact]
        public void NoFactionsSectionWritesNothing()
        {
            var log = new HitchLog(2, Names);
            log.Add(Frame(200));
            string row = log.Format(0, 0, 100).Split('\n')[1];
            Assert.DoesNotContain("| factions ", row);
            Assert.Contains("| plugin FactionsPlugin 3 of 4 | entity", row);
        }
    }
}
