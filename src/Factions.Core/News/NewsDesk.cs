using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Counters since the desk was created, for the Sim summary and the bridge verb.</summary>
    public sealed class NewsDeskStats
    {
        public int Candidates;
        public int Merged;
        public int Published;
        public int PublishedMajor;
        public int Expired;
        public int Dropped;
        public int Rejected;
        public int Borrowed;
        public int StandingTaken;
        /// <summary>Candidates not queued because their key published the same kind and stage inside
        /// <see cref="FactionTuning.NewsNoveltyHours"/>.</summary>
        public int Suppressed;
        /// <summary><c>station-taken</c> candidates folded into an open war's <c>border</c> story.</summary>
        public int Fed;
        /// <summary>Queued stage changes replaced by a later stage change of the same story.</summary>
        public int Superseded;
        /// <summary>Trend stories opened inside their archetype's baseline window: recorded at their stage,
        /// not queued.</summary>
        public int Baselined;
        public readonly Dictionary<NewsArchetype, int> ByArchetype = new Dictionary<NewsArchetype, int>();
    }

    /// <summary>
    /// The news desk (docs/news-broadcasts.md): watches the simulation, finds stories, publishes the
    /// best of them within a budget, and keeps a world-level ring of rendered headlines.
    ///
    /// <para><b>A pure observer.</b> It writes nothing to <see cref="FactionState"/>,
    /// <see cref="WorldModel"/> or any ledger, draws from no random stream, and its only clock is
    /// <see cref="WorldModel.UtcNow"/>. Adding it to a run cannot move a decision or a golden.</para>
    ///
    /// <para>Each <see cref="Step"/>: detectors turn the collected <see cref="NewsInputs"/> (and, on a
    /// beat, levels read off the world) into candidates; candidates queue (at most
    /// <see cref="QueueCap"/>, highest score first) until they expire; on each beat
    /// (<see cref="FactionTuning.NewsBeatSeconds"/>) the best queued candidate is published while the
    /// token bucket has a token, re-scored after every publication so novelty applies within the beat.
    /// A major may borrow one token ahead, once an hour.</para>
    ///
    /// <para>Runs only where the simulation runs: never on a Nexus agent.</para>
    /// </summary>
    public sealed class NewsDesk
    {
        public const int QueueCap = 16;
        /// <summary>An event candidate's queue life.</summary>
        public const double EventLifeMinutes = 30.0;
        public const int DocVersion = 1;

        private readonly List<INewsDetector> _detectors;
        private readonly List<NewsItem> _ring = new List<NewsItem>();   // oldest first
        private readonly List<NewsCandidate> _queue = new List<NewsCandidate>();
        private readonly List<NewsCandidate> _submitted = new List<NewsCandidate>();
        private readonly List<NewsItem> _lastPublished = new List<NewsItem>();
        private readonly NewsStories _stories = new NewsStories();
        private readonly NewsTallies _tallies = new NewsTallies();
        private readonly NewsRankings _rankings = new NewsRankings();
        private readonly NewsWatched _watched = new NewsWatched();
        private readonly NewsDigestLog _digest = new NewsDigestLog();
        private NewsBudget _budget;
        private long _seq;
        private long _revision;
        private DateTime _nextBeatUtc = DateTime.MinValue;
        private DateTime _firstStepUtc = DateTime.MinValue;
        private NewsVoiceOverrides _voices = NewsVoiceOverrides.Empty;

        public NewsDesk() : this(NewsDetectors.Create()) { }

        /// <summary>A desk running exactly <paramref name="detectors"/>; tests pass their own.</summary>
        public NewsDesk(List<INewsDetector> detectors)
        {
            _detectors = detectors ?? new List<INewsDetector>();
            Stats = new NewsDeskStats();
        }

        /// <summary>Debug trace: every candidate, and why one was not published. Null (the default)
        /// costs nothing; the host routes it behind <c>factions debug news</c>.</summary>
        public Action<string> Trace;

        public NewsDeskStats Stats { get; private set; }

        /// <summary>Moves every time the ring changes; a subscriber holding an older value needs a new
        /// snapshot. Starts at the persisted <see cref="Seq"/>, so it does not run backwards across a
        /// restart.</summary>
        public long Revision { get { return _revision; } }

        /// <summary>The last item id issued.</summary>
        public long Seq { get { return _seq; } }

        public NewsStories Stories { get { return _stories; } }

        /// <summary>What each quiet-floor ranking last published.</summary>
        public NewsRankings Rankings { get { return _rankings; } }

        /// <summary>When the desk first sampled each trend archetype.</summary>
        public NewsWatched Watched { get { return _watched; } }

        /// <summary>The operator's <c>news_voices.json</c> entries in force; empty by default.</summary>
        public NewsVoiceOverrides VoiceOverrides { get { return _voices; } }

        /// <summary>Replaces the per-tag voice and outlet overrides (<see cref="NewsVoiceOverrides.Parse"/>);
        /// null clears them. Applies from the next publication.</summary>
        public void SetVoiceOverrides(NewsVoiceOverrides overrides)
        {
            _voices = overrides ?? NewsVoiceOverrides.Empty;
        }

        public NewsBudget Budget { get { return _budget; } }
        public int QueueCount { get { return _queue.Count; } }

        /// <summary>Published items, oldest first. Read-only view.</summary>
        public IList<NewsItem> Ring { get { return _ring.AsReadOnly(); } }

        /// <summary>Published items, newest first: the order the wire snapshot and the dashboard use.</summary>
        public List<NewsItem> NewestFirst()
        {
            var list = new List<NewsItem>(_ring);
            list.Reverse();
            return list;
        }

        /// <summary>What the last <see cref="Step"/> published, in publication order: the host logs
        /// each and sends the major ones to chat.</summary>
        public IList<NewsItem> LastPublished { get { return _lastPublished.AsReadOnly(); } }

        /// <summary>The queued candidates, best first, for the bridge verb and the trace.</summary>
        public List<NewsCandidate> QueueSnapshot()
        {
            var list = new List<NewsCandidate>(_queue);
            list.Sort(CompareQueued);
            return list;
        }

        /// <summary>The window's collected news, for the digest.</summary>
        public NewsDigestLog Digest { get { return _digest; } }

        /// <summary>The digest when one is due at <paramref name="now"/>, and starts the next window; null
        /// otherwise. Call after every <see cref="Step"/>.</summary>
        public NewsDigest TakeDigest(DateTime now) { return _digest.Take(now, _ring, _seq, _stories); }

        /// <summary>The digest as it would read if its window closed now. Changes nothing.</summary>
        public NewsDigest PreviewDigest(DateTime now) { return _digest.Compose(_ring, NewsDigestSchedule.NextAfter(now)); }

        /// <summary>When the last broadcast went out; <see cref="DateTime.MinValue"/> when never.</summary>
        public DateTime LastPublishedUtc { get { return _ring.Count == 0 ? DateTime.MinValue : _ring[_ring.Count - 1].Utc; } }

        /// <summary>
        /// Hands the desk a candidate from outside the detectors, in the shape a detector produces: a
        /// host-side outcome Core cannot see. It is queued on the next <see cref="Step"/>, scored and
        /// budgeted like any other.
        /// </summary>
        public void Submit(NewsCandidate candidate)
        {
            if (candidate == null) return;
            if (candidate.Origin == null) candidate.Origin = "submit";
            _submitted.Add(candidate);
            if (_submitted.Count > QueueCap * 4) _submitted.RemoveAt(0);
        }

        /// <summary>
        /// One desk step. Consumes and clears <paramref name="inputs"/>. Returns what it published
        /// (also in <see cref="LastPublished"/>), empty when nothing.
        /// </summary>
        public IList<NewsItem> Step(IList<FactionState> states, WorldModel world, FactionTuning tuning, NewsInputs inputs)
        {
            _lastPublished.Clear();
            if (world == null || tuning == null) return LastPublished;
            DateTime now = world.UtcNow;
            if (inputs == null) inputs = new NewsInputs();
            if (_budget == null) _budget = NewsBudget.Full(tuning, now);
            if (_firstStepUtc == DateTime.MinValue) _firstStepUtc = now;

            for (int i = 0; i < inputs.Events.Count; i++) _tallies.Observe(inputs.Events[i]);

            bool beat = now >= _nextBeatUtc;
            var ctx = new NewsContext
            {
                States = states ?? new List<FactionState>(),
                World = world,
                Tuning = tuning,
                Inputs = inputs,
                Stories = _stories,
                Tallies = _tallies,
                Rankings = _rankings,
                Watched = _watched,
                Now = now,
                IsBeat = beat,
                QuietFloorDue = beat && QuietFor(now, tuning),
            };

            var found = new List<NewsCandidate>();
            for (int d = 0; d < _detectors.Count; d++) _detectors[d].Detect(ctx, found);
            found.AddRange(_submitted);
            _submitted.Clear();
            for (int i = 0; i < found.Count; i++) Enqueue(found[i], now, tuning);

            ExpireQueue(now);

            if (beat)
            {
                _nextBeatUtc = now.AddSeconds(Math.Max(1.0, tuning.NewsBeatSeconds));
                _budget.Refill(now, tuning);
                Serve(ctx);
            }

            inputs.Clear();
            _stories.Prune(now, tuning.NewsNoveltyHours);
            _tallies.Prune(now, Math.Max(tuning.NewsTrendWindowHours, 0.0));
            return LastPublished;
        }

        /// <summary>Whether nothing has been published for <see cref="FactionTuning.NewsQuietHours"/>,
        /// counting a desk that has never published from its first step.</summary>
        private bool QuietFor(DateTime now, FactionTuning t)
        {
            DateTime last = LastPublishedUtc;
            if (last == DateTime.MinValue) last = _firstStepUtc;
            return (now - last).TotalHours >= t.NewsQuietHours;
        }

        // ---- queue ----

        private void Enqueue(NewsCandidate c, DateTime now, FactionTuning t)
        {
            if (c.Subjects == null) c.Subjects = new string[0];
            c.StoryKey = NewsArchetypes.StoryKey(c.Archetype, c.Stage, c.Subjects);
            if (c.Baseline)
            {
                // The level held before the desk was watching; its stage is recorded, the story is not news.
                Stats.Baselined++;
                if (Trace != null) Trace(TraceLine("NEWS_BASELINED", c, now));
                return;
            }
            _digest.Note(c);
            Stats.Candidates++;
            c.CreatedUtc = now;
            double lifeMinutes = NewsArchetypes.IsEvent(c.Archetype) && c.Kind == NewsCandidateKind.Event
                ? EventLifeMinutes
                : Math.Max(1.0, t.NewsTrendDwellMinutes * 4.0);
            c.ExpiresUtc = now.AddMinutes(lifeMinutes);
            c.Score = NewsScoring.Score(c, _ring, now, t);

            if (PublishedRecently(c, now, t))
            {
                Stats.Suppressed++;
                if (Trace != null) Trace(TraceLine("NEWS_REJECTED", c, now) + " reason=recent");
                return;
            }

            string war = WarFedBy(c, t);
            if (war != null)
            {
                Stats.Fed++;
                if (Trace != null) Trace(TraceLine("NEWS_CANDIDATE", c, now) + " fed=" + war);
                return;
            }

            for (int i = 0; i < _queue.Count; i++)
            {
                NewsCandidate q = _queue[i];
                if (q.Kind != c.Kind || q.Stage != c.Stage
                    || !string.Equals(q.StoryKey, c.StoryKey, StringComparison.Ordinal)) continue;
                // One story: the newer occurrence refreshes the queued one rather than queueing twice.
                q.Merged++;
                MergeStations(q, c);
                q.Magnitude = Math.Max(q.Magnitude, c.Magnitude);
                q.Major |= c.Major;
                q.NamesPlayerFaction |= c.NamesPlayerFaction;
                if (c.ExpiresUtc > q.ExpiresUtc) q.ExpiresUtc = c.ExpiresUtc;
                if (c.Slots != null) q.Slots = c.Slots;
                if (c.Fact != null) q.Fact = c.Fact;
                if (c.Momentum.HasValue) q.Momentum = c.Momentum;
                Stats.Merged++;
                if (Trace != null) Trace(TraceLine("NEWS_CANDIDATE", c, now) + " merged");
                return;
            }

            if (IsStageChange(c.Kind))
                for (int i = _queue.Count - 1; i >= 0; i--)
                {
                    NewsCandidate q = _queue[i];
                    if (!IsStageChange(q.Kind) || !string.Equals(q.StoryKey, c.StoryKey, StringComparison.Ordinal)) continue;
                    // The story has moved on; the older change would now be stale news.
                    _queue.RemoveAt(i);
                    Stats.Superseded++;
                    if (Trace != null) Trace(TraceLine("NEWS_REJECTED", q, now) + " reason=superseded");
                }

            _queue.Add(c);
            if (Trace != null) Trace(TraceLine("NEWS_CANDIDATE", c, now) + " queued");
            if (_queue.Count <= QueueCap) return;

            _queue.Sort(CompareQueued);
            NewsCandidate dropped = _queue[_queue.Count - 1];
            _queue.RemoveAt(_queue.Count - 1);
            Stats.Dropped++;
            if (Trace != null) Trace(TraceLine("NEWS_REJECTED", dropped, now) + " reason=queue-full");
        }

        private static void MergeStations(NewsCandidate queued, NewsCandidate newer)
        {
            if (queued.Stations == null)
            {
                queued.Stations = new List<string>();
                if (queued.Slot("station") != null) queued.Stations.Add(queued.Slot("station"));
            }
            string station = newer.Slot("station");
            if (station != null && !queued.Stations.Contains(station)) queued.Stations.Add(station);
        }

        private static bool IsStageChange(NewsCandidateKind k)
        {
            return k == NewsCandidateKind.Stage || k == NewsCandidateKind.Resolved;
        }

        /// <summary>
        /// The novelty rule: a key whose last publication, inside <see cref="FactionTuning.NewsNoveltyHours"/>,
        /// was of the same kind and stage is not published again. A changed stage, a resolution, a
        /// contradiction, and a long-running story's ongoing and tide items are not held back (those two
        /// are spaced by their own refresh and dwell).
        /// </summary>
        private bool PublishedRecently(NewsCandidate c, DateTime now, FactionTuning t)
        {
            if (c.Kind == NewsCandidateKind.Ongoing || c.Kind == NewsCandidateKind.Tide) return false;
            for (int i = _ring.Count - 1; i >= 0; i--)
            {
                NewsItem item = _ring[i];
                if ((now - item.Utc).TotalHours >= t.NewsNoveltyHours) return false;   // the ring is oldest first
                if (!string.Equals(item.StoryKey, c.StoryKey, StringComparison.Ordinal)) continue;
                return item.Kind == c.Kind && item.Stage == c.Stage;
            }
            return false;
        }

        /// <summary>
        /// A <c>station-taken</c> between a pair whose <c>border</c> story is open at war (stage 3) feeds
        /// that story instead of queueing: the war's node balance, read on the next beat, carries it.
        /// A major one is still its own story. Returns the war's key when fed, null otherwise.
        /// </summary>
        private string WarFedBy(NewsCandidate c, FactionTuning t)
        {
            if (c.Archetype != NewsArchetype.StationTaken || c.Subjects.Length != 2 || IsMajor(c, t)) return null;
            string key = NewsArchetypes.StoryKey(NewsArchetype.Border, c.Subjects);
            NewsStoryDoc war = _stories.Get(key);
            return war != null && war.IsOpen && war.Stage >= 3 ? key : null;
        }

        private void ExpireQueue(DateTime now)
        {
            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                NewsCandidate c = _queue[i];
                if (now < c.ExpiresUtc) continue;
                _queue.RemoveAt(i);
                Stats.Expired++;
                if (Trace != null) Trace(TraceLine("NEWS_REJECTED", c, now) + " reason=expired");
            }
        }

        private static int CompareQueued(NewsCandidate a, NewsCandidate b)
        {
            int byScore = b.Score.CompareTo(a.Score);
            if (byScore != 0) return byScore;
            int byTime = a.CreatedUtc.CompareTo(b.CreatedUtc);
            if (byTime != 0) return byTime;
            return string.CompareOrdinal(a.StoryKey, b.StoryKey);
        }

        // ---- publication ----

        private void Serve(NewsContext ctx)
        {
            FactionTuning t = ctx.Tuning;
            while (_queue.Count > 0)
            {
                for (int i = 0; i < _queue.Count; i++) _queue[i].Score = NewsScoring.Score(_queue[i], _ring, ctx.Now, t);
                _queue.Sort(CompareQueued);
                NewsCandidate best = _queue[0];
                if (best.QuietFloor && best.Kind == NewsCandidateKind.Standing)
                {
                    // An open long-running story's ongoing item outranks every standing ranking.
                    int ongoing = _queue.FindIndex(q => q.Kind == NewsCandidateKind.Ongoing);
                    if (ongoing > 0)
                    {
                        best = _queue[ongoing];
                        _queue.RemoveAt(ongoing);
                        _queue.Insert(0, best);
                    }
                }
                bool major = IsMajor(best, t);

                bool borrowed = false;
                if (!_budget.TryTake())
                {
                    if (!major || !_budget.TryBorrow(ctx.Now))
                    {
                        if (Trace != null)
                            for (int i = 0; i < _queue.Count; i++)
                                Trace(TraceLine("NEWS_WAITING", _queue[i], ctx.Now) + " reason=no-token");
                        break;
                    }
                    borrowed = true;
                }

                _queue.RemoveAt(0);
                NewsItem item = Publish(best, major, ctx);
                if (item == null)
                {
                    _budget.Level += 1.0;   // nothing went out; the token is not spent
                    if (borrowed) _budget.LastBorrowUtc = DateTime.MinValue;
                    continue;
                }
                if (borrowed) Stats.Borrowed++;
                DropQuietFloor(ctx.Now, "quiet-floor-served");   // the quiet is over
            }
            DropQuietFloor(ctx.Now, "quiet-floor-beat-over");
        }

        /// <summary>Drops every queued quiet-floor candidate: something went out, or their beat is over.</summary>
        private void DropQuietFloor(DateTime now, string reason)
        {
            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                if (!_queue[i].QuietFloor) continue;
                if (Trace != null) Trace(TraceLine("NEWS_REJECTED", _queue[i], now) + " reason=" + reason);
                _queue.RemoveAt(i);
            }
        }

        public static bool IsMajor(NewsCandidate c, FactionTuning t)
        {
            return c.Major || c.Score >= t.NewsMajorScore;
        }

        private NewsItem Publish(NewsCandidate c, bool major, NewsContext ctx)
        {
            NewsStoryDoc story = _stories.Get(c.StoryKey);
            long id = _seq + 1;
            if (c.Merged > 0)
            {
                c.WithSlot("count", NewsWords.Count(c.Merged + 1));
                if (c.Stations != null && c.Stations.Count == c.Merged + 1 && c.Stations.Count <= NewsDigestLog.StationCap)
                    c.WithSlot("stations", NewsWords.List(c.Stations));
            }
            NewsSource source = NewsVoiceSelector.Select(c, ctx, story, id, _voices);
            NewsTemplateRow row = NewsTemplates.Find(c, source.Voice);
            if (row == null && !source.IsWire)
            {
                source = NewsSource.WireSource;
                row = NewsTemplates.Find(c, NewsVoice.Wire);
            }
            if (row == null || row.Variants == null || row.Variants.Length == 0)
            {
                Reject(c, ctx.Now, "no-template");
                return null;
            }

            int last = story != null ? story.LastVariant : -1;
            int variant = NewsTemplates.ChooseVariant(c.StoryKey, c.Stage, id, row.Variants.Length, last);
            string unresolved;
            string headline = NewsTemplates.Render(row.Variants[variant], c, out unresolved);
            if (headline == null)
            {
                Reject(c, ctx.Now, "unresolved-slot:" + unresolved);
                return null;
            }

            _seq = id;
            var item = new NewsItem
            {
                Id = id,
                Utc = ctx.Now,
                Archetype = c.Archetype,
                Stage = c.Stage,
                Kind = c.Kind,
                Major = major,
                Claim = c.Claim && !source.IsWire,
                Voice = source.Voice,
                SourceTag = source.Tag,
                SourceName = source.Name,
                Headline = headline,
                Subjects = c.Subjects.Length == 0 ? null : (string[])c.Subjects.Clone(),
                StoryKey = c.StoryKey,
                Score = Math.Round(c.Score, 4),
                Fact = c.Fact,
                Variant = variant,
            };
            _ring.Add(item);
            TrimRing(ctx.Tuning.NewsRingCap);
            _revision++;
            _lastPublished.Add(item);

            Remember(c, item, source, ctx.Now);

            Stats.Published++;
            if (major) Stats.PublishedMajor++;
            if (c.Kind == NewsCandidateKind.Standing) Stats.StandingTaken++;
            int n;
            Stats.ByArchetype.TryGetValue(c.Archetype, out n);
            Stats.ByArchetype[c.Archetype] = n + 1;
            return item;
        }

        /// <summary>Updates the story's memory for what was just published.</summary>
        private void Remember(NewsCandidate c, NewsItem item, NewsSource source, DateTime now)
        {
            NewsStoryDoc s;
            switch (c.Kind)
            {
                case NewsCandidateKind.Stage:
                    s = _stories.NoteStage(c.StoryKey, c.Archetype, item.Subjects, c.Stage, now, c.Momentum);
                    s.MomentumAtLast = c.Momentum ?? s.MomentumAtLast;
                    break;
                case NewsCandidateKind.Resolved:
                    s = _stories.NoteStage(c.StoryKey, c.Archetype, item.Subjects, 0, now, c.Momentum);
                    break;
                case NewsCandidateKind.Ongoing:
                case NewsCandidateKind.Tide:
                    s = _stories.GetOrAdd(c.StoryKey, c.Archetype, item.Subjects);
                    s.MomentumAtLast = c.Momentum ?? s.MomentumAtLast;
                    s.LastMomentumClass = c.MomentumClass;
                    break;
                case NewsCandidateKind.Contradiction:
                    s = _stories.GetOrAdd(c.StoryKey, c.Archetype, item.Subjects);
                    s.ContradictionCondition = null;
                    s.ClaimSourceTag = null;
                    break;
                default:   // Event, Standing: a single occurrence, closed as soon as it is told
                    s = _stories.GetOrAdd(c.StoryKey, c.Archetype, item.Subjects);
                    s.Stage = 0;
                    s.ClosedUtc = now;
                    if (c.Kind == NewsCandidateKind.Standing && c.Answer != null)
                        _rankings.Note(RankingStoryDetector.KindName(c.Stage), c.Answer, now);
                    break;
            }
            s.LastPublishedUtc = now;
            s.LastVariant = item.Variant;
            if (!source.IsWire) s.LastSpeakerTag = source.Tag;
            if (item.Claim && !string.IsNullOrEmpty(c.ContradictionCondition))
            {
                s.ContradictionCondition = c.ContradictionCondition;
                s.ClaimSourceTag = source.Tag;
            }
        }

        private void Reject(NewsCandidate c, DateTime now, string reason)
        {
            Stats.Rejected++;
            if (Trace != null) Trace(TraceLine("NEWS_REJECTED", c, now) + " reason=" + reason);
        }

        /// <summary>Evicts the oldest routine item first, the oldest major only once no routine one is
        /// left.</summary>
        private void TrimRing(int cap)
        {
            if (cap < 1) cap = 1;
            while (_ring.Count > cap)
            {
                int victim = -1;
                for (int i = 0; i < _ring.Count; i++)
                {
                    if (_ring[i].Major) continue;
                    victim = i;
                    break;
                }
                _ring.RemoveAt(victim >= 0 ? victim : 0);
            }
        }

        private static string TraceLine(string verb, NewsCandidate c, DateTime now)
        {
            return verb + " key=" + c.StoryKey
                   + " kind=" + c.Kind
                   + " stage=" + c.Stage.ToString(CultureInfo.InvariantCulture)
                   + " score=" + c.Score.ToString("0.000", CultureInfo.InvariantCulture)
                   + (c.Major ? " major" : "")
                   + " origin=" + (c.Origin ?? "?")
                   + (c.Fact != null ? " fact=\"" + c.Fact + "\"" : "");
        }

        // ---- persistence ----

        /// <summary>The desk's persisted state. Empty collections are null so the file omits them.</summary>
        public NewsDoc ToDoc()
        {
            List<NewsStoryDoc> stories = _stories.Snapshot();
            List<NewsRankingDoc> rankings = _rankings.Snapshot();
            return new NewsDoc
            {
                Version = DocVersion,
                Seq = _seq,
                Items = _ring.Count == 0 ? null : new List<NewsItem>(_ring),
                Stories = stories.Count == 0 ? null : stories,
                Rankings = rankings.Count == 0 ? null : rankings,
                WatchedSince = _watched.Snapshot(),
                BaselineSettled = _watched.SettledSnapshot(),
                BucketLevel = _budget != null ? _budget.Level : 0.0,
                BucketRefillUtc = _budget != null ? _budget.RefillUtc : DateTime.MinValue,
                LastBorrowUtc = _budget != null ? _budget.LastBorrowUtc : DateTime.MinValue,
                Digest = _digest.ToDoc(),
            };
        }

        /// <summary>Restores a desk from <paramref name="doc"/>. A null doc, or one with no bucket
        /// stamp, starts with a full bucket at the first step.</summary>
        public void Load(NewsDoc doc, FactionTuning tuning)
        {
            _ring.Clear();
            _queue.Clear();
            _lastPublished.Clear();
            _stories.Load(null);
            _rankings.Load(null);
            _watched.Load(null, null);
            _digest.Load(null);
            _budget = null;
            _seq = 0;
            if (doc == null) { _revision = 0; return; }

            _seq = Math.Max(0, doc.Seq);
            if (doc.Items != null)
                for (int i = 0; i < doc.Items.Count; i++)
                    if (doc.Items[i] != null && !string.IsNullOrEmpty(doc.Items[i].Headline))
                    {
                        _ring.Add(doc.Items[i]);
                        if (doc.Items[i].Id > _seq) _seq = doc.Items[i].Id;
                    }
            _ring.Sort((a, b) => a.Id.CompareTo(b.Id));
            if (tuning != null) TrimRing(tuning.NewsRingCap);
            _stories.Load(doc.Stories);
            _rankings.Load(doc.Rankings);
            _watched.Load(doc.WatchedSince, doc.BaselineSettled);
            _digest.Load(doc.Digest);

            if (doc.BucketRefillUtc != DateTime.MinValue && tuning != null)
            {
                _budget = new NewsBudget
                {
                    Level = Math.Min(NewsBudget.Capacity(tuning), Math.Max(-1.0, doc.BucketLevel)),
                    RefillUtc = doc.BucketRefillUtc,
                    LastBorrowUtc = doc.LastBorrowUtc,
                };
            }
            _revision = _seq;
        }
    }
}
