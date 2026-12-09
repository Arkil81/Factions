using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Claims and their contradictions (docs/news-broadcasts.md, Spin is allowed; fabrication is not).
    /// A voiced success story whose scope can later stop being true records the condition that would
    /// contradict it; when that condition holds, <see cref="ContradictionDetector"/> makes the reversal
    /// story, and publishing it clears the condition, so it is told once.
    ///
    /// <para>A condition is <c>kind|TAG</c>. The one kind is <see cref="HoldsStation"/>: the claim
    /// "rid the system of pirate strongholds" stops being true when the routed faction holds a station
    /// again. It is read off station ownership, so a restart between the reversal and the next beat
    /// still finds it.</para>
    /// </summary>
    public static class NewsClaims
    {
        public const string HoldsStation = "holds-station";

        /// <summary>The condition that would contradict <paramref name="c"/> told as a claim; null
        /// when nothing can reverse it.</summary>
        public static string ConditionFor(NewsCandidate c)
        {
            if (c == null || c.Subjects == null) return null;
            if (c.Archetype == NewsArchetype.PiratesRouted && c.Kind == NewsCandidateKind.Event && c.Subjects.Length == 2)
                return HoldsStation + "|" + c.Subjects[1];
            return null;
        }

        /// <summary>Whether <paramref name="condition"/> holds in the world now. An unknown or
        /// malformed condition never holds.</summary>
        public static bool IsMet(string condition, NewsContext ctx)
        {
            if (string.IsNullOrEmpty(condition) || ctx == null) return false;
            int bar = condition.IndexOf('|');
            if (bar <= 0 || bar == condition.Length - 1) return false;
            string kind = condition.Substring(0, bar);
            string tag = condition.Substring(bar + 1);
            if (string.Equals(kind, HoldsStation, StringComparison.Ordinal)) return ctx.NodeCount(tag) > 0;
            return false;
        }
    }

    /// <summary>
    /// On each beat, turns every remembered claim whose contradiction condition now holds into a
    /// <see cref="NewsCandidateKind.Contradiction"/> candidate for the claim's story key, with the
    /// claim's subjects and <c>{since}</c> naming how long ago it was made. The candidate keeps coming
    /// until one is published; publication clears the condition.
    /// </summary>
    public sealed class ContradictionDetector : INewsDetector
    {
        public string Name { get { return "claims"; } }

        public void Detect(NewsContext ctx, List<NewsCandidate> found)
        {
            if (!ctx.IsBeat || ctx.Stories == null) return;
            foreach (NewsStoryDoc s in ctx.Stories.Snapshot())
            {
                if (string.IsNullOrEmpty(s.ContradictionCondition)) continue;
                if (!NewsClaims.IsMet(s.ContradictionCondition, ctx)) continue;
                if (s.Subjects == null || s.Subjects.Length == 0 || !AllNameable(ctx, s.Subjects)) continue;

                bool player = false;
                for (int i = 0; i < s.Subjects.Length; i++) player |= ctx.IsPlayerFaction(s.Subjects[i]);
                found.Add(new NewsCandidate
                {
                    Archetype = s.Archetype,
                    Kind = NewsCandidateKind.Contradiction,
                    Stage = s.Stage,
                    Subjects = (string[])s.Subjects.Clone(),
                    Magnitude = 1.0,
                    Major = true,
                    NamesPlayerFaction = player,
                    Fact = "claim by " + (s.ClaimSourceTag ?? "?") + " on " + s.Key + " contradicted: " + s.ContradictionCondition,
                    Origin = Name,
                }.WithSlot(NewsVoices.SinceSlot, NewsVoices.SinceWords(ctx.Now - s.LastPublishedUtc)));
            }
        }

        private static bool AllNameable(NewsContext ctx, string[] tags)
        {
            for (int i = 0; i < tags.Length; i++)
                if (!ctx.IsNameable(tags[i])) return false;
            return true;
        }
    }
}
