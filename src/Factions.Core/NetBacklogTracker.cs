using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>
    /// Turns once-a-second readings of each connected player's outgoing backlog into the
    /// <c>factions debug netq</c> lines. The host reads the numbers (Steam's session state and SE's
    /// per-client replication state); this decides what is written.
    ///
    /// <para><b>What it is for.</b> A block placed by a player is confirmed by a reliable event the
    /// server sends back to them. SE sends a grid entering a client's range as one reliable message of
    /// unbounded size, and state sync to a client pauses when the client's acknowledgements fall a
    /// full window behind. Either delays everything queued after it on that connection without moving
    /// the server's sim speed. Production players reported 10 s block placement on 2026-12-05 with
    /// Main at sim 1.0. Steam's bytes queued for send measures the first; the unacknowledged count and
    /// the freeze flag measure the second.</para>
    ///
    /// <para><b>Lines.</b> <c>NET_QUEUE</c>, per player every <see cref="WindowSeconds"/>: the window's
    /// maxima and the largest frame gap in it. <c>NET_BACKLOG_START</c> / <c>NET_BACKLOG_END</c>: a
    /// player crossing into and out of <see cref="IsBacklogged"/>, with the episode's peaks and the
    /// largest frame stall in the <see cref="PriorStallSeconds"/> before it started.
    /// <c>NET_AFTER_STALL</c>: every player, every sample, for <see cref="FollowSamples"/> samples
    /// after a frame gap of <see cref="StallMs"/> or more, to show whether replication recovers when
    /// the sim does. A further stall during the follow restarts it.</para>
    ///
    /// <para><b>Attribution.</b> <c>factionsKB</c> is what Factions itself sent the player over the
    /// client wire; <c>asmPastes</c>/<c>asmBlocks</c> count the grid-assembly chunks Factions pasted,
    /// which SE sends to every client holding the grid. Against <c>steamKB</c> they say how much of
    /// a backlog is ours.</para>
    /// </summary>
    public sealed class NetBacklogTracker
    {
        public const double SampleSeconds = 1.0;
        public const double WindowSeconds = 10.0;
        public const double StallMs = 500.0;
        public const int FollowSamples = 30;
        public const double PriorStallSeconds = 30.0;

        /// <summary>Steam bytes queued for send at or above which a player counts as backlogged.</summary>
        public const int BacklogBytes = 32 * 1024;

        /// <summary>Unacknowledged state-sync packets at or above which a player counts as backlogged:
        /// SE sends at most one per frame, so 60 is about a second of acknowledgements outstanding.
        /// SE stops state sync to the client at 249.</summary>
        public const int BacklogUnacked = 60;

        /// <summary>One player's reading. A false <see cref="SessionKnown"/> or
        /// <see cref="ReplicationKnown"/> means that layer could not be read, and its fields print as
        /// <c>-</c>.</summary>
        public struct Sample
        {
            public ulong SteamId;
            public string Name;

            public bool SessionKnown;
            public int SteamBytes;
            public int SteamPackets;
            public bool Relay;

            public bool ReplicationKnown;
            public int Unacked;
            public bool AckFrozen;
            public int Dirty;
            public int Streaming;
            public int Pending;
            public int Blocked;
            public int Replicables;

            /// <summary>Bytes and messages Factions handed SE for this player since the previous
            /// sample: the client wire, whatever the replication layer is doing.</summary>
            public int FactionsBytes;
            public int FactionsMessages;
        }

        private sealed class Player
        {
            public string Name;
            public Sample Last;

            // Window maxima.
            public int WinSteamBytes, WinSteamPackets, WinUnacked, WinDirty, WinStreaming, WinPending, WinBlocked;
            public int WinFrozenSamples;
            public long WinFactionsBytes;
            public int WinFactionsMessages;

            // The open episode, if any.
            public bool InEpisode;
            public double EpisodeStart;
            public int EpSteamBytes, EpSteamPackets, EpUnacked, EpDirty, EpStreaming;
            public int EpFrozenSamples;
            public long EpFactionsBytes;
            public string EpPriorStall;
        }

        private readonly Dictionary<ulong, Player> _players = new Dictionary<ulong, Player>();
        private readonly List<KeyValuePair<double, double>> _recentStalls = new List<KeyValuePair<double, double>>();
        private readonly List<ulong> _gone = new List<ulong>();

        private double _windowStart = double.NaN;
        private double _nextSample = double.NaN;
        private double _windowMaxGapMs;
        private int _windowAsmPastes, _windowAsmBlocks;

        private int _followLeft;
        private double _followGapMs;
        private double _followAt;

        public static bool IsBacklogged(Sample s)
        {
            if (s.SessionKnown && s.SteamBytes >= BacklogBytes) return true;
            if (s.ReplicationKnown && (s.AckFrozen || s.Unacked >= BacklogUnacked)) return true;
            return false;
        }

        /// <summary>Forgets everything, as when the trace is switched off.</summary>
        public void Reset()
        {
            _players.Clear();
            _recentStalls.Clear();
            _windowStart = double.NaN;
            _nextSample = double.NaN;
            _windowMaxGapMs = 0;
            _windowAsmPastes = _windowAsmBlocks = 0;
            _followLeft = 0;
        }

        /// <summary>Once per frame: the gap since the previous frame began.</summary>
        public void OnFrameGap(double now, double gapMs)
        {
            if (gapMs > _windowMaxGapMs) _windowMaxGapMs = gapMs;
            if (gapMs < StallMs) return;
            _recentStalls.Add(new KeyValuePair<double, double>(now, gapMs));
            _followLeft = FollowSamples;
            _followGapMs = gapMs;
            _followAt = now;
        }

        /// <summary>Grid-assembly chunks Factions pasted since the previous call: each is a reliable
        /// event SE sends to every client that has the grid.</summary>
        public void OnAssemblyPastes(int pastes, int blocks)
        {
            _windowAsmPastes += pastes;
            _windowAsmBlocks += blocks;
        }

        /// <summary>True when a sample is due; the host reads the players only then.</summary>
        public bool SampleDue(double now)
        {
            if (double.IsNaN(_nextSample)) return true;
            return now >= _nextSample;
        }

        /// <summary>One reading of every connected player. Lines to write are appended to
        /// <paramref name="lines"/>.</summary>
        public void OnSamples(double now, IList<Sample> samples, List<string> lines)
        {
            _nextSample = now + SampleSeconds;
            if (double.IsNaN(_windowStart)) _windowStart = now;
            PruneStalls(now);

            bool following = _followLeft > 0;
            var seen = new HashSet<ulong>();
            for (int i = 0; i < samples.Count; i++)
            {
                Sample s = samples[i];
                seen.Add(s.SteamId);
                Player p;
                if (!_players.TryGetValue(s.SteamId, out p))
                {
                    p = new Player();
                    _players.Add(s.SteamId, p);
                }
                p.Name = string.IsNullOrEmpty(s.Name) ? "-" : s.Name;
                p.Last = s;
                AccumulateWindow(p, s);
                Episode(now, s.SteamId, p, s, lines);
                if (following) lines.Add(AfterStallLine(now, s.SteamId, p, s));
            }

            _gone.Clear();
            foreach (KeyValuePair<ulong, Player> kv in _players)
                if (!seen.Contains(kv.Key)) _gone.Add(kv.Key);
            foreach (ulong id in _gone)
            {
                Player p = _players[id];
                if (p.InEpisode) lines.Add(EndLine(now, id, p, "left"));
                _players.Remove(id);
            }

            if (following) _followLeft--;

            if (now - _windowStart >= WindowSeconds - 1e-6)
            {
                foreach (KeyValuePair<ulong, Player> kv in _players)
                    lines.Add(WindowLine(now, kv.Key, kv.Value));
                foreach (Player p in _players.Values) ClearWindow(p);
                _windowStart = now;
                _windowMaxGapMs = 0;
                _windowAsmPastes = _windowAsmBlocks = 0;
            }
        }

        private static void AccumulateWindow(Player p, Sample s)
        {
            p.WinFactionsBytes += s.FactionsBytes;
            p.WinFactionsMessages += s.FactionsMessages;
            if (s.SessionKnown)
            {
                p.WinSteamBytes = Math.Max(p.WinSteamBytes, s.SteamBytes);
                p.WinSteamPackets = Math.Max(p.WinSteamPackets, s.SteamPackets);
            }
            if (s.ReplicationKnown)
            {
                p.WinUnacked = Math.Max(p.WinUnacked, s.Unacked);
                p.WinDirty = Math.Max(p.WinDirty, s.Dirty);
                p.WinStreaming = Math.Max(p.WinStreaming, s.Streaming);
                p.WinPending = Math.Max(p.WinPending, s.Pending);
                p.WinBlocked = Math.Max(p.WinBlocked, s.Blocked);
                if (s.AckFrozen) p.WinFrozenSamples++;
            }
        }

        private static void ClearWindow(Player p)
        {
            p.WinSteamBytes = p.WinSteamPackets = p.WinUnacked = p.WinDirty = 0;
            p.WinStreaming = p.WinPending = p.WinBlocked = p.WinFrozenSamples = 0;
            p.WinFactionsBytes = 0;
            p.WinFactionsMessages = 0;
        }

        private void Episode(double now, ulong id, Player p, Sample s, List<string> lines)
        {
            bool backlogged = IsBacklogged(s);
            if (backlogged && !p.InEpisode)
            {
                p.InEpisode = true;
                p.EpisodeStart = now;
                p.EpSteamBytes = p.EpSteamPackets = p.EpUnacked = p.EpDirty = p.EpStreaming = p.EpFrozenSamples = 0;
                p.EpFactionsBytes = 0;
                p.EpPriorStall = PriorStall(now);
                AccumulateEpisode(p, s);
                lines.Add(StartLine(id, p, s));
                return;
            }
            if (!p.InEpisode) return;
            if (backlogged)
            {
                AccumulateEpisode(p, s);
                return;
            }
            lines.Add(EndLine(now, id, p, "drained"));
            p.InEpisode = false;
        }

        private static void AccumulateEpisode(Player p, Sample s)
        {
            p.EpFactionsBytes += s.FactionsBytes;
            if (s.SessionKnown)
            {
                p.EpSteamBytes = Math.Max(p.EpSteamBytes, s.SteamBytes);
                p.EpSteamPackets = Math.Max(p.EpSteamPackets, s.SteamPackets);
            }
            if (s.ReplicationKnown)
            {
                p.EpUnacked = Math.Max(p.EpUnacked, s.Unacked);
                p.EpDirty = Math.Max(p.EpDirty, s.Dirty);
                p.EpStreaming = Math.Max(p.EpStreaming, s.Streaming);
                if (s.AckFrozen) p.EpFrozenSamples++;
            }
        }

        private void PruneStalls(double now)
        {
            int keep = 0;
            for (int i = 0; i < _recentStalls.Count; i++)
                if (now - _recentStalls[i].Key <= PriorStallSeconds) _recentStalls[keep++] = _recentStalls[i];
            _recentStalls.RemoveRange(keep, _recentStalls.Count - keep);
        }

        /// <summary>The largest frame stall in the lookback, as <c>ms@-Ns</c>, or <c>none</c>.</summary>
        private string PriorStall(double now)
        {
            double bestMs = 0, bestAt = 0;
            foreach (KeyValuePair<double, double> st in _recentStalls)
                if (st.Value > bestMs) { bestMs = st.Value; bestAt = st.Key; }
            if (bestMs <= 0) return "none";
            return F0(bestMs) + "ms@-" + F0(now - bestAt) + "s";
        }

        private static string StartLine(ulong id, Player p, Sample s)
        {
            var b = new StringBuilder("NET_BACKLOG_START");
            Who(b, id, p);
            Current(b, s);
            b.Append(" priorStall=").Append(p.EpPriorStall);
            return b.ToString();
        }

        private static string EndLine(double now, ulong id, Player p, string why)
        {
            var b = new StringBuilder("NET_BACKLOG_END");
            Who(b, id, p);
            b.Append(" secs=").Append(F0(now - p.EpisodeStart));
            b.Append(" end=").Append(why);
            b.Append(" peakKB=").Append(Kb(p.EpSteamBytes));
            b.Append(" peakPkts=").Append(p.EpSteamPackets);
            b.Append(" peakUnacked=").Append(p.EpUnacked);
            b.Append(" frozenSecs=").Append(F0(p.EpFrozenSamples * SampleSeconds));
            b.Append(" peakDirty=").Append(p.EpDirty);
            b.Append(" peakStreaming=").Append(p.EpStreaming);
            b.Append(" factionsKB=").Append(Kb(p.EpFactionsBytes));
            b.Append(" priorStall=").Append(p.EpPriorStall);
            return b.ToString();
        }

        private string AfterStallLine(double now, ulong id, Player p, Sample s)
        {
            var b = new StringBuilder("NET_AFTER_STALL gap=");
            b.Append(F0(_followGapMs)).Append("ms t=+").Append(F0(now - _followAt)).Append('s');
            Who(b, id, p);
            Current(b, s);
            return b.ToString();
        }

        private string WindowLine(double now, ulong id, Player p)
        {
            Sample s = p.Last;
            var b = new StringBuilder("NET_QUEUE");
            Who(b, id, p);
            b.Append(" win=").Append(F0(now - _windowStart)).Append('s');
            if (s.SessionKnown)
                b.Append(" steamKB=").Append(Kb(s.SteamBytes)).Append('/').Append(Kb(p.WinSteamBytes))
                 .Append(" pkts=").Append(s.SteamPackets).Append('/').Append(p.WinSteamPackets)
                 .Append(" relay=").Append(s.Relay ? 1 : 0);
            else
                b.Append(" steamKB=- pkts=- relay=-");
            if (s.ReplicationKnown)
                b.Append(" unacked=").Append(s.Unacked).Append('/').Append(p.WinUnacked)
                 .Append(" frozenSecs=").Append(F0(p.WinFrozenSamples * SampleSeconds))
                 .Append(" dirty=").Append(p.WinDirty)
                 .Append(" streaming=").Append(p.WinStreaming)
                 .Append(" pending=").Append(p.WinPending)
                 .Append(" blocked=").Append(p.WinBlocked)
                 .Append(" replicables=").Append(s.Replicables);
            else
                b.Append(" unacked=- frozenSecs=- dirty=- streaming=- pending=- blocked=- replicables=-");
            b.Append(" factionsKB=").Append(Kb(p.WinFactionsBytes)).Append(" factionsMsgs=").Append(p.WinFactionsMessages);
            b.Append(" asmPastes=").Append(_windowAsmPastes).Append(" asmBlocks=").Append(_windowAsmBlocks);
            b.Append(" maxGap=").Append(F0(_windowMaxGapMs)).Append("ms");
            return b.ToString();
        }

        private static void Who(StringBuilder b, ulong id, Player p)
        {
            b.Append(" steam=").Append(id.ToString(CultureInfo.InvariantCulture)).Append(" name=").Append(p.Name.Replace(' ', '_'));
        }

        private static void Current(StringBuilder b, Sample s)
        {
            if (s.SessionKnown)
                b.Append(" steamKB=").Append(Kb(s.SteamBytes)).Append(" pkts=").Append(s.SteamPackets);
            else
                b.Append(" steamKB=- pkts=-");
            if (s.ReplicationKnown)
                b.Append(" unacked=").Append(s.Unacked)
                 .Append(" frozen=").Append(s.AckFrozen ? 1 : 0)
                 .Append(" dirty=").Append(s.Dirty)
                 .Append(" streaming=").Append(s.Streaming)
                 .Append(" pending=").Append(s.Pending)
                 .Append(" blocked=").Append(s.Blocked);
            else
                b.Append(" unacked=- frozen=- dirty=- streaming=- pending=- blocked=-");
            b.Append(" factionsKB=").Append(Kb(s.FactionsBytes));
        }

        private static string Kb(long bytes)
        {
            return (bytes / 1024.0).ToString("F1", CultureInfo.InvariantCulture);
        }

        private static string F0(double v)
        {
            return v.ToString("F0", CultureInfo.InvariantCulture);
        }
    }
}
