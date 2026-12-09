using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// <c>war-weary</c>: war fatigue between a pair (<see cref="FactionState.Fatigue"/>, the higher of
    /// the two sides). Stage 1 at <see cref="Weary"/>, 2 at <see cref="Exhausted"/>, each exit a
    /// <see cref="FactionTuning.NewsHysteresisGap"/> below; resolved by a truce on either side or the
    /// fatigue fading.
    ///
    /// <para>The balance is <c>Fatigue(A toward B) - Fatigue(B toward A)</c>: <i>A tiring</i>,
    /// <i>both exhausted</i>, <i>B tiring</i>. Only pairs with fatigue recorded, and pairs with an open
    /// story, are read, so the pass costs nothing between wars.</para>
    /// </summary>
    public sealed class WarWearyStoryDetector : TrendStoryDetector
    {
        public const double Weary = 0.5;
        public const double Exhausted = 0.8;
        private static readonly double[] Enters = { Weary, Exhausted };

        public override string Name { get { return "war-weary"; } }
        public override NewsArchetype Archetype { get { return NewsArchetype.WarWeary; } }

        protected override void Sample(NewsContext ctx, List<NewsCandidate> found)
        {
            List<FactionState> active = Active(ctx);
            var byTag = new Dictionary<string, FactionState>(StringComparer.Ordinal);
            for (int i = 0; i < active.Count; i++) byTag[active[i].Tag] = active[i];
            CloseIneligible(ctx, byTag.ContainsKey);

            // Pairs to read: any fatigue recorded either way, and every open story.
            var pairs = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < active.Count; i++)
                foreach (KeyValuePair<string, double> kv in active[i].Fatigue)
                    if (kv.Value > 0 && byTag.ContainsKey(kv.Key) && kv.Key != active[i].Tag)
                        pairs.Add(PairId(active[i].Tag, kv.Key));
            foreach (NewsStoryDoc s in ctx.Stories.All)
                if (s.Archetype == Archetype && s.IsOpen && s.Subjects != null && s.Subjects.Length == 2
                    && byTag.ContainsKey(s.Subjects[0]) && byTag.ContainsKey(s.Subjects[1]))
                    pairs.Add(PairId(s.Subjects[0], s.Subjects[1]));

            foreach (string id in pairs)
            {
                int bar = id.IndexOf('|');
                Pair(ctx, found, byTag[id.Substring(0, bar)], byTag[id.Substring(bar + 1)]);
            }
        }

        private static string PairId(string x, string y)
        {
            return string.CompareOrdinal(x, y) < 0 ? x + "|" + y : y + "|" + x;
        }

        private void Pair(NewsContext ctx, List<NewsCandidate> found, FactionState a, FactionState b)
        {
            FactionTuning t = ctx.Tuning;
            string[] subjects = { a.Tag, b.Tag };
            string key = NewsArchetypes.StoryKey(Archetype, subjects);
            NewsStoryDoc story = ctx.Stories.Get(key);
            int current = story != null && story.IsOpen ? story.Stage : 0;

            double fa = Get(a.Fatigue, b.Tag), fb = Get(b.Fatigue, a.Tag);
            double level = Math.Max(fa, fb);
            bool truce = Diplomacy.UnderTruce(a, b.Tag, ctx.Now) || Diplomacy.UnderTruce(b, a.Tag, ctx.Now);
            int target = truce ? 0 : LadderTarget(current, level, Enters, t.NewsHysteresisGap);
            if (target == 0 && current == 0 && story == null) { Tracker.Forget(key); return; }

            bool player = a.IsPlayerFaction || b.IsPlayerFaction;
            string fact = "war-weary " + a.Tag + "/" + b.Tag
                          + " fatigue=" + fa.ToString("0.000", CultureInfo.InvariantCulture)
                          + "/" + fb.ToString("0.000", CultureInfo.InvariantCulture) + (truce ? " truce" : "");
            Track(ctx, found, subjects, target, fa - fb, (kind, stage) => new NewsCandidate
            {
                Subjects = (string[])subjects.Clone(),
                Magnitude = kind == NewsCandidateKind.Resolved ? 0.6
                    : Past(level, Enters[stage - 1], stage < Enters.Length ? Enters[stage] : 1.0),
                NamesPlayerFaction = player,
                Fact = fact,
            });
        }
    }
}
