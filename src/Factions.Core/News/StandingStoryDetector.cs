using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// <c>standing</c>: the mean of two NPC factions' standings toward each other
    /// (<see cref="FactionState.RelationTo"/>) crossing a band edge. Stage 1 <i>soured</i> below
    /// <see cref="FactionTuning.HostileRelationThreshold"/>, stage 2 <i>warmed</i> above
    /// <see cref="FactionTuning.AllyRelationThreshold"/>; each exits a
    /// <see cref="FactionTuning.NewsHysteresisGap"/> back inside the neutral band, and the resolution
    /// says which band was left (<i>thawed</i>, <i>cooled</i>).
    ///
    /// <para>Player factions are not read (their standing moves by a leader's act, not a drift), nor
    /// implacable factions (pinned hostile toward everyone, which is not news), nor resurgent ones.
    /// The pass is dictionary reads over the NPC pairs; it has no balance and does not run long.</para>
    /// </summary>
    public sealed class StandingStoryDetector : TrendStoryDetector
    {
        public override string Name { get { return "standing"; } }
        public override NewsArchetype Archetype { get { return NewsArchetype.Standing; } }
        protected override bool StagesAreDegrees { get { return false; } }

        /// <summary>Whether a faction's standings are a story: an NPC, not implacable, not resurgent.</summary>
        public static bool Reads(FactionState s, FactionTuning t)
        {
            return s != null && !s.IsPlayerFaction && !Diplomacy.IsImplacable(s) && !Resurgence.IsResurgent(s.Tag, t);
        }

        /// <summary>The pair's mean standing toward each other.</summary>
        public static double Mean(FactionState a, FactionState b)
        {
            return (a.RelationTo(b.Tag) + b.RelationTo(a.Tag)) / 2.0;
        }

        protected override void Sample(NewsContext ctx, List<NewsCandidate> found)
        {
            FactionTuning t = ctx.Tuning;
            var read = new List<FactionState>();
            foreach (FactionState s in Active(ctx)) if (Reads(s, t)) read.Add(s);
            var eligible = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < read.Count; i++) eligible.Add(read[i].Tag);
            CloseIneligible(ctx, eligible.Contains);

            double hostile = t.HostileRelationThreshold, friendly = t.AllyRelationThreshold, gap = t.NewsHysteresisGap;
            if (friendly <= hostile) return;   // band edges unset

            for (int i = 0; i < read.Count; i++)
                for (int j = i + 1; j < read.Count; j++)
                {
                    FactionState a = read[i], b = read[j];
                    string[] subjects = { a.Tag, b.Tag };
                    string key = NewsArchetypes.StoryKey(Archetype, subjects);
                    NewsStoryDoc story = ctx.Stories.Get(key);
                    int current = story != null && story.IsOpen ? story.Stage : 0;
                    double mean = Mean(a, b);
                    int target = Target(current, mean, hostile, friendly, gap);
                    if (target == 0 && current == 0 && story == null) { Tracker.Forget(key); continue; }

                    string fact = "standing " + a.Tag + "/" + b.Tag
                                  + " relation=" + a.RelationTo(b.Tag).ToString("0.000", CultureInfo.InvariantCulture)
                                  + "/" + b.RelationTo(a.Tag).ToString("0.000", CultureInfo.InvariantCulture);
                    Track(ctx, found, subjects, target, null, (kind, stage) => new NewsCandidate
                    {
                        Subjects = (string[])subjects.Clone(),
                        Magnitude = kind == NewsCandidateKind.Resolved ? 0.6
                            : stage == 1 ? Past(-mean, -hostile, 1.0) : Past(mean, friendly, 1.0),
                        Fact = fact,
                    });
                }
        }

        /// <summary>1 hostile, 2 friendly, 0 neutral, each band left only a gap back inside neutral.</summary>
        public static int Target(int current, double mean, double hostile, double friendly, double gap)
        {
            if (current == 1) return mean <= hostile + gap ? 1 : mean >= friendly ? 2 : 0;
            if (current == 2) return mean >= friendly - gap ? 2 : mean <= hostile ? 1 : 0;
            if (mean < hostile) return 1;
            if (mean > friendly) return 2;
            return 0;
        }
    }
}
