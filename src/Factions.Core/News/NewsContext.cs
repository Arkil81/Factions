using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// One desk step's read-only view: the roster, the world, the inputs collected since the last step,
    /// and the desk's own memory. Detectors read it and write candidates; nothing here writes to a
    /// <see cref="FactionState"/> or the <see cref="WorldModel"/>.
    /// </summary>
    public sealed class NewsContext
    {
        public IList<FactionState> States;
        public WorldModel World;
        public FactionTuning Tuning;
        public NewsInputs Inputs;
        public NewsStories Stories;
        public NewsTallies Tallies;
        /// <summary>What each quiet-floor ranking last published, for the rule that a ranking is
        /// republished only when its answer changed.</summary>
        public NewsRankings Rankings;
        /// <summary>When the desk first sampled each trend archetype. Null means no baseline window
        /// applies.</summary>
        public NewsWatched Watched;
        public DateTime Now;

        /// <summary>True on a news beat (<see cref="FactionTuning.NewsBeatSeconds"/>): trend detectors
        /// sample levels only then. Event detectors run every step.</summary>
        public bool IsBeat;

        /// <summary>True on a beat when nothing has been published for
        /// <see cref="FactionTuning.NewsQuietHours"/>. Standing (ranking) detectors emit only then.</summary>
        public bool QuietFloorDue;

        private Dictionary<string, int> _nodeCounts;

        public FactionState State(string tag)
        {
            if (string.IsNullOrEmpty(tag) || States == null) return null;
            for (int i = 0; i < States.Count; i++)
                if (States[i] != null && string.Equals(States[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
                    return States[i];
            return null;
        }

        public bool IsPlayerFaction(string tag)
        {
            FactionState s = State(tag);
            return s != null && s.IsPlayerFaction;
        }

        /// <summary>Whether a tag names a faction a headline may name: registered, and not the
        /// <see cref="NeutralFaction"/> graveyard.</summary>
        public bool IsNameable(string tag)
        {
            if (string.IsNullOrEmpty(tag) || tag == NeutralFaction.Tag) return false;
            return State(tag) != null;
        }

        /// <summary>Stations <paramref name="tag"/> holds now. One pass over the graph per step,
        /// on first use.</summary>
        public int NodeCount(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return 0;
            if (_nodeCounts == null)
            {
                _nodeCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                if (World != null && World.Graph != null)
                    foreach (SpatialNode n in World.Graph.Nodes.Values)
                    {
                        if (n == null || string.IsNullOrEmpty(n.OwnerFactionTag)) continue;
                        int c;
                        _nodeCounts.TryGetValue(n.OwnerFactionTag, out c);
                        _nodeCounts[n.OwnerFactionTag] = c + 1;
                    }
            }
            int count;
            return _nodeCounts.TryGetValue(tag, out count) ? count : 0;
        }
    }

    /// <summary>
    /// Small in-memory tallies fed from the step's events, shared by detectors. Not persisted: after a
    /// restart they refill, so anything read from them under-reports for one window and never
    /// over-reports.
    /// </summary>
    public sealed class NewsTallies
    {
        /// <summary>Most raids remembered; past it the oldest go first.</summary>
        public const int RaidCap = 4096;
        /// <summary>Most trading pairs remembered, and most trades per pair.</summary>
        public const int TradeCap = 4096;

        private struct Blow
        {
            public string Attacker;
            public DateTime Utc;
        }

        private struct Raid
        {
            public string Attacker;
            public string Defender;
            public bool Repelled;
            public DateTime Utc;
        }

        private readonly Dictionary<string, Blow> _lastBlow = new Dictionary<string, Blow>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Raid> _raids = new List<Raid>();
        private readonly Dictionary<string, List<DateTime>> _trades = new Dictionary<string, List<DateTime>>(StringComparer.Ordinal);

        /// <summary>Notes who last took ground from whom (a station conquered, or a hold an attack
        /// ground to nothing), every raid by its attacker (landed, stopped, a convoy looted or escaping),
        /// and every settled trade by its pair.</summary>
        public void Observe(FactionEvent e)
        {
            switch (e.Kind)
            {
                case FactionEventKind.NodeConquered:
                    if (!string.IsNullOrEmpty(e.OtherTag) && !string.IsNullOrEmpty(e.ActorTag))
                        _lastBlow[e.OtherTag] = new Blow { Attacker = e.ActorTag, Utc = e.Utc };
                    break;
                case FactionEventKind.NodeLost:
                    if (e.Amount == FactionEvent.NodeLostToAttack && !string.IsNullOrEmpty(e.ActorTag) && !string.IsNullOrEmpty(e.OtherTag))
                        _lastBlow[e.ActorTag] = new Blow { Attacker = e.OtherTag, Utc = e.Utc };
                    break;
                case FactionEventKind.RaidResolved:
                case FactionEventKind.RaidRepelled:
                case FactionEventKind.ConvoyLooted:
                case FactionEventKind.ConvoyEscaped:
                    if (string.IsNullOrEmpty(e.ActorTag)) break;
                    _raids.Add(new Raid
                    {
                        Attacker = e.ActorTag,
                        Defender = e.OtherTag,
                        Repelled = e.Kind == FactionEventKind.RaidRepelled,
                        Utc = e.Utc,
                    });
                    if (_raids.Count > RaidCap) _raids.RemoveRange(0, _raids.Count - RaidCap);
                    break;
                case FactionEventKind.TradeResolved:
                    if (string.IsNullOrEmpty(e.ActorTag) || string.IsNullOrEmpty(e.OtherTag)
                        || string.Equals(e.ActorTag, e.OtherTag, StringComparison.OrdinalIgnoreCase)) break;
                    string pair = PairKey(e.ActorTag, e.OtherTag);
                    List<DateTime> at;
                    if (!_trades.TryGetValue(pair, out at))
                    {
                        if (_trades.Count >= TradeCap) break;
                        at = new List<DateTime>();
                        _trades[pair] = at;
                    }
                    at.Add(e.Utc);
                    if (at.Count > TradeCap) at.RemoveRange(0, at.Count - TradeCap);
                    break;
            }
        }

        /// <summary>Raids inside <paramref name="windowHours"/> of <paramref name="now"/> whose attacker
        /// satisfies <paramref name="attacker"/>.</summary>
        public int RaidsBy(Func<string, bool> attacker, DateTime now, double windowHours)
        {
            int n = 0;
            for (int i = 0; i < _raids.Count; i++)
                if (Inside(_raids[i].Utc, now, windowHours) && attacker(_raids[i].Attacker)) n++;
            return n;
        }

        /// <summary>Adds to <paramref name="into"/>, per defender, the raids by <paramref name="attacker"/>
        /// it stopped after <paramref name="after"/> and up to <paramref name="upTo"/>.</summary>
        public void StopsBetween(Func<string, bool> attacker, DateTime after, DateTime upTo, Dictionary<string, int> into)
        {
            for (int i = 0; i < _raids.Count; i++)
            {
                Raid r = _raids[i];
                if (!r.Repelled || string.IsNullOrEmpty(r.Defender) || r.Utc <= after || r.Utc > upTo || !attacker(r.Attacker)) continue;
                int c;
                into.TryGetValue(r.Defender, out c);
                into[r.Defender] = c + 1;
            }
        }

        /// <summary>Trades settled between <paramref name="a"/> and <paramref name="b"/>, either way
        /// round, inside the window.</summary>
        public int TradesBetween(string a, string b, DateTime now, double windowHours)
        {
            List<DateTime> at;
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || !_trades.TryGetValue(PairKey(a, b), out at)) return 0;
            int n = 0;
            for (int i = 0; i < at.Count; i++) if (Inside(at[i], now, windowHours)) n++;
            return n;
        }

        /// <summary>Every pair with a trade remembered, each as its two tags in ordinal order; the list
        /// is in key order.</summary>
        public List<string[]> TradePairs()
        {
            var keys = new List<string>(_trades.Keys);
            keys.Sort(StringComparer.Ordinal);
            var list = new List<string[]>(keys.Count);
            for (int i = 0; i < keys.Count; i++) list.Add(keys[i].Split('|'));
            return list;
        }

        private static string PairKey(string a, string b)
        {
            return string.CompareOrdinal(a, b) <= 0 ? a + "|" + b : b + "|" + a;
        }

        private static bool Inside(DateTime at, DateTime now, double windowHours)
        {
            return (now - at).TotalHours <= windowHours;
        }

        /// <summary>Who last took ground from <paramref name="victim"/> within
        /// <paramref name="windowHours"/> of <paramref name="now"/>; null when nobody did.</summary>
        public string LastAttackerOf(string victim, DateTime now, double windowHours)
        {
            Blow b;
            if (string.IsNullOrEmpty(victim) || !_lastBlow.TryGetValue(victim, out b)) return null;
            return (now - b.Utc).TotalHours <= windowHours ? b.Attacker : null;
        }

        /// <summary>Drops blows, raids and trades older than the window, keeping every table bounded.</summary>
        public void Prune(DateTime now, double windowHours)
        {
            var drop = new List<string>();
            foreach (KeyValuePair<string, Blow> kv in _lastBlow)
                if ((now - kv.Value.Utc).TotalHours > windowHours) drop.Add(kv.Key);
            for (int i = 0; i < drop.Count; i++) _lastBlow.Remove(drop[i]);

            _raids.RemoveAll(r => !Inside(r.Utc, now, windowHours));

            drop.Clear();
            foreach (KeyValuePair<string, List<DateTime>> kv in _trades)
            {
                kv.Value.RemoveAll(at => !Inside(at, now, windowHours));
                if (kv.Value.Count == 0) drop.Add(kv.Key);
            }
            for (int i = 0; i < drop.Count; i++) _trades.Remove(drop[i]);
        }
    }
}
