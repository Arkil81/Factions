using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Traffic control's spawn rate: near each player, at most one civilian ship starts spawning per
    /// <see cref="IntervalSeconds"/>. A ship refused for the rate stays abstract and flies its errand
    /// on schedule, so the trade still happens; the player sees fewer of the ships leaving a busy
    /// station.
    ///
    /// <para><b>Why.</b> The presence budget prices a ship by what it costs to keep flying, and a
    /// departing hauler is cheap to fly (a Cepheus TX-80 at 0.135 ms against 7 ms of headroom), so
    /// the budget always fits the next one. What it does not price is the spawn: about 435 blocks
    /// assembled over several frames, then disassembled when the ship leaves range two minutes later.
    /// On 2026-12-04 a player at EXP's hub N570 on Main had 157 hulls assembled in 15 minutes, an
    /// assembly running about half the time (FAC-589).</para>
    ///
    /// <para><b>Who it applies to.</b> Only what the plan admits from abstract: departures, passing
    /// traffic and miners. A ship coming in to dock at a station a player is at, and a queued arrival
    /// holding at its slot, are what the station queue exists to show, and are not limited.</para>
    ///
    /// <para><b>Neighbourhoods.</b> A spawn near several players is seen by all of them, so it is
    /// allowed only when every one of them is past the interval, and counts against each.</para>
    ///
    /// <para><b>Grants.</b> A ship granted a spawn keeps the grant for one interval, so the plans
    /// between its admission and its spawn starting do not charge it again.</para>
    /// </summary>
    public sealed class TrafficSpawnRate
    {
        /// <summary>Seconds between civilian spawns near one player; 0 or less turns the limit off.</summary>
        public double IntervalSeconds;

        private readonly Dictionary<string, DateTime> _lastByParty = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> _granted = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly List<string> _scratch = new List<string>();

        public TrafficSpawnRate(double intervalSeconds)
        {
            IntervalSeconds = intervalSeconds;
        }

        public bool Enabled { get { return IntervalSeconds > 0; } }

        /// <summary>Whether the fleet <paramref name="key"/> may start spawning near
        /// <paramref name="parties"/> now; true charges it to each of them.</summary>
        public bool TryTake(string key, IList<string> parties, DateTime now)
        {
            if (!Enabled) return true;
            DateTime at;
            if (key != null && _granted.TryGetValue(key, out at) && (now - at).TotalSeconds < IntervalSeconds) return true;
            if (parties != null)
                for (int i = 0; i < parties.Count; i++)
                    if (_lastByParty.TryGetValue(parties[i] ?? "", out at) && (now - at).TotalSeconds < IntervalSeconds)
                        return false;
            if (parties != null)
                for (int i = 0; i < parties.Count; i++)
                    _lastByParty[parties[i] ?? ""] = now;
            if (key != null) _granted[key] = now;
            return true;
        }

        /// <summary>Drops grants and player stamps older than an interval. Once a plan.</summary>
        public void Prune(DateTime now)
        {
            Prune(_granted, now);
            Prune(_lastByParty, now);
        }

        private void Prune(Dictionary<string, DateTime> stamps, DateTime now)
        {
            if (stamps.Count == 0) return;
            _scratch.Clear();
            foreach (KeyValuePair<string, DateTime> kv in stamps)
                if ((now - kv.Value).TotalSeconds >= IntervalSeconds) _scratch.Add(kv.Key);
            for (int i = 0; i < _scratch.Count; i++) stamps.Remove(_scratch[i]);
        }
    }
}
