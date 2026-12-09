using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The desk's story memory: key to <see cref="NewsStoryDoc"/>. Open stories stay until they
    /// resolve; closed ones are kept for <see cref="FactionTuning.NewsNoveltyHours"/> so novelty and
    /// variant rotation see them, then forgotten, unless they hold a claim's contradiction condition. Bounded at <see cref="HardCap"/>: the oldest closed
    /// story goes first, and an open story only once no closed one is left.
    /// </summary>
    public sealed class NewsStories
    {
        public const int HardCap = 200;

        private readonly Dictionary<string, NewsStoryDoc> _byKey =
            new Dictionary<string, NewsStoryDoc>(StringComparer.Ordinal);

        public int Count { get { return _byKey.Count; } }

        public NewsStoryDoc Get(string key)
        {
            NewsStoryDoc s;
            return key != null && _byKey.TryGetValue(key, out s) ? s : null;
        }

        /// <summary>The story for <paramref name="key"/>, created closed at stage 0 if absent.</summary>
        public NewsStoryDoc GetOrAdd(string key, NewsArchetype archetype, string[] subjects)
        {
            NewsStoryDoc s = Get(key);
            if (s != null) return s;
            s = new NewsStoryDoc { Key = key, Archetype = archetype, Subjects = subjects };
            _byKey[key] = s;
            return s;
        }

        /// <summary>Every story, in key order so a save is byte-stable.</summary>
        public List<NewsStoryDoc> Snapshot()
        {
            var list = new List<NewsStoryDoc>(_byKey.Values);
            list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            return list;
        }

        public IEnumerable<NewsStoryDoc> All { get { return _byKey.Values; } }

        public void Load(IList<NewsStoryDoc> stories)
        {
            _byKey.Clear();
            if (stories == null) return;
            for (int i = 0; i < stories.Count; i++)
            {
                NewsStoryDoc s = stories[i];
                if (s == null || string.IsNullOrEmpty(s.Key)) continue;
                _byKey[s.Key] = s;
            }
        }

        /// <summary>
        /// Records a trend story's stage without publishing. A detector calls this when a stage change
        /// has held its dwell, whether or not the candidate it makes is ever published, so a restart
        /// or an expired candidate does not make the same change look new again.
        /// </summary>
        public NewsStoryDoc NoteStage(string key, NewsArchetype archetype, string[] subjects, int stage,
                                      DateTime now, double? momentum)
        {
            NewsStoryDoc s = GetOrAdd(key, archetype, subjects);
            bool opening = !s.IsOpen && stage > 0;
            s.Stage = stage;
            if (stage <= 0)
            {
                if (s.ClosedUtc == DateTime.MinValue) s.ClosedUtc = now;
                return s;
            }
            s.ClosedUtc = DateTime.MinValue;
            if (opening)
            {
                s.OpenedUtc = now;
                s.MomentumAtOpen = momentum;
                s.MomentumAtLast = momentum;
                s.LastMomentumClass = null;
            }
            return s;
        }

        /// <summary>Forgets closed stories older than the novelty window, then trims to the hard cap.</summary>
        public void Prune(DateTime now, double noveltyHours)
        {
            var drop = new List<string>();
            foreach (KeyValuePair<string, NewsStoryDoc> kv in _byKey)
            {
                NewsStoryDoc s = kv.Value;
                if (s.IsOpen || s.ContradictionCondition != null) continue;   // a claim waits for its reversal
                DateTime closed = s.ClosedUtc != DateTime.MinValue ? s.ClosedUtc : s.LastPublishedUtc;
                if ((now - closed).TotalHours >= noveltyHours) drop.Add(kv.Key);
            }
            for (int i = 0; i < drop.Count; i++) _byKey.Remove(drop[i]);

            while (_byKey.Count > HardCap)
            {
                NewsStoryDoc victim = null;
                foreach (NewsStoryDoc s in _byKey.Values)
                {
                    if (victim == null || Older(s, victim)) victim = s;
                }
                _byKey.Remove(victim.Key);
            }
        }

        /// <summary>Eviction order: closed before open, then oldest last activity, then key.</summary>
        private static bool Older(NewsStoryDoc a, NewsStoryDoc b)
        {
            if (a.IsOpen != b.IsOpen) return !a.IsOpen;
            DateTime ta = Activity(a), tb = Activity(b);
            if (ta != tb) return ta < tb;
            return string.CompareOrdinal(a.Key, b.Key) < 0;
        }

        private static DateTime Activity(NewsStoryDoc s)
        {
            DateTime t = s.LastPublishedUtc;
            if (s.ClosedUtc > t) t = s.ClosedUtc;
            if (s.OpenedUtc > t) t = s.OpenedUtc;
            return t;
        }
    }

    /// <summary>
    /// When the desk first sampled each trend archetype, and which archetypes have finished their baseline
    /// window, by archetype key. The window opens at the archetype's first beat in this process and closes
    /// one stage dwell plus one beat later; only an uninterrupted watch through the whole window settles it.
    /// A restart inside the window starts a new window at the next process's first beat, because dwell
    /// timers are not persisted and every standing level has to hold its dwell again. Settled archetypes
    /// are persisted; first-sampled times are kept for the record. Keyed by the archetype's text form, so
    /// an entry this build does not know is kept across a save.
    /// </summary>
    public sealed class NewsWatched
    {
        private readonly Dictionary<string, DateTime> _since = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> _thisProcess = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly HashSet<string> _settled = new HashSet<string>(StringComparer.Ordinal);

        public int Count { get { return _since.Count; } }

        /// <summary>When <paramref name="a"/> was first sampled; <see cref="DateTime.MinValue"/> when never.</summary>
        public DateTime Get(NewsArchetype a)
        {
            DateTime at;
            return _since.TryGetValue(NewsArchetypes.Key(a), out at) ? at : DateTime.MinValue;
        }

        /// <summary>Whether <paramref name="a"/> has finished its baseline window.</summary>
        public bool IsSettled(NewsArchetype a)
        {
            return _settled.Contains(NewsArchetypes.Key(a));
        }

        /// <summary>
        /// Records a beat of <paramref name="a"/> at <paramref name="now"/> and returns when its current
        /// baseline window opened: its first beat in this process, or <see cref="DateTime.MinValue"/> once
        /// the archetype is settled.
        /// </summary>
        public DateTime Observe(NewsArchetype a, DateTime now)
        {
            string key = NewsArchetypes.Key(a);
            if (!_since.ContainsKey(key)) _since[key] = now;
            if (_settled.Contains(key)) return DateTime.MinValue;
            DateTime at;
            if (_thisProcess.TryGetValue(key, out at)) return at;
            _thisProcess[key] = now;
            return now;
        }

        /// <summary>Marks <paramref name="a"/> as having finished its baseline window.</summary>
        public void Settle(NewsArchetype a)
        {
            _settled.Add(NewsArchetypes.Key(a));
        }

        /// <summary>Every first-sampled time, in key order so a save is byte-stable; null when empty.</summary>
        public Dictionary<string, DateTime> Snapshot()
        {
            if (_since.Count == 0) return null;
            var keys = new List<string>(_since.Keys);
            keys.Sort(StringComparer.Ordinal);
            var d = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++) d[keys[i]] = _since[keys[i]];
            return d;
        }

        /// <summary>Settled archetype keys, sorted; null when none.</summary>
        public List<string> SettledSnapshot()
        {
            if (_settled.Count == 0) return null;
            var list = new List<string>(_settled);
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        public void Load(IDictionary<string, DateTime> since, IList<string> settled)
        {
            _since.Clear();
            _thisProcess.Clear();
            _settled.Clear();
            if (since != null)
                foreach (KeyValuePair<string, DateTime> kv in since)
                    if (!string.IsNullOrEmpty(kv.Key) && kv.Value != DateTime.MinValue) _since[kv.Key] = kv.Value;
            if (settled != null)
                for (int i = 0; i < settled.Count; i++)
                    if (!string.IsNullOrEmpty(settled[i])) _settled.Add(settled[i]);
        }
    }

    /// <summary>
    /// What each quiet-floor ranking last published (<see cref="NewsRankingDoc"/>), by ranking name.
    /// Persisted with the stories, so a restart does not make an unchanged ranking new again.
    /// </summary>
    public sealed class NewsRankings
    {
        private readonly Dictionary<string, NewsRankingDoc> _byName =
            new Dictionary<string, NewsRankingDoc>(StringComparer.Ordinal);

        public int Count { get { return _byName.Count; } }

        public NewsRankingDoc Get(string name)
        {
            NewsRankingDoc r;
            return name != null && _byName.TryGetValue(name, out r) ? r : null;
        }

        /// <summary>Records a ranking's publication.</summary>
        public void Note(string name, string answer, DateTime now)
        {
            if (string.IsNullOrEmpty(name)) return;
            _byName[name] = new NewsRankingDoc { Name = name, Answer = answer, LastPublishedUtc = now };
        }

        /// <summary>Every ranking, in name order so a save is byte-stable.</summary>
        public List<NewsRankingDoc> Snapshot()
        {
            var list = new List<NewsRankingDoc>(_byName.Values);
            list.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return list;
        }

        public void Load(IList<NewsRankingDoc> rankings)
        {
            _byName.Clear();
            if (rankings == null) return;
            for (int i = 0; i < rankings.Count; i++)
                if (rankings[i] != null && !string.IsNullOrEmpty(rankings[i].Name)) _byName[rankings[i].Name] = rankings[i];
        }
    }
}
