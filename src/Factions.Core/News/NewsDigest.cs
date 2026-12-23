using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One line of a digest. <see cref="Outlet"/> is null for the wire and for a line that sums
    /// up several stories.</summary>
    public sealed class NewsDigestLine
    {
        public string Outlet;
        public string Text;
        public bool Major;
        internal int Rank;
    }

    /// <summary>The news of one window, most important line first. No line when nothing changed.</summary>
    public sealed class NewsDigest
    {
        /// <summary>The scheduled time the digest closes its window at.</summary>
        public DateTime SlotUtc;
        /// <summary>Broadcasts published inside the window.</summary>
        public int Items;
        public List<NewsDigestLine> Lines = new List<NewsDigestLine>();
    }

    /// <summary>When digests go out: 00:00, 08:00 and 16:00 German time, summer time included. The zone is
    /// fixed rather than the host's own, because the production host's clock runs on UTC.</summary>
    public static class NewsDigestSchedule
    {
        public const int EveryHours = 8;
        private static readonly TimeZoneInfo German = Find("W. Europe Standard Time") ?? Find("Europe/Berlin")
            ?? TimeZoneInfo.CreateCustomTimeZone("CET", TimeSpan.FromHours(1), "CET", "CET");

        public static TimeZoneInfo Zone { get { return German; } }

        /// <summary>The latest scheduled time at or before <paramref name="utc"/>, in UTC.</summary>
        public static DateTime SlotAt(DateTime utc) { return SlotAt(utc, German, 0); }

        /// <summary>The first scheduled time after <paramref name="utc"/>, in UTC.</summary>
        public static DateTime NextAfter(DateTime utc) { return SlotAt(utc, German, 1); }

        internal static DateTime SlotAt(DateTime utc, TimeZoneInfo zone, int ahead)
        {
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);
            DateTime slot = DateTime.SpecifyKind(local.Date, DateTimeKind.Unspecified)
                .AddHours((local.Hour / EveryHours + ahead) * EveryHours);
            if (zone.IsInvalidTime(slot)) slot = slot.AddHours(1);
            return TimeZoneInfo.ConvertTimeToUtc(slot, zone);
        }

        private static TimeZoneInfo Find(string id)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (Exception) { return null; }
        }
    }

    /// <summary>How often one event happened since the last digest, persisted in <c>news.json</c>.</summary>
    public sealed class NewsDigestCountDoc
    {
        public NewsArchetype Archetype { get; set; }
        public int Stage { get; set; }
        public string[] Subjects { get; set; }
        public int Count { get; set; }

        /// <summary>For a station that turned, the names of the stations; null otherwise.</summary>
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<string> Stations { get; set; }
    }

    /// <summary>The digest's part of <c>news.json</c>.</summary>
    public sealed class NewsDigestDoc
    {
        public DateTime SlotUtc { get; set; }
        public long LastId { get; set; }
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public List<NewsDigestCountDoc> Counts { get; set; }
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public Dictionary<string, int> Told { get; set; }
    }

    /// <summary>
    /// Collects a window's news and words it as one digest (docs/news-broadcasts.md, Digest).
    ///
    /// <para>Raids, convoys, stations taken and stations turned are counted from the events themselves, not
    /// from the broadcasts: the desk withholds a repeat inside <see cref="FactionTuning.NewsNoveltyHours"/>,
    /// so a count of broadcasts would be too low. A trend is told only when it ends the window at another
    /// stage than the last digest left it at.</para>
    /// </summary>
    public sealed class NewsDigestLog
    {
        /// <summary>Most different events counted in one window.</summary>
        public const int CountCap = 200;
        /// <summary>Most stations named for one event.</summary>
        public const int StationCap = 6;

        private readonly List<NewsDigestCountDoc> _counts = new List<NewsDigestCountDoc>();
        private readonly Dictionary<string, int> _told = new Dictionary<string, int>(StringComparer.Ordinal);
        private DateTime _slotUtc = DateTime.MinValue;
        private long _lastId;

        /// <summary>Moves with every change to the persisted state.</summary>
        public long Revision { get; private set; }

        /// <summary>The schedule time of the last digest; <see cref="DateTime.MinValue"/> before the first step.</summary>
        public DateTime SlotUtc { get { return _slotUtc; } }

        private static bool IsCounted(NewsArchetype a)
        {
            return a == NewsArchetype.RaidDestroyed || a == NewsArchetype.ConvoyPlundered
                   || a == NewsArchetype.StationTaken || a == NewsArchetype.StationTurned;
        }

        /// <summary>Counts one event, whether or not it is ever broadcast.</summary>
        internal void Note(NewsCandidate c)
        {
            if (c.Kind != NewsCandidateKind.Event || !IsCounted(c.Archetype) || c.Subjects.Length == 0) return;
            NewsDigestCountDoc e = _counts.Find(x => x.Archetype == c.Archetype && x.Stage == c.Stage && Same(x.Subjects, c.Subjects));
            if (e == null)
            {
                if (_counts.Count >= CountCap) return;
                e = new NewsDigestCountDoc { Archetype = c.Archetype, Stage = c.Stage, Subjects = (string[])c.Subjects.Clone() };
                _counts.Add(e);
            }
            string station = c.Slot("station");
            // A station that changes hands twice between the same two is one station.
            if (station != null && e.Stations != null && e.Stations.Contains(station)) return;
            e.Count++;
            if (station != null)
            {
                if (e.Stations == null) e.Stations = new List<string>();
                if (e.Stations.Count < StationCap && !e.Stations.Contains(station)) e.Stations.Add(station);
            }
            Revision++;
        }

        /// <summary>The digest when its time has come, null otherwise. The first call only starts the
        /// window: what went out before it is not told again.</summary>
        internal NewsDigest Take(DateTime now, IList<NewsItem> ring, long seq, NewsStories stories)
        {
            DateTime slot = NewsDigestSchedule.SlotAt(now);
            if (_slotUtc == DateTime.MinValue)
            {
                _slotUtc = slot;
                _lastId = seq;
                Revision++;
                return null;
            }
            if (slot <= _slotUtc) return null;

            NewsDigest d = Compose(ring, slot);
            foreach (NewsItem item in ring)
            {
                if (item.Id <= _lastId || item.StoryKey == null) continue;
                if (item.Kind == NewsCandidateKind.Stage) _told[item.StoryKey] = item.Stage;
                else if (item.Kind == NewsCandidateKind.Resolved) _told.Remove(item.StoryKey);
            }
            // A story that closed without a broadcast is not open for the next window's comparison.
            foreach (string key in new List<string>(_told.Keys))
            {
                NewsStoryDoc s = stories.Get(key);
                if (s == null || !s.IsOpen) _told.Remove(key);
            }
            _slotUtc = slot;
            _lastId = seq;
            _counts.Clear();
            Revision++;
            return d;
        }

        /// <summary>The digest of the window so far. Changes nothing.</summary>
        internal NewsDigest Compose(IList<NewsItem> ring, DateTime slotUtc)
        {
            var window = new List<NewsItem>();
            foreach (NewsItem item in ring) if (item.Id > _lastId) window.Add(item);
            var d = new NewsDigest { SlotUtc = slotUtc, Items = window.Count };

            AddTurned(d, window);
            AddGrouped(d, window, NewsArchetype.StationTaken, 1, "seizes", "a station", "stations");
            AddGrouped(d, window, NewsArchetype.RaidDestroyed, 2, "wipes out", "a raiding force", "raiding forces");
            AddGrouped(d, window, NewsArchetype.ConvoyPlundered, 3, "plunders", "a convoy", "convoys");
            AddStories(d, window);

            // Stable: lines of one rank keep the order they were made in.
            var sorted = new List<NewsDigestLine>();
            for (int rank = 0; rank <= LastRank; rank++)
                foreach (NewsDigestLine l in d.Lines)
                    if ((l.Major ? 0 : l.Rank) == rank) sorted.Add(l);
            d.Lines = sorted;
            return d;
        }

        private const int LastRank = 8;

        private static int RankOf(NewsArchetype a)
        {
            switch (a)
            {
                case NewsArchetype.TradeTies: return 5;
                case NewsArchetype.Hoard:
                case NewsArchetype.Insolvent: return 6;
                case NewsArchetype.BankPolicy: return 7;
                case NewsArchetype.Ranking: return 8;
                case NewsArchetype.ShockWarning:
                case NewsArchetype.ShockBegins:
                case NewsArchetype.ShockEnds: return 1;
                default: return 4;
            }
        }

        // ---- counted events ----

        private void AddTurned(NewsDigest d, List<NewsItem> window)
        {
            foreach (NewsDigestCountDoc e in _counts)
            {
                if (e.Archetype != NewsArchetype.StationTurned) continue;
                NewsItem item = Published(window, e);
                if (e.Count == 1 && item != null) { d.Lines.Add(Line(item, 1)); continue; }
                string a = e.Subjects[0];
                string former = e.Subjects.Length > 1 ? e.Subjects[1] : null;
                string which = StationList(e, former);
                bool one = e.Count == 1;
                string text = e.Stage == 1
                    ? a + " takes over abandoned ground: " + which + "."
                    : "The " + (one ? "crew" : "crews") + " of " + which + (one ? " mutinies and joins " : " mutiny and join ") + a + ".";
                d.Lines.Add(new NewsDigestLine { Text = text, Rank = 1, Major = item != null && item.Major });
            }
        }

        private static string StationList(NewsDigestCountDoc e, string former)
        {
            var parts = new List<string>();
            if (e.Stations != null) parts.AddRange(e.Stations);
            int rest = e.Count - parts.Count;
            string from = former == null ? "" : " held by " + former;
            if (parts.Count == 0) return (rest == 1 ? "a station" : NewsWords.Tally(rest) + " stations") + from;
            if (rest > 0) parts.Add(NewsWords.Tally(rest) + " more" + (rest == 1 ? " station" : " stations") + from);
            return NewsWords.List(parts);
        }

        /// <summary>One line per acting faction (<c>{A}</c>): <c>UNGD wipes out three raiding forces, two
        /// from ISBT and one from SPRT.</c> A single event keeps the headline it was broadcast with.</summary>
        private void AddGrouped(NewsDigest d, List<NewsItem> window, NewsArchetype archetype, int rank,
                                string verb, string one, string many)
        {
            var actors = new List<string>();
            var totals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (NewsDigestCountDoc e in _counts)
            {
                if (e.Archetype != archetype || e.Subjects.Length < 2) continue;
                int n;
                if (!totals.TryGetValue(e.Subjects[0], out n)) actors.Add(e.Subjects[0]);
                totals[e.Subjects[0]] = n + e.Count;
            }
            actors.Sort((x, y) => totals[x] != totals[y] ? totals[y].CompareTo(totals[x]) : string.CompareOrdinal(x, y));

            foreach (string actor in actors)
            {
                List<NewsDigestCountDoc> own = _counts.FindAll(e => e.Archetype == archetype && e.Subjects.Length >= 2
                    && string.Equals(e.Subjects[0], actor, StringComparison.OrdinalIgnoreCase));
                own.Sort((x, y) => x.Count != y.Count ? y.Count.CompareTo(x.Count) : string.CompareOrdinal(x.Subjects[1], y.Subjects[1]));
                bool major = false;
                foreach (NewsDigestCountDoc e in own)
                {
                    NewsItem p = Published(window, e);
                    major |= p != null && p.Major;
                }
                int total = totals[actor];
                if (total == 1)
                {
                    NewsItem item = Published(window, own[0]);
                    d.Lines.Add(item != null ? Line(item, rank)
                        : new NewsDigestLine { Text = actor + " " + verb + " " + (own[0].Stations != null ? own[0].Stations[0] : one) + " from " + own[0].Subjects[1] + ".", Rank = rank });
                    continue;
                }
                string text = actor + " " + verb + " " + NewsWords.Tally(total) + " " + many;
                if (own.Exists(e => e.Stations != null))
                {
                    var named = new List<string>();
                    foreach (NewsDigestCountDoc e in own)
                        named.Add((e.Stations != null ? StationList(e, null) : NewsWords.Tally(e.Count)) + " from " + e.Subjects[1]);
                    text += ": " + string.Join("; ", named) + ".";
                }
                else if (own.Count == 1) text += " from " + own[0].Subjects[1] + ".";
                else
                {
                    var parts = new List<string>();
                    foreach (NewsDigestCountDoc e in own) parts.Add(NewsWords.Tally(e.Count) + " from " + e.Subjects[1]);
                    text += ", " + NewsWords.List(parts) + ".";
                }
                d.Lines.Add(new NewsDigestLine { Text = text, Rank = rank, Major = major });
            }
        }

        /// <summary>The window's latest broadcast of a counted event, or null.</summary>
        private static NewsItem Published(List<NewsItem> window, NewsDigestCountDoc e)
        {
            string key = NewsArchetypes.StoryKey(e.Archetype, e.Stage, e.Subjects);
            return window.FindLast(i => i.Kind == NewsCandidateKind.Event && i.Stage == e.Stage
                                        && string.Equals(i.StoryKey, key, StringComparison.Ordinal));
        }

        // ---- everything else, one story key at a time ----

        private void AddStories(NewsDigest d, List<NewsItem> window)
        {
            var keys = new List<string>();
            foreach (NewsItem i in window)
                if (i.StoryKey != null && !(i.Kind == NewsCandidateKind.Event && IsCounted(i.Archetype)) && !keys.Contains(i.StoryKey))
                    keys.Add(i.StoryKey);

            var slowed = new List<NewsItem>();
            var boomed = new List<NewsItem>();
            foreach (string key in keys)
            {
                NewsItem item = Net(window.FindAll(i => i.StoryKey == key && !(i.Kind == NewsCandidateKind.Event && IsCounted(i.Archetype))), key);
                if (item == null) continue;
                bool pair = item.Archetype == NewsArchetype.TradeTies && item.Subjects != null && item.Subjects.Length == 2;
                if (pair && item.Kind == NewsCandidateKind.Resolved) slowed.Add(item);
                else if (pair && item.Kind == NewsCandidateKind.Stage) boomed.Add(item);
                else d.Lines.Add(Line(item, RankOf(item.Archetype)));
            }
            AddTrade(d, boomed, "Trade booms between ");
            AddTrade(d, slowed, "Trade slows between ");
        }

        /// <summary>The one broadcast that tells where a story stands at the end of the window; null when
        /// it is back where the last digest left it. A story that made a special bulletin is always told.</summary>
        private NewsItem Net(List<NewsItem> items, string key)
        {
            NewsItem first = null, change = null;
            bool major = false;
            foreach (NewsItem i in items)
            {
                major |= i.Major;
                if (i.Kind != NewsCandidateKind.Stage && i.Kind != NewsCandidateKind.Resolved) continue;
                if (first == null) first = i;
                change = i;
            }
            NewsItem last = items[items.Count - 1];
            if (change == null || major || last != change) return last;

            int before;
            // A story never told that closes first was open before the window.
            if (!_told.TryGetValue(key, out before)) before = first.Kind == NewsCandidateKind.Resolved ? first.Stage : 0;
            int after = change.Kind == NewsCandidateKind.Resolved ? 0 : change.Stage;
            return before == after ? null : change;
        }

        /// <summary>Pairs that share a partner make one line; a pair alone keeps its headline.</summary>
        private static void AddTrade(NewsDigest d, List<NewsItem> pairs, string opening)
        {
            while (pairs.Count > 0)
            {
                string hub = null;
                int most = 1;
                foreach (NewsItem p in pairs)
                    foreach (string tag in p.Subjects)
                    {
                        int n = pairs.FindAll(q => Array.IndexOf(q.Subjects, tag) >= 0).Count;
                        if (n > most || (n == most && hub != null && string.CompareOrdinal(tag, hub) < 0)) { most = n; hub = tag; }
                    }
                int rank = RankOf(NewsArchetype.TradeTies);
                if (hub == null)
                {
                    foreach (NewsItem p in pairs) d.Lines.Add(Line(p, rank));
                    return;
                }
                var partners = new List<string>();
                foreach (NewsItem p in pairs)
                    if (Array.IndexOf(p.Subjects, hub) >= 0) partners.Add(p.Subjects[0] == hub ? p.Subjects[1] : p.Subjects[0]);
                partners.Sort(StringComparer.Ordinal);
                d.Lines.Add(new NewsDigestLine
                {
                    Text = opening + hub + " and " + NewsWords.Tally(partners.Count) + " partners: " + NewsWords.List(partners) + ".",
                    Rank = rank,
                });
                pairs.RemoveAll(p => Array.IndexOf(p.Subjects, hub) >= 0);
            }
        }

        private static NewsDigestLine Line(NewsItem item, int rank)
        {
            return new NewsDigestLine
            {
                Outlet = string.IsNullOrEmpty(item.SourceName) ? null : item.SourceName,
                Text = item.Headline, Rank = rank, Major = item.Major,
            };
        }

        private static bool Same(string[] a, string[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        // ---- persistence ----

        internal NewsDigestDoc ToDoc()
        {
            if (_slotUtc == DateTime.MinValue) return null;
            Dictionary<string, int> told = null;
            if (_told.Count > 0)
            {
                var keys = new List<string>(_told.Keys);
                keys.Sort(StringComparer.Ordinal);
                told = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (string k in keys) told[k] = _told[k];
            }
            return new NewsDigestDoc
            {
                SlotUtc = _slotUtc, LastId = _lastId, Told = told,
                Counts = _counts.Count == 0 ? null : new List<NewsDigestCountDoc>(_counts),
            };
        }

        internal void Load(NewsDigestDoc doc)
        {
            _counts.Clear();
            _told.Clear();
            _slotUtc = DateTime.MinValue;
            _lastId = 0;
            if (doc == null) return;
            _slotUtc = doc.SlotUtc;
            _lastId = doc.LastId;
            if (doc.Counts != null)
                foreach (NewsDigestCountDoc e in doc.Counts)
                    if (e != null && e.Count > 0 && e.Subjects != null && e.Subjects.Length > 0) _counts.Add(e);
            if (doc.Told != null) foreach (KeyValuePair<string, int> kv in doc.Told) _told[kv.Key] = kv.Value;
        }
    }
}
