using System;
using System.Diagnostics;
using System.Threading;
using Factions.Core;
using NLog;

namespace Factions
{
    /// <summary>
    /// The thread that reads <see cref="StallWatch"/> while the game thread is stuck, and the markers
    /// the plugin's update calls at each section boundary.
    ///
    /// <para>Always on: it logs only when one section has held the game thread for
    /// <see cref="ThresholdMs"/>, which is a fault a player sees, so each line is one real event
    /// (operator, 2026-11-22, after a 26.7 s freeze on production Main that nothing could split).
    /// <c>outside</c> stalls are SE, Torch or another plugin, a world save among them.</para>
    ///
    /// <para><b>The stack of a long stall.</b> At <see cref="StackAtMs"/> into one stall (10 s, then 30 s)
    /// the watchdog suspends the game thread, reads its managed stack, resumes it, and logs
    /// <c>FACTIONS_STALL_STACK</c> at WARN as one multi-line entry (<see cref="StallStack"/>). FAC-688:
    /// production Main froze for 41-42 s with <c>section=outside</c> and nothing named the frame. Two reads
    /// a stall apart tell one blocking call (the same innermost frames both times, <c>native=Wait/...</c>)
    /// from a loop (different frames, <c>native=Running</c>). Unconditional, not behind
    /// <c>factions debug</c>: per docs/logging-conventions.md it is a production line, at most two
    /// entries per stall of 10 s or more, and such a stall is already a fault every player on the
    /// server sees. With no stall it costs one comparison per poll.</para>
    ///
    /// <para><b>Suspending the game thread.</b> <c>Thread.Suspend</c>, <c>new StackTrace(thread, false)</c>
    /// and <c>Thread.Resume</c> are deprecated but are the only managed way to read another thread's stack
    /// on net48; Torch's own watchdog does the same at its tick timeout. The thread may be suspended
    /// holding any lock (NLog's, a collection's, the type loader's), so between Suspend and Resume this
    /// does nothing but the stack walk: no logging, no locks, no formatting. Resume is in a finally.
    /// File info is not requested, so no symbol reader is loaded while it is suspended.</para>
    /// </summary>
    internal static class StallWatchdog
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);

        internal const double ThresholdMs = 2000, RepeatMs = 10000;
        private const int PollMs = 250;

        /// <summary>Stall ages at which the game thread's stack is read, once each per stall.</summary>
        internal static readonly double[] StackAtMs = { 10000, 30000 };

        private static readonly StallWatch Watch = new StallWatch(ThresholdMs, RepeatMs, Stopwatch.Frequency, StackAtMs);
        private static Thread _thread;
        private static volatile Thread _gameThread;
        private static volatile int _gameNativeId;
        private static volatile bool _stop;
        private static int _failures;

        /// <summary>Game thread: <paramref name="section"/> starts now. String literals only.</summary>
        internal static void Enter(string section)
        {
            Watch.Enter(section, Stopwatch.GetTimestamp());
        }

        /// <summary>Game thread, every frame: records which thread the stack reads suspend. A reference
        /// compare when nothing changed.</summary>
        internal static void BindGameThread()
        {
            Thread t = Thread.CurrentThread;
            if (ReferenceEquals(t, _gameThread)) return;
            _gameNativeId = ThreadStateSampler.GetCurrentThreadId();
            _gameThread = t;
        }

        /// <summary>Game thread: the section now, for a callee that names its own steps and then hands the
        /// frame back with <see cref="Enter"/>. It is always one a caller entered as a literal.</summary>
        internal static string Current { get { return Watch.Section; } }

        /// <summary>Game thread: the longest Factions section since the last call (see
        /// <see cref="StallWatch.TakeFrameTop"/>); resets.</summary>
        internal static void TakeFrameTop(out string section, out double ms)
        {
            Watch.TakeFrameTop(out section, out ms);
        }

        internal static void Start()
        {
            if (_thread != null) return;
            _stop = false;
            _thread = new Thread(Run) { IsBackground = true, Name = "Factions stall watchdog", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
            Log.Info("STALL_WATCHDOG started thresholdMs=" + ThresholdMs + " repeatMs=" + RepeatMs + " pollMs=" + PollMs
                     + " stackAtMs=" + string.Join(",", StackAtMs));
        }

        internal static void Stop()
        {
            Thread t = _thread;
            if (t == null) return;
            _stop = true;
            Watch.Disarm();
            t.Join(2 * PollMs);
            _thread = null;
        }

        /// <summary>From session load: polls report from the next section boundary on.</summary>
        internal static void Arm()
        {
            Watch.Arm();
        }

        /// <summary>From session unload: loading and unloading are not stalls.</summary>
        internal static void Disarm()
        {
            Watch.Disarm();
        }

        private static void Run()
        {
            while (!_stop)
            {
                Thread.Sleep(PollMs);
                try
                {
                    long now = Stopwatch.GetTimestamp();
                    StallEvent e = Watch.Poll(now, GC.CollectionCount(2));
                    if (e.Kind != StallEventKind.None) Log.Warn(e.Format());
                    long seq; string section; double elapsedMs;
                    int shot = Watch.StackDue(now, out seq, out section, out elapsedMs);
                    if (shot > 0) Log.Warn(ReadStack(shot, seq, section, elapsedMs));
                }
                catch (Exception ex)
                {
                    if (++_failures <= 3) Log.Warn(ex, "Stall watchdog poll failed.");
                }
            }
        }

#pragma warning disable 618 // Thread.Suspend/Resume, StackTrace(Thread, bool): deprecated; see the class comment.
        private static string ReadStack(int shot, long seq, string section, double elapsedMs)
        {
            Thread t = _gameThread;
            if (t == null)
                return StallStack.Format(section, elapsedMs, shot, Watch.StackShots, "-", "-", 0, "noThread", null);

            // Read before suspending: both allocate, and Process.Threads takes locks.
            string managed = t.ThreadState.ToString().Replace(", ", "|");
            string native = ThreadStateSampler.Read(_gameNativeId) ?? "-";

            StackTrace trace = null;
            Exception failure = null;
            bool suspended = false, moved = false;
            long t0 = Stopwatch.GetTimestamp(), t1;
            try
            {
                t.Suspend();
                suspended = true;
                // Suspended: no logging, locking or formatting until Resume.
                if (Watch.StillIn(seq)) trace = new StackTrace(t, false);
                else moved = true;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                if (suspended)
                {
                    try { t.Resume(); }
                    catch (ThreadStateException) { }   // already running: someone else resumed it
                }
                t1 = Stopwatch.GetTimestamp();
            }

            string result = failure != null ? "failed:" + failure.GetType().Name : moved ? "moved" : "ok";
            double suspendMs = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
            return StallStack.Format(section, elapsedMs, shot, Watch.StackShots, managed, native, suspendMs, result,
                                     StallStack.Frames(trace));
        }
#pragma warning restore 618
    }
}
