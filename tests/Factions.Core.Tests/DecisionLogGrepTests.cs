using System;
using System.Collections.Generic;
using System.IO;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class DecisionLogGrepTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "loggrep-" + Guid.NewGuid().ToString("N"));
        private static readonly DateTime Now = new DateTime(2026, 11, 29, 23, 30, 0, DateTimeKind.Local);

        public DecisionLogGrepTests() { Directory.CreateDirectory(_dir); }
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private void Day(DateTime day, params string[] lines)
        {
            File.WriteAllLines(Path.Combine(_dir, "Factions-" + day.ToString("yyyy-MM-dd") + ".log"), lines);
        }

        [Fact]
        public void TheCount_IsTheLastTokenOnlyWhenTextComesBeforeIt()
        {
            string text; int n;
            DecisionLogGrep.ParseArgs(new List<string> { "RAID_DISPATCHED", "5" }, out text, out n);
            Assert.Equal("RAID_DISPATCHED", text); Assert.Equal(5, n);
            DecisionLogGrep.ParseArgs(new List<string> { "owner=i77", "motive=Hostile" }, out text, out n);
            Assert.Equal("owner=i77 motive=Hostile", text); Assert.Equal(DecisionLogGrep.DefaultCount, n);
            DecisionLogGrep.ParseArgs(new List<string> { "42" }, out text, out n);
            Assert.Equal("42", text); Assert.Equal(DecisionLogGrep.DefaultCount, n);
            DecisionLogGrep.ParseArgs(new List<string> { "x", "100000" }, out text, out n);
            Assert.Equal(DecisionLogGrep.MaxCount, n);
            DecisionLogGrep.ParseArgs(new List<string>(), out text, out n);
            Assert.Null(text);
        }

        [Fact]
        public void TheLastMatches_ComeOldestFirst_ReachingBackIntoYesterday()
        {
            Day(Now.AddDays(-1), "23:50:00  SPRT RAID_DISPATCHED a", "23:55:00  other");
            Day(Now, "00:10:00  sprt raid_dispatched b", "00:20:00  other", "00:30:00  SPRT RAID_DISPATCHED c");

            List<string> two = DecisionLogGrep.Search(_dir, Now, "RAID_DISPATCHED", 2);
            Assert.Equal(new[] { "2026-11-29 00:10:00  sprt raid_dispatched b", "2026-11-29 00:30:00  SPRT RAID_DISPATCHED c" }, two);

            List<string> all = DecisionLogGrep.Search(_dir, Now, "RAID_DISPATCHED", 10);
            Assert.Equal(3, all.Count);
            Assert.StartsWith("2026-11-28 23:50:00", all[0]);
        }

        [Fact]
        public void AFileTheWriterHoldsOpen_IsStillRead()
        {
            string path = Path.Combine(_dir, "Factions-" + Now.ToString("yyyy-MM-dd") + ".log");
            using (var writer = new StreamWriter(path, true))
            {
                writer.WriteLine("00:01:00  RAID_MUSTERING x");
                writer.Flush();
                Assert.Single(DecisionLogGrep.Search(_dir, Now, "RAID_MUSTERING", 5));
            }
        }

        [Fact]
        public void NoFile_IsNoLines()
        {
            Assert.Empty(DecisionLogGrep.Search(_dir, Now, "x", 5));
            Assert.Empty(DecisionLogGrep.Search(Path.Combine(_dir, "missing"), Now, "x", 5));
        }
    }
}
