using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// The shared half of every level-triggered detector (docs/news-broadcasts.md, Trend stories and
    /// Long-running stories). A subclass samples a level on the news beat and turns it into a target
    /// stage, applying its own enter-above, exit-below thresholds; <see cref="Track"/> then applies the
    /// other two guards:
    /// <list type="number">
    /// <item><b>Dwell</b>: the target must hold for <see cref="FactionTuning.NewsTrendDwellMinutes"/>
    /// (<see cref="NewsTrendTracker"/>).</item>
    /// <item><b>Persisted stage memory</b>: the current stage is read from, and a confirmed change written
    /// to, <see cref="NewsContext.Stories"/> at once (<see cref="NewsStories.NoteStage"/>), whether or not
    /// the candidate it makes is ever published. A restart reloads the stage, so the first beat finds
    /// nothing new.</item>
    /// <item><b>Baseline</b>: a story that opens inside the archetype's baseline window
    /// (<see cref="BaselineUntil"/>) is a level that already held when the desk began watching. Its
    /// stage is recorded and its candidate is marked <see cref="NewsCandidate.Baseline"/>, which the
    /// desk does not publish. After the window it is an open story like any other.</item>
    /// </list>
    /// An open story that can run long (<see cref="NewsMomentum.RunsLong"/>) and has not changed stage
    /// also makes an <i>ongoing</i> item once <see cref="FactionTuning.NewsRefreshHours"/> have passed
    /// since its last publication (or, on a beat the quiet floor is due, once
    /// <see cref="FactionTuning.NewsNoveltyHours"/> have, marked <see cref="NewsCandidate.QuietFloor"/>),
    /// and a <i>tide</i> item when its momentum class flips and holds for four dwells.
    /// </summary>
    public abstract class TrendStoryDetector : INewsDetector
    {
        protected readonly NewsTrendTracker Tracker;
        private DateTime _baselineUntil = DateTime.MinValue;

        /// <param name="stageDwellFactor">How many <see cref="FactionTuning.NewsTrendDwellMinutes"/> a
        /// stage change must hold before it counts; 1 unless a level is noisy.</param>
        protected TrendStoryDetector(double stageDwellFactor = 1.0)
        {
            Tracker = new NewsTrendTracker(stageDwellFactor);
        }

        public abstract string Name { get; }
        public abstract NewsArchetype Archetype { get; }

        /// <summary>Whether a higher stage is a stronger form of a lower one, so a fall to a lower stage
        /// is the story easing (<see cref="NewsMomentum.Eased"/>). False for a ladder whose stages are
        /// different states rather than degrees.</summary>
        protected virtual bool StagesAreDegrees { get { return true; } }

        public void Detect(NewsContext ctx, List<NewsCandidate> found)
        {
            if (!ctx.IsBeat) return;
            _baselineUntil = ctx.Watched != null
                ? BaselineUntil(ctx.Watched.Observe(Archetype, ctx.Now), ctx.Tuning)
                : DateTime.MinValue;
            Sample(ctx, found);
            if (ctx.Watched != null && ctx.Now > _baselineUntil && !ctx.Watched.IsSettled(Archetype))
                ctx.Watched.Settle(Archetype);
            Tracker.Bound();
        }

        /// <summary>
        /// The end of the baseline window for an archetype first sampled at <paramref name="watchedSince"/>:
        /// one stage dwell plus one beat. A level that already qualifies on the first beat starts its dwell
        /// there and is confirmed on the first beat at or past one dwell later, which falls inside the
        /// following beat. A story that opens later needed a level the desk saw below its stage first.
        /// </summary>
        public DateTime BaselineUntil(DateTime watchedSince, FactionTuning t)
        {
            if (watchedSince == DateTime.MinValue) return DateTime.MinValue;
            return watchedSince + Tracker.StageDwell(t) + TimeSpan.FromSeconds(Math.Max(1.0, t.NewsBeatSeconds));
        }

        /// <summary>Reads the levels and calls <see cref="Track"/> once per subject set sampled.</summary>
        protected abstract void Sample(NewsContext ctx, List<NewsCandidate> found);

        /// <summary>
        /// Makes the candidate for a stage, a resolution, an ongoing or a tide item: subjects, magnitude,
        /// word slots, fact. <see cref="Track"/> sets the archetype, kind, stage, momentum and origin.
        /// For a resolution, <c>stage</c> is the stage being left.
        /// </summary>
        protected delegate NewsCandidate MakeCandidate(NewsCandidateKind kind, int stage);

        /// <summary>
        /// One sample of one story. <paramref name="subjects"/> are in slot order (sorted, for a symmetric
        /// archetype); <paramref name="target"/> is the stage the level asks for, hysteresis already
        /// applied against the story's current stage; <paramref name="balance"/> is the story's momentum
        /// balance now, or null when it has none.
        /// </summary>
        protected void Track(NewsContext ctx, List<NewsCandidate> found, string[] subjects, int target,
                             double? balance, MakeCandidate make)
        {
            NewsArchetype a = Archetype;
            string key = NewsArchetypes.StoryKey(a, subjects);
            NewsStoryDoc story = ctx.Stories.Get(key);
            int current = story != null && story.IsOpen ? story.Stage : 0;
            int confirmed = Tracker.Confirm(key, current, target, ctx.Now, ctx.Tuning);

            if (confirmed != current)
            {
                Tracker.HoldTide(key, null, ctx.Now, ctx.Tuning);
                ctx.Stories.NoteStage(key, a, subjects, confirmed, ctx.Now, balance);
                NewsCandidateKind kind = confirmed > 0 ? NewsCandidateKind.Stage : NewsCandidateKind.Resolved;
                NewsCandidate c = make(kind, confirmed > 0 ? confirmed : current);
                if (c == null) return;
                Stamp(c, kind, confirmed > 0 ? confirmed : current, balance);
                if (confirmed > 0 && confirmed < current && StagesAreDegrees) c.MomentumClass = NewsMomentum.Eased;
                c.Baseline = current == 0 && confirmed > 0 && ctx.Now <= _baselineUntil;
                found.Add(c);
                return;
            }

            if (current <= 0 || !balance.HasValue || !NewsMomentum.RunsLong(a, current))
            {
                Tracker.HoldTide(key, null, ctx.Now, ctx.Tuning);
                return;
            }
            LongRunning(ctx, found, story, current, balance.Value, make);
        }

        private void LongRunning(NewsContext ctx, List<NewsCandidate> found, NewsStoryDoc story, int stage,
                                 double balance, MakeCandidate make)
        {
            FactionTuning t = ctx.Tuning;
            NewsArchetype a = Archetype;
            if (!story.MomentumAtLast.HasValue) story.MomentumAtLast = balance;   // a story loaded without samples
            if (!story.MomentumAtOpen.HasValue) story.MomentumAtOpen = balance;
            double delta = balance - story.MomentumAtLast.Value;
            int direction = NewsMomentum.Direction(delta, t);
            string cls = NewsMomentum.Class(a, direction);
            bool strong = Math.Abs(delta) >= t.NewsMomentumStrong;
            TimeSpan age = ctx.Now - story.OpenedUtc;
            if (story.OpenedUtc == DateTime.MinValue || age < TimeSpan.Zero) age = TimeSpan.Zero;

            // Turn of the tide: a decisive class against the one last published, held for four dwells.
            int previous = NewsMomentum.DirectionOf(story.LastMomentumClass);
            bool flip = direction != 0 && previous != 0 && direction != previous;
            if (Tracker.HoldTide(story.Key, flip ? cls : null, ctx.Now, t))
            {
                NewsCandidate tide = make(NewsCandidateKind.Tide, stage);
                if (tide != null)
                {
                    Stamp(tide, NewsCandidateKind.Tide, stage, balance);
                    tide.MomentumClass = cls;
                    tide.Magnitude = Math.Max(0.6, NewsScoring.OngoingMagnitude(age, true, t));
                    Words(tide, age, strong);
                    tide.Fact = (tide.Fact ?? story.Key) + " tide " + Delta(story, balance);
                    found.Add(tide);
                }
                return;
            }

            // The refresh, or, when the quiet floor is due, the novelty window: an ongoing item is the
            // floor's first choice, ahead of any ranking.
            DateTime last = story.LastPublishedUtc > story.OpenedUtc ? story.LastPublishedUtc : story.OpenedUtc;
            double since = (ctx.Now - last).TotalHours;
            bool early = false;
            if (since < t.NewsRefreshHours)
            {
                if (!ctx.QuietFloorDue || since < t.NewsNoveltyHours) return;
                early = true;
            }

            NewsCandidate ongoing = make(NewsCandidateKind.Ongoing, stage);
            if (ongoing == null) return;
            Stamp(ongoing, NewsCandidateKind.Ongoing, stage, balance);
            ongoing.MomentumClass = cls;
            ongoing.Magnitude = NewsScoring.OngoingMagnitude(age, direction != 0, t);
            ongoing.QuietFloor = early;
            Words(ongoing, age, strong);
            ongoing.Fact = (ongoing.Fact ?? story.Key) + " ongoing " + Delta(story, balance);
            found.Add(ongoing);
        }

        private void Stamp(NewsCandidate c, NewsCandidateKind kind, int stage, double? balance)
        {
            c.Archetype = Archetype;
            c.Kind = kind;
            c.Stage = stage;
            c.Momentum = balance;
            c.Origin = Name;
        }

        private static void Words(NewsCandidate c, TimeSpan age, bool strong)
        {
            c.WithSlot("AgeBand", NewsWords.AgeBand(age));
            c.WithSlot("adverb", NewsWords.Adverb(strong));
        }

        private static string Delta(NewsStoryDoc s, double balance)
        {
            return "balance=" + balance.ToString("0.000", CultureInfo.InvariantCulture)
                   + " last=" + (s.MomentumAtLast ?? balance).ToString("0.000", CultureInfo.InvariantCulture)
                   + " open=" + (s.MomentumAtOpen ?? balance).ToString("0.000", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Closes, without a candidate, every open story of this archetype a subject of which is no longer
        /// <paramref name="eligible"/> (fallen, dormant, unregistered): the event that removed it is its
        /// own story.
        /// </summary>
        protected void CloseIneligible(NewsContext ctx, Func<string, bool> eligible)
        {
            List<NewsStoryDoc> close = null;
            foreach (NewsStoryDoc s in ctx.Stories.All)
            {
                if (s.Archetype != Archetype || !s.IsOpen || s.Subjects == null) continue;
                for (int i = 0; i < s.Subjects.Length; i++)
                {
                    if (eligible(s.Subjects[i])) continue;
                    if (close == null) close = new List<NewsStoryDoc>();
                    close.Add(s);
                    break;
                }
            }
            if (close == null) return;
            for (int i = 0; i < close.Count; i++)
            {
                ctx.Stories.NoteStage(close[i].Key, Archetype, close[i].Subjects, 0, ctx.Now, null);
                Tracker.Forget(close[i].Key);
            }
        }

        // ---- shared helpers ----

        /// <summary>
        /// The stage a level asks for on a ladder of enter thresholds (<paramref name="enters"/>[0] opens
        /// stage 1), with each stage's exit <paramref name="gap"/> below its enter: from
        /// <paramref name="current"/> it climbs while the level reaches the next enter and falls while it
        /// is under the current stage's exit.
        /// </summary>
        public static int LadderTarget(int current, double level, double[] enters, double gap)
        {
            int t = Math.Max(0, Math.Min(current, enters.Length));
            while (t < enters.Length && level >= enters[t]) t++;
            while (t > 0 && level < enters[t - 1] - gap) t--;
            return t;
        }

        /// <summary>0.6 at <paramref name="enter"/>, rising to 1 at <paramref name="next"/>: how far past
        /// its threshold a level is.</summary>
        public static double Past(double level, double enter, double next)
        {
            double span = Math.Max(1e-6, next - enter);
            return 0.6 + 0.4 * MathUtil.Clamp01((level - enter) / span);
        }

        /// <summary>The factions a trend may name: registered, not the neutral graveyard, not dormant;
        /// in tag order, each once.</summary>
        public static List<FactionState> Active(NewsContext ctx)
        {
            var list = new List<FactionState>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (ctx.States == null) return list;
            for (int i = 0; i < ctx.States.Count; i++)
            {
                FactionState s = ctx.States[i];
                if (s == null || string.IsNullOrEmpty(s.Tag) || s.Tag == NeutralFaction.Tag) continue;
                if (FactionLifecycle.IsDormant(s, ctx.Now) || !seen.Add(s.Tag)) continue;
                list.Add(s);
            }
            list.Sort((x, y) => string.CompareOrdinal(x.Tag, y.Tag));
            return list;
        }

        protected static double Get(Dictionary<string, double> d, string key)
        {
            double v;
            return key != null && d.TryGetValue(key, out v) ? v : 0.0;
        }

        protected static bool Within(Dictionary<string, DateTime> d, string key, DateTime now, double hours)
        {
            DateTime at;
            return key != null && d.TryGetValue(key, out at) && (now - at).TotalHours <= hours;
        }
    }
}
