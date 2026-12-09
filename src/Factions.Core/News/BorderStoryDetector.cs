using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// <c>border</c>: two factions pressing on each other's ground. The level is the lower of
    /// <c>Pressure(A,B)</c> and <c>Pressure(B,A)</c> (<see cref="IInfluenceField.Pressure"/>, the read
    /// <see cref="Diplomacy.Drift"/> biases standing by), so both sides must feel it.
    /// <list type="bullet">
    /// <item>1 <i>dispute</i>: the level at or above <see cref="Enter"/>; exit a gap below.</item>
    /// <item>2 <i>skirmishes</i>: a dispute in which the pair has exchanged blows inside
    /// <see cref="FactionTuning.NewsTrendWindowHours"/> (<see cref="FactionState.LastHostileActUtc"/>).</item>
    /// <item>3 <i>war</i>: war fatigue accruing on either side (<see cref="FactionState.Fatigue"/> at or
    /// above <see cref="WarFatigueEnter"/>), whatever the pressure; it ends when the fatigue has faded.</item>
    /// <item>resolved: a truce on either side, or every condition gone.</item>
    /// </list>
    /// The balance for the conflict stages is <c>{A}</c>'s share of the pair's stations,
    /// <c>nodes(A) / (nodes(A) + nodes(B))</c>, the figure every player sees on the map.
    ///
    /// <para><b>Cost.</b> Two <c>Pressure</c> reads per pair, each a pass over the graph's nodes. At most
    /// <see cref="PairsPerBeat"/> pairs are read per beat, round-robin, so a large roster spreads its
    /// pairs across beats.</para>
    /// </summary>
    public sealed class BorderStoryDetector : TrendStoryDetector
    {
        /// <summary>Two-way pressure that opens a dispute.</summary>
        public const double Enter = 0.25;
        /// <summary>War fatigue, on either side, that makes the story a war.</summary>
        public const double WarFatigueEnter = 0.05;
        public const int PairsPerBeat = 128;

        private int _cursor;

        public override string Name { get { return "border"; } }
        public override NewsArchetype Archetype { get { return NewsArchetype.Border; } }

        protected override void Sample(NewsContext ctx, List<NewsCandidate> found)
        {
            List<FactionState> landed = new List<FactionState>();
            foreach (FactionState s in Active(ctx))
                if (ctx.NodeCount(s.Tag) > 0) landed.Add(s);
            var eligible = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < landed.Count; i++) eligible.Add(landed[i].Tag);
            CloseIneligible(ctx, eligible.Contains);
            if (ctx.World == null || ctx.World.Influence == null) return;

            int n = landed.Count;
            int pairs = n * (n - 1) / 2;
            if (pairs == 0) return;
            int budget = Math.Min(pairs, PairsPerBeat);
            if (_cursor >= pairs) _cursor = 0;
            int index = 0;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++, index++)
                {
                    int offset = (index - _cursor + pairs) % pairs;
                    if (offset >= budget) continue;
                    Pair(ctx, found, landed[i], landed[j]);
                }
            _cursor = (_cursor + budget) % pairs;
        }

        private void Pair(NewsContext ctx, List<NewsCandidate> found, FactionState a, FactionState b)
        {
            FactionTuning t = ctx.Tuning;
            DateTime now = ctx.Now;
            string[] subjects = { a.Tag, b.Tag };   // tag order: the key's order
            string key = NewsArchetypes.StoryKey(Archetype, subjects);
            NewsStoryDoc story = ctx.Stories.Get(key);
            int current = story != null && story.IsOpen ? story.Stage : 0;

            double pab = ctx.World.Influence.Pressure(a.Tag, b.Tag);
            double pba = ctx.World.Influence.Pressure(b.Tag, a.Tag);
            double level = Math.Min(pab, pba);
            double fatigue = Math.Max(Get(a.Fatigue, b.Tag), Get(b.Fatigue, a.Tag));
            bool blows = Within(a.LastHostileActUtc, b.Tag, now, t.NewsTrendWindowHours)
                         || Within(b.LastHostileActUtc, a.Tag, now, t.NewsTrendWindowHours);
            bool truce = Diplomacy.UnderTruce(a, b.Tag, now) || Diplomacy.UnderTruce(b, a.Tag, now);

            int target = 0;
            if (!truce)
            {
                bool dispute = level >= (current >= 1 ? Enter - t.NewsHysteresisGap : Enter);
                bool war = current >= 3 ? fatigue > Math.Max(0.0, WarFatigueEnter - t.NewsHysteresisGap) : fatigue >= WarFatigueEnter;
                if (war) target = 3;
                else if (dispute && blows) target = 2;
                else if (dispute) target = 1;
            }
            if (target == 0 && current == 0 && story == null) { Tracker.Forget(key); return; }

            int na = ctx.NodeCount(a.Tag), nb = ctx.NodeCount(b.Tag);
            double balance = na + nb > 0 ? na / (double)(na + nb) : 0.5;
            bool player = a.IsPlayerFaction || b.IsPlayerFaction;
            string fact = "border " + a.Tag + "/" + b.Tag
                          + " pressure=" + pab.ToString("0.000", CultureInfo.InvariantCulture)
                          + "/" + pba.ToString("0.000", CultureInfo.InvariantCulture)
                          + " fatigue=" + fatigue.ToString("0.000", CultureInfo.InvariantCulture)
                          + " blows=" + (blows ? "yes" : "no") + (truce ? " truce" : "")
                          + " nodes=" + na.ToString(CultureInfo.InvariantCulture) + "/" + nb.ToString(CultureInfo.InvariantCulture);

            Track(ctx, found, subjects, target, balance, (kind, stage) =>
            {
                double mag;
                if (kind == NewsCandidateKind.Resolved) mag = 0.6;
                else if (stage >= 3) mag = 0.6 + 0.4 * MathUtil.Clamp01(fatigue);
                else if (stage == 2) mag = 0.7 + 0.3 * MathUtil.Clamp01(level);
                else mag = Past(level, Enter, 1.0);
                return new NewsCandidate
                {
                    Subjects = (string[])subjects.Clone(),
                    Magnitude = mag,
                    NamesPlayerFaction = player,
                    Fact = fact,
                };
            });
        }
    }
}
