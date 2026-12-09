using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// <c>trade-ties</c>: trades settled between a pair, either way round, inside
    /// <see cref="FactionTuning.NewsTrendWindowHours"/>, counted by <see cref="NewsTallies"/>. Stage 1
    /// <i>booming</i> at <see cref="Enter"/> trades; it resolves below <see cref="Exit"/>.
    ///
    /// <para>NPC pairs only, neither resurgent: a player faction's trade routes are its own intel.
    /// Only pairs with a trade in the window or an open story are read.</para>
    /// </summary>
    public sealed class TradeTiesStoryDetector : TrendStoryDetector
    {
        public const int Enter = 8;
        public const int Exit = 4;

        public override string Name { get { return "trade-ties"; } }
        public override NewsArchetype Archetype { get { return NewsArchetype.TradeTies; } }

        protected override void Sample(NewsContext ctx, List<NewsCandidate> found)
        {
            FactionTuning t = ctx.Tuning;
            var eligible = new HashSet<string>(StringComparer.Ordinal);
            foreach (FactionState s in Active(ctx))
                if (InsolventStoryDetector.Reads(s, t)) eligible.Add(s.Tag);
            CloseIneligible(ctx, eligible.Contains);
            if (ctx.Tallies == null) return;

            double window = Math.Max(0.0, t.NewsTrendWindowHours);
            var pairs = new SortedDictionary<string, string[]>(StringComparer.Ordinal);
            foreach (string[] p in ctx.Tallies.TradePairs())
                if (p.Length == 2) pairs[NewsArchetypes.StoryKey(Archetype, p)] = p;
            foreach (NewsStoryDoc s in ctx.Stories.All)
                if (s.Archetype == Archetype && s.IsOpen && s.Subjects != null && s.Subjects.Length == 2)
                    pairs[s.Key] = s.Subjects;

            foreach (KeyValuePair<string, string[]> kv in pairs)
            {
                string a = kv.Value[0], b = kv.Value[1];
                if (!eligible.Contains(a) || !eligible.Contains(b)) continue;
                int trades = ctx.Tallies.TradesBetween(a, b, ctx.Now, window);
                NewsStoryDoc story = ctx.Stories.Get(kv.Key);
                int current = story != null && story.IsOpen ? story.Stage : 0;
                int target = current >= 1 ? (trades >= Exit ? 1 : 0) : (trades >= Enter ? 1 : 0);
                if (target == 0 && current == 0 && story == null) { Tracker.Forget(kv.Key); continue; }

                string[] subjects = string.CompareOrdinal(a, b) <= 0 ? new[] { a, b } : new[] { b, a };
                Track(ctx, found, subjects, target, null, (kind, stage) => new NewsCandidate
                {
                    Subjects = (string[])subjects.Clone(),
                    Magnitude = kind == NewsCandidateKind.Resolved ? 0.6 : Past(trades, Enter, Enter * 3),
                    Fact = "trade-ties " + subjects[0] + "/" + subjects[1] + " trades=" + trades.ToString(CultureInfo.InvariantCulture)
                           + " window_h=" + window.ToString("0.#", CultureInfo.InvariantCulture),
                });
            }
        }
    }
}
