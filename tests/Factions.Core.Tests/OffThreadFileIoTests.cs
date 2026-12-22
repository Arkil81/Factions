using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public sealed class OffThreadFileIoTests : IDisposable
    {
        private readonly string _dir;
        private readonly List<string> _warnings = new List<string>();

        public OffThreadFileIoTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "offthread-io-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        private OffThreadFileIo NewIo()
        {
            return new OffThreadFileIo((ex, msg) => { lock (_warnings) _warnings.Add(msg); }, "test file I/O");
        }

        private string P(string name) { return Path.Combine(_dir, name); }

        [Fact]
        public void A_stalled_disk_does_not_block_the_caller()
        {
            // The FAC-716 property: the worker held as a stalled disk would hold it, and every call
            // the game thread makes still returns at once.
            using (var stall = new ManualResetEventSlim(false))
            using (OffThreadFileIo io = NewIo())
            {
                io.BeforeBatch = () => stall.Wait(10000);
                File.WriteAllText(P("inbox.txt"), "status\n");
                io.ReplaceAtomically(P("players.json"), "{}");
                Thread.Sleep(50);   // let the worker take that batch and sit in the stall

                var clock = Stopwatch.StartNew();
                string ignored;
                for (int i = 0; i < 100; i++)
                {
                    io.ReplaceAtomically(P("players.json"), "{\"n\":" + i + "}");
                    io.Append(P("outbox.txt"), "line " + i + "\n");
                    io.RequestTake(P("inbox.txt"));
                    io.TryTake(P("inbox.txt"), out ignored);
                }
                clock.Stop();
                Assert.True(clock.ElapsedMilliseconds < 1000, "calls took " + clock.ElapsedMilliseconds + " ms behind a stalled worker");
                Assert.False(io.Flush(100));

                stall.Set();
                Assert.True(io.Flush(5000));
                Assert.Equal("{\"n\":99}", File.ReadAllText(P("players.json")));
            }
        }

        [Fact]
        public void A_replace_queued_behind_another_supersedes_it()
        {
            using (var stall = new ManualResetEventSlim(false))
            using (OffThreadFileIo io = NewIo())
            {
                int done = 0;
                io.BeforeBatch = () => stall.Wait(10000);
                io.Append(P("other.txt"), "x");   // occupies the worker
                Thread.Sleep(50);
                io.ReplaceAtomically(P("a.json"), "first", ok => Interlocked.Increment(ref done));
                io.ReplaceAtomically(P("a.json"), "second", ok => Interlocked.Increment(ref done));
                stall.Set();
                Assert.True(io.Flush(5000));
                Assert.Equal("second", File.ReadAllText(P("a.json")));
                Assert.Equal(1, done);
                Assert.False(File.Exists(P("a.json.tmp")));
            }
        }

        [Fact]
        public void A_replace_overwrites_an_existing_file_and_reports_success()
        {
            using (OffThreadFileIo io = NewIo())
            {
                File.WriteAllText(P("a.json"), "old");
                bool? outcome = null;
                io.ReplaceAtomically(P("a.json"), "new", ok => outcome = ok);
                Assert.True(io.Flush(5000));
                Assert.Equal("new", File.ReadAllText(P("a.json")));
                Assert.True(outcome);
            }
        }

        [Fact]
        public void A_swap_refused_for_access_rights_still_writes_the_file()
        {
            using (OffThreadFileIo io = NewIo())
            {
                File.WriteAllText(P("money.json"), "old");
                bool? outcome = null;
                io.SwapFile = (temp, path) => { throw new UnauthorizedAccessException("Access to the path is denied."); };
                io.ReplaceAtomically(P("money.json"), "new", ok => outcome = ok);
                Assert.True(io.Flush(5000));
                Assert.Equal("new", File.ReadAllText(P("money.json")));
                Assert.True(outcome);
                Assert.Empty(_warnings);
                Assert.False(File.Exists(P("money.json.tmp")));
            }
        }

        [Fact]
        public void A_swap_that_fails_for_another_reason_keeps_the_old_file()
        {
            using (OffThreadFileIo io = NewIo())
            {
                File.WriteAllText(P("money.json"), "old");
                bool? outcome = null;
                io.SwapFile = (temp, path) => { throw new IOException("The file is in use."); };
                io.ReplaceAtomically(P("money.json"), "new", ok => outcome = ok);
                Assert.True(io.Flush(5000));
                Assert.Equal("old", File.ReadAllText(P("money.json")));
                Assert.False(outcome);
                Assert.NotEmpty(_warnings);
            }
        }

        [Fact]
        public void A_failed_replace_reports_failure()
        {
            using (OffThreadFileIo io = NewIo())
            {
                bool? outcome = null;
                io.ReplaceAtomically(Path.Combine(_dir, "missing-dir", "a.json"), "x", ok => outcome = ok);
                Assert.True(io.Flush(5000));
                Assert.False(outcome);
                Assert.NotEmpty(_warnings);
            }
        }

        [Fact]
        public void Appends_land_in_the_order_they_were_made()
        {
            using (OffThreadFileIo io = NewIo())
            {
                for (int i = 0; i < 50; i++) io.Append(P("outbox.txt"), i + "\n");
                Assert.True(io.Flush(5000));
                string[] lines = File.ReadAllText(P("outbox.txt")).TrimEnd('\n').Split('\n');
                Assert.Equal(50, lines.Length);
                for (int i = 0; i < 50; i++) Assert.Equal(i.ToString(), lines[i]);
            }
        }

        [Fact]
        public void A_take_reads_and_consumes_the_file_once()
        {
            using (OffThreadFileIo io = NewIo())
            {
                File.WriteAllText(P("inbox.txt"), "save\nrestart\n");
                string text;
                Assert.False(io.TryTake(P("inbox.txt"), out text));
                io.RequestTake(P("inbox.txt"));
                Assert.True(io.Flush(5000));
                Assert.True(io.HasTaken);
                Assert.True(io.TryTake(P("inbox.txt"), out text));
                Assert.Equal("save\nrestart\n", text);
                Assert.False(File.Exists(P("inbox.txt")));
                Assert.False(io.HasTaken);

                io.RequestTake(P("inbox.txt"));
                Assert.True(io.Flush(5000));
                Assert.False(io.TryTake(P("inbox.txt"), out text));
            }
        }

        [Fact]
        public void Dispose_writes_what_was_queued()
        {
            OffThreadFileIo io = NewIo();
            io.ReplaceAtomically(P("money.json"), "final");
            io.Append(P("outbox.txt"), "RESTART: restarting.\n");
            io.Dispose(5000);
            Assert.Equal("final", File.ReadAllText(P("money.json")));
            Assert.Equal("RESTART: restarting.\n", File.ReadAllText(P("outbox.txt")));
        }
    }
}
