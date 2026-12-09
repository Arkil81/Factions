using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// <c>faction-fallen</c>: a faction <see cref="FactionLifecycle"/> marked conquered. Credited, when
    /// someone took ground from it inside <see cref="FactionTuning.NewsTrendWindowHours"/>, to the last
    /// to do so.
    /// </summary>
    public sealed class LifecycleStoryDetector : INewsDetector
    {
        public string Name { get { return "lifecycle"; } }

        public void Detect(NewsContext ctx, List<NewsCandidate> found)
        {
            List<string> fallen = ctx.Inputs.Conquered;
            for (int i = 0; i < fallen.Count; i++)
            {
                string tag = fallen[i];
                if (!ctx.IsNameable(tag)) continue;
                string by = ctx.Tallies.LastAttackerOf(tag, ctx.Now, ctx.Tuning.NewsTrendWindowHours);
                bool credited = ctx.IsNameable(by) && by != tag;
                found.Add(new NewsCandidate
                {
                    Archetype = NewsArchetype.FactionFallen,
                    Kind = NewsCandidateKind.Event,
                    // {A} the fallen faction, {B} the last to take ground from it when known.
                    Subjects = credited ? new[] { tag, by } : new[] { tag },
                    Magnitude = 1.0,
                    Major = true,
                    NamesPlayerFaction = ctx.IsPlayerFaction(tag) || (credited && ctx.IsPlayerFaction(by)),
                    Fact = "CONQUERED " + tag + " -> dormant" + (credited ? " last_blow=" + by : ""),
                    Origin = Name,
                });
            }
        }
    }
}
