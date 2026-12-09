using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// <c>hoard</c>: a faction's share of the world's money (<see cref="HoardStrain.Shares"/>, the read
    /// the hoard strain itself runs on). Stage 1 <i>noticed</i> at
    /// <see cref="FactionTuning.HoardStrainShareFloor"/>, 2 <i>resented</i> at the midpoint, 3
    /// <i>crisis</i> at <see cref="FactionTuning.HoardStrainShareFull"/>; each exit sits
    /// <see cref="FactionTuning.NewsHysteresisGap"/> below its enter.
    ///
    /// <para>A share is a story only when it also stands out: stage 1 needs at least twice the even
    /// share (one over the number of factions holding money), and each higher stage at least a gap
    /// above the one below. In a roster of five, every faction holds a fifth on average, which is over
    /// the floor and is not hoarding.</para>
    ///
    /// <para>The balance is the share itself: <i>tightening</i>, <i>holding</i>, <i>easing</i>.</para>
    /// </summary>
    public sealed class HoardStoryDetector : TrendStoryDetector
    {
        public override string Name { get { return "hoard"; } }
        public override NewsArchetype Archetype { get { return NewsArchetype.Hoard; } }

        protected override void Sample(NewsContext ctx, List<NewsCandidate> found)
        {
            FactionTuning t = ctx.Tuning;
            List<FactionState> active = Active(ctx);
            var eligible = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < active.Count; i++) eligible.Add(active[i].Tag);
            CloseIneligible(ctx, eligible.Contains);
            if (active.Count < 2) return;

            Dictionary<string, double> shares = HoardStrain.Shares(ctx.States, ctx.World);
            int holders = 0;
            foreach (double v in shares.Values) if (v > 0) holders++;
            double[] enters = Enters(t, holders);
            if (enters == null) return;

            for (int i = 0; i < active.Count; i++)
            {
                string tag = active[i].Tag;
                double share = Get(shares, tag);
                string key = NewsArchetypes.StoryKey(Archetype, new[] { tag });
                NewsStoryDoc s = ctx.Stories.Get(key);
                int current = s != null && s.IsOpen ? s.Stage : 0;
                int target = LadderTarget(current, share, enters, t.NewsHysteresisGap);
                if (target == 0 && current == 0 && s == null) { Tracker.Forget(key); continue; }

                bool player = active[i].IsPlayerFaction;
                Track(ctx, found, new[] { tag }, target, share, (kind, stage) =>
                {
                    double mag = kind == NewsCandidateKind.Resolved ? 0.6
                        : Past(share, enters[stage - 1], stage < enters.Length ? enters[stage] : 1.0);
                    return new NewsCandidate
                    {
                        Subjects = new[] { tag },
                        Magnitude = mag,
                        NamesPlayerFaction = player,
                        Fact = "hoard " + tag + " share=" + share.ToString("0.000", CultureInfo.InvariantCulture)
                               + " holders=" + holders.ToString(CultureInfo.InvariantCulture)
                               + " enter=" + enters[Math.Max(0, Math.Min(stage, enters.Length) - 1)].ToString("0.000", CultureInfo.InvariantCulture),
                    }.WithSlot("shareWord", ShareWord(stage));
                });
            }
        }

        /// <summary>The three enter thresholds for a roster with <paramref name="holders"/> factions
        /// holding money; null when the strain's own thresholds are unset.</summary>
        public static double[] Enters(FactionTuning t, int holders)
        {
            double floor = t.HoardStrainShareFloor, full = t.HoardStrainShareFull, gap = Math.Max(0.0, t.NewsHysteresisGap);
            if (floor <= 0 || full <= floor) return null;
            double even = holders > 0 ? 1.0 / holders : 1.0;
            double e1 = Math.Max(floor, 2.0 * even);
            double e2 = Math.Max((floor + full) / 2.0, e1 + gap);
            double e3 = Math.Max(full, e2 + gap);
            return new[] { e1, e2, e3 };
        }

        /// <summary>The share word a stage speaks at: <c>a large share</c>, <c>a commanding share</c>,
        /// <c>the lion's share</c>.</summary>
        public static string ShareWord(int stage)
        {
            if (stage >= 3) return "the lion's share";
            if (stage == 2) return "a commanding share";
            return "a large share";
        }
    }
}
