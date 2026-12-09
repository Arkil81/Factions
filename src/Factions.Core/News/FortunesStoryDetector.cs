using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// <c>fortunes</c>: a faction's station count against its own count one
    /// <see cref="FactionTuning.NewsTrendWindowHours"/> ago. Stage 1 <i>expanding</i> on a gain of at
    /// least <see cref="MinStations"/> stations and <see cref="Enter"/> of the earlier count; stage 2
    /// <i>in retreat</i> on the same loss. The stages are states, not degrees; each holds while the
    /// faction is still at least one station up (down) on a window ago, and the resolution names the
    /// state left. Station counts swing with every capture, so a change must hold for
    /// <see cref="DwellFactor"/> dwells, not one.
    ///
    /// <para>The earlier counts are this detector's own samples, one per beat, not persisted: after a
    /// restart nothing is compared until a window has passed. Resurgent factions are not read (their
    /// ground is the pirate stories'), nor a faction holding no station: losing the last one is the
    /// fall's story, and its open story closes without a headline.</para>
    /// </summary>
    public sealed class FortunesStoryDetector : TrendStoryDetector
    {
        public const int Expanding = 1;
        public const int Retreat = 2;
        /// <summary>Fewest stations gained or lost that open a story.</summary>
        public const int MinStations = 3;
        /// <summary>Change, as a share of the earlier count, that opens a story.</summary>
        public const double Enter = 0.25;
        /// <summary>Dwells a stage change must hold.</summary>
        public const double DwellFactor = 4.0;

        public FortunesStoryDetector() : base(DwellFactor) { }

        private struct Count
        {
            public DateTime Utc;
            public int Stations;
        }

        private readonly Dictionary<string, List<Count>> _history = new Dictionary<string, List<Count>>(StringComparer.Ordinal);

        public override string Name { get { return "fortunes"; } }
        public override NewsArchetype Archetype { get { return NewsArchetype.Fortunes; } }
        protected override bool StagesAreDegrees { get { return false; } }

        protected override void Sample(NewsContext ctx, List<NewsCandidate> found)
        {
            FactionTuning t = ctx.Tuning;
            var read = new List<FactionState>();
            foreach (FactionState s in Active(ctx))
                if (!Resurgence.IsResurgent(s.Tag, t) && ctx.NodeCount(s.Tag) > 0) read.Add(s);
            var eligible = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < read.Count; i++) eligible.Add(read[i].Tag);
            CloseIneligible(ctx, eligible.Contains);
            var gone = new List<string>();
            foreach (string tag in _history.Keys) if (!eligible.Contains(tag)) gone.Add(tag);
            for (int i = 0; i < gone.Count; i++) _history.Remove(gone[i]);

            double window = t.NewsTrendWindowHours;
            if (window <= 0) return;
            DateTime cutoff = ctx.Now.AddHours(-window);

            for (int i = 0; i < read.Count; i++)
            {
                FactionState f = read[i];
                int now = ctx.NodeCount(f.Tag);
                List<Count> h;
                if (!_history.TryGetValue(f.Tag, out h)) { h = new List<Count>(); _history[f.Tag] = h; }
                h.Add(new Count { Utc = ctx.Now, Stations = now });
                // Keep one sample at or before the cutoff: the count one window ago.
                while (h.Count >= 2 && h[1].Utc <= cutoff) h.RemoveAt(0);
                bool have = h[0].Utc <= cutoff;
                int then = h[0].Stations;

                string key = NewsArchetypes.StoryKey(Archetype, new[] { f.Tag });
                NewsStoryDoc story = ctx.Stories.Get(key);
                int current = story != null && story.IsOpen ? story.Stage : 0;
                int target = have ? Target(current, now, then) : current;
                if (target == 0 && current == 0 && story == null) { Tracker.Forget(key); continue; }

                double rel = (now - then) / (double)Math.Max(then, 1);
                bool player = f.IsPlayerFaction;
                string tag = f.Tag;
                Track(ctx, found, new[] { tag }, target, null, (kind, stage) => new NewsCandidate
                {
                    Subjects = new[] { tag },
                    Magnitude = kind == NewsCandidateKind.Resolved ? 0.6 : Past(Math.Abs(rel), Enter, 1.0),
                    NamesPlayerFaction = player,
                    Fact = "fortunes " + tag + " stations=" + now.ToString(CultureInfo.InvariantCulture)
                           + " window_ago=" + then.ToString(CultureInfo.InvariantCulture),
                });
            }
        }

        /// <summary>1 expanding, 2 in retreat, 0 neither, from <paramref name="current"/>, the count now
        /// and the count one window ago.</summary>
        public static int Target(int current, int now, int then)
        {
            int delta = now - then;
            double rel = delta / (double)Math.Max(then, 1);
            bool up = delta >= MinStations && rel >= Enter;
            bool down = -delta >= MinStations && -rel >= Enter;
            bool holdUp = delta >= 1;
            bool holdDown = delta <= -1;
            if (current == Expanding) return holdUp ? Expanding : down ? Retreat : 0;
            if (current == Retreat) return holdDown ? Retreat : up ? Expanding : 0;
            return up ? Expanding : down ? Retreat : 0;
        }
    }
}
