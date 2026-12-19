using System;
using System.Globalization;
using System.Threading;

namespace Factions.Core
{
    /// <summary>
    /// Names the part of the Factions update a stalled game thread is in, while it is stalled.
    ///
    /// <para><b>Why.</b> Production Main froze for 26.7 s at 18:56:13Z on 2026-11-22. The hitch probe
    /// charged the frame to the Factions plugin, but on a Nexus agent nothing splits that plugin's
    /// update into parts, and the per-frame record only lands after the frame ends. A thread that is
    /// not the game thread can read which section the game thread last entered, and report it during
    /// the stall, including one spent waiting on a lock, a file or the network.</para>
    ///
    /// <para><b>Two threads.</b> The game thread calls <see cref="Enter"/> at each section boundary:
    /// three plain writes and one volatile one, no allocation, no lock. A watchdog thread calls
    /// <see cref="Poll"/> a few times a second and gets at most one <see cref="StallEvent"/> back.
    /// <see cref="Arm"/> and <see cref="Disarm"/> may be called from either.</para>
    ///
    /// <para><b>Reading the result.</b> A stall the watchdog only notices once it is long past the
    /// threshold, with a poll gap about as long, means the watchdog was stopped too: the whole
    /// process was suspended (a blocking collection, paging), not the game thread busy in a
    /// section. <c>gc2</c> carries the gen-2 collection count across the stall for the same
    /// question.</para>
    /// </summary>
    public sealed class StallWatch
    {
        /// <summary>The game thread is not inside the Factions update: SE, Torch or another plugin.</summary>
        public const string Outside = "outside";

        private readonly long _thresholdTicks;
        private readonly long _repeatTicks;
        private readonly double _msPerTick;
        private readonly long[] _stackAtTicks;

        // Written by the game thread only.
        private string _section = Outside;
        private long _sectionStart;
        private long _seq;
        private long _endSeq = -1;
        private long _endTicks;

        // Game thread only: the longest single section span since the last TakeFrameTop.
        private string _frameTopSection;
        private long _frameTopTicks;

        // Written by the watchdog, read by the game thread.
        private long _flaggedSeq = -1;

        // Written by Arm/Disarm. Polls report nothing until the game thread has entered a section
        // after the arm, so a stale boundary from before it cannot read as a stall.
        private long _armSeq = long.MaxValue;

        // The watchdog's own.
        private long _stuckSeq = -1;
        private long _stuckStart;
        private string _stuckSection;
        private long _lastReport;
        private int _gc2AtStuck;
        private long _lastPoll;
        private int _lastGc2;
        private int _stackShots;

        public StallWatch(double thresholdMs, double repeatMs, long ticksPerSecond)
            : this(thresholdMs, repeatMs, ticksPerSecond, null)
        {
        }

        /// <param name="stackAtMs">Ascending stall ages at which the watchdog reads the game thread's
        /// stack, once each per stall (see <see cref="StackDue"/>). Null or empty: never.</param>
        public StallWatch(double thresholdMs, double repeatMs, long ticksPerSecond, double[] stackAtMs)
        {
            _msPerTick = 1000.0 / ticksPerSecond;
            _thresholdTicks = (long)(thresholdMs / _msPerTick);
            _repeatTicks = (long)(repeatMs / _msPerTick);
            int n = stackAtMs == null ? 0 : stackAtMs.Length;
            _stackAtTicks = new long[n];
            for (int i = 0; i < n; i++) _stackAtTicks[i] = (long)(stackAtMs[i] / _msPerTick);
        }

        /// <summary>How many stack reads one stall can take.</summary>
        public int StackShots { get { return _stackAtTicks.Length; } }

        /// <summary>Watchdog, after <see cref="Poll"/> with the same <paramref name="now"/>: the 1-based
        /// number of the stack read due now in the stall in progress, or 0 (no stall, none due, or all
        /// taken). Each is due once per stall; when the poll arrives past several at once only the latest
        /// is returned and the earlier ones are spent, so one poll never takes two. The out values name
        /// the stall: <paramref name="stallSeq"/> for <see cref="StillIn"/>, its section, and its age.</summary>
        public int StackDue(long now, out long stallSeq, out string section, out double elapsedMs)
        {
            stallSeq = _stuckSeq;
            section = _stuckSection;
            elapsedMs = 0;
            if (_stuckSeq < 0 || _stackShots >= _stackAtTicks.Length) return 0;
            long age = now - _stuckStart;
            if (age < _stackAtTicks[_stackShots]) return 0;
            int shot = _stackShots + 1;
            while (shot < _stackAtTicks.Length && age >= _stackAtTicks[shot]) shot++;
            _stackShots = shot;
            elapsedMs = Ms(age);
            return shot;
        }

        /// <summary>Either thread: the game thread has not crossed a section boundary since the stall
        /// <paramref name="stallSeq"/> began. One volatile read, no allocation, no lock: safe to call
        /// while the game thread is suspended.</summary>
        public bool StillIn(long stallSeq)
        {
            return stallSeq >= 0 && Volatile.Read(ref _seq) == stallSeq;
        }

        /// <summary>Game thread: <paramref name="section"/> starts now. Pass string literals, so
        /// nothing is allocated.</summary>
        /// <summary>The section the game thread is in now.</summary>
        public string Section { get { return Volatile.Read(ref _section); } }

        public void Enter(string section, long now)
        {
            long s = _seq;
            string left = _section;
            long span = now - _sectionStart;
            if (span > _frameTopTicks && !string.Equals(left, Outside, StringComparison.Ordinal))
            {
                _frameTopTicks = span;
                _frameTopSection = left;
            }
            if (Volatile.Read(ref _flaggedSeq) == s)
            {
                _endTicks = now;
                Volatile.Write(ref _endSeq, s);
            }
            Volatile.Write(ref _sectionStart, now);
            Volatile.Write(ref _section, section);
            Volatile.Write(ref _seq, s + 1);
        }

        /// <summary>Game thread: the Factions section that held the game thread longest in one span
        /// since the previous call, and for how long; null and 0 when none ran. Resets. A section is
        /// counted once it is left, so call this after the update's closing <see cref="Outside"/>.</summary>
        public void TakeFrameTop(out string section, out double ms)
        {
            section = _frameTopSection;
            ms = section == null ? 0.0 : Ms(_frameTopTicks);
            _frameTopSection = null;
            _frameTopTicks = 0;
        }

        public void Arm()
        {
            Volatile.Write(ref _armSeq, Volatile.Read(ref _seq));
        }

        public void Disarm()
        {
            Volatile.Write(ref _armSeq, long.MaxValue);
        }

        /// <summary>Watchdog: what changed since the last poll. <paramref name="gc2"/> is the
        /// process's gen-2 collection count now.</summary>
        public StallEvent Poll(long now, int gc2)
        {
            bool first = _lastPoll == 0;
            long gap = first ? 0 : now - _lastPoll;
            int gc2Before = first ? gc2 : _lastGc2;
            _lastPoll = now;
            _lastGc2 = gc2;

            long s1 = Volatile.Read(ref _seq);
            string section = Volatile.Read(ref _section);
            long start = Volatile.Read(ref _sectionStart);
            long s2 = Volatile.Read(ref _seq);
            long armSeq = Volatile.Read(ref _armSeq);

            if (armSeq == long.MaxValue) { _stuckSeq = -1; return StallEvent.None; }

            if (_stuckSeq >= 0)
            {
                if (s1 == _stuckSeq && s2 == _stuckSeq)
                {
                    if (now - _lastReport < _repeatTicks) return StallEvent.None;
                    _lastReport = now;
                    return new StallEvent(StallEventKind.Ongoing, _stuckSection, Ms(now - _stuckStart), Ms(gap),
                                          gc2 - _gc2AtStuck, false);
                }
                bool exact = Volatile.Read(ref _endSeq) == _stuckSeq;
                long end = exact ? Volatile.Read(ref _endTicks) : now;
                var ended = new StallEvent(StallEventKind.End, _stuckSection, Ms(end - _stuckStart), Ms(gap),
                                           gc2 - _gc2AtStuck, exact);
                _stuckSeq = -1;
                return ended;
            }

            if (s1 != s2 || s1 <= armSeq) return StallEvent.None;
            if (now - start < _thresholdTicks) return StallEvent.None;

            _stuckSeq = s1;
            _stuckStart = start;
            _stuckSection = section;
            _lastReport = now;
            _gc2AtStuck = gc2Before;
            _stackShots = 0;
            // The game thread may already have left this section; then the end is the poll that sees it.
            Volatile.Write(ref _flaggedSeq, s1);
            return new StallEvent(StallEventKind.Stall, section, Ms(now - start), Ms(gap), gc2 - gc2Before, false);
        }

        private double Ms(long ticks)
        {
            return ticks * _msPerTick;
        }
    }

    public enum StallEventKind { None, Stall, Ongoing, End }

    public struct StallEvent
    {
        public static readonly StallEvent None = new StallEvent(StallEventKind.None, null, 0, 0, 0, false);

        public readonly StallEventKind Kind;
        public readonly string Section;
        /// <summary>Stall and Ongoing: how long the section has run. End: how long it ran.</summary>
        public readonly double Ms;
        /// <summary>Time since the watchdog's previous poll.</summary>
        public readonly double PollGapMs;
        /// <summary>Gen-2 collections since the last poll before the stall was seen.</summary>
        public readonly int Gc2;
        /// <summary>End only: the game thread stamped the moment it left the section. When false the
        /// end is the poll that saw it gone, up to one poll interval late.</summary>
        public readonly bool ExactEnd;

        public StallEvent(StallEventKind kind, string section, double ms, double pollGapMs, int gc2, bool exactEnd)
        {
            Kind = kind;
            Section = section;
            Ms = ms;
            PollGapMs = pollGapMs;
            Gc2 = gc2;
            ExactEnd = exactEnd;
        }

        /// <summary>The Torch log line; empty for <see cref="StallEventKind.None"/>.</summary>
        public string Format()
        {
            switch (Kind)
            {
                case StallEventKind.Stall:
                    return "FACTIONS_STALL section=" + Section + " elapsedMs=" + Ms.ToString("F0", CultureInfo.InvariantCulture)
                           + " pollGapMs=" + PollGapMs.ToString("F0", CultureInfo.InvariantCulture) + " gc2=+" + Gc2;
                case StallEventKind.Ongoing:
                    return "FACTIONS_STALL_ONGOING section=" + Section + " elapsedMs=" + Ms.ToString("F0", CultureInfo.InvariantCulture)
                           + " pollGapMs=" + PollGapMs.ToString("F0", CultureInfo.InvariantCulture) + " gc2=+" + Gc2;
                case StallEventKind.End:
                    return "FACTIONS_STALL_END section=" + Section + " ms=" + Ms.ToString("F0", CultureInfo.InvariantCulture)
                           + " end=" + (ExactEnd ? "exact" : "polled") + " pollGapMs=" + PollGapMs.ToString("F0", CultureInfo.InvariantCulture)
                           + " gc2=+" + Gc2;
                default:
                    return "";
            }
        }
    }
}
