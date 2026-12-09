using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// <c>score = base(archetype, stage) x magnitude x novelty x reach</c>
    /// (docs/news-broadcasts.md, Scoring). Pure functions of the candidate, the published ring and the
    /// clock.
    /// </summary>
    public static class NewsScoring
    {
        /// <summary>Novelty weight of a recent item of the same archetype.</summary>
        public const double SameArchetypeWeight = 0.6;
        /// <summary>Novelty weight of a recent item naming any of the same factions.</summary>
        public const double SharedSubjectWeight = 0.4;
        /// <summary>Extra novelty weight of a recent item of the very same story key.</summary>
        public const double SameKeyWeight = 0.5;

        public static double Score(NewsCandidate c, IList<NewsItem> ring, DateTime now, FactionTuning t)
        {
            return NewsTemplates.BaseWeight(c.Archetype, c.Stage)
                   * MathUtil.Clamp01(c.Magnitude)
                   * Novelty(c, ring, now, t)
                   * Reach(c);
        }

        /// <summary>
        /// 1 for a story nothing recent resembles. Each item published inside
        /// <see cref="FactionTuning.NewsNoveltyHours"/> that shares the archetype, a subject or the key
        /// adds its overlap, weighted down linearly with age: <c>1 / (1 + sum)</c>. A tide or a
        /// contradiction is always fully novel.
        /// </summary>
        public static double Novelty(NewsCandidate c, IList<NewsItem> ring, DateTime now, FactionTuning t)
        {
            if (c.Kind == NewsCandidateKind.Tide || c.Kind == NewsCandidateKind.Contradiction) return 1.0;
            double hours = t.NewsNoveltyHours;
            if (ring == null || ring.Count == 0 || hours <= 0) return 1.0;

            double sum = 0.0;
            for (int i = ring.Count - 1; i >= 0; i--)
            {
                NewsItem item = ring[i];
                double age = (now - item.Utc).TotalHours;
                if (age < 0) age = 0;
                if (age >= hours) break;   // the ring is oldest first
                double w = 1.0 - age / hours;
                double overlap = 0.0;
                if (item.Archetype == c.Archetype) overlap += SameArchetypeWeight;
                if (SharesSubject(item.Subjects, c.Subjects)) overlap += SharedSubjectWeight;
                if (c.StoryKey != null && string.Equals(item.StoryKey, c.StoryKey, StringComparison.Ordinal))
                    overlap += SameKeyWeight;
                sum += w * overlap;
            }
            return 1.0 / (1.0 + sum);
        }

        /// <summary>0.8 for one faction named, 0.1 more per further faction and 0.1 more when one is a
        /// player faction, at most 1.</summary>
        public static double Reach(NewsCandidate c)
        {
            int named = c.Subjects == null ? 0 : c.Subjects.Length;
            double r = 0.8 + 0.1 * Math.Max(0, named - 1) + (c.NamesPlayerFaction ? 0.1 : 0.0);
            return Math.Min(1.0, r);
        }

        /// <summary>
        /// The magnitude of an ongoing item: <c>ageWeight x momentumWeight</c>. <c>ageWeight</c> rises
        /// linearly from 0.33 at <see cref="FactionTuning.NewsRefreshHours"/> of age to 1 at
        /// <see cref="FactionTuning.NewsLongRunningDays"/>; <c>momentumWeight</c> is 1 for a decisive
        /// class and 0.6 for the steady one.
        /// </summary>
        public static double OngoingMagnitude(TimeSpan age, bool decisive, FactionTuning t)
        {
            double full = Math.Max(1e-6, t.NewsLongRunningDays * 24.0);
            double start = Math.Min(full, Math.Max(0.0, t.NewsRefreshHours));
            double h = age.TotalHours;
            double ageWeight = full <= start ? 1.0
                : 0.33 + 0.67 * MathUtil.Clamp01((h - start) / (full - start));
            return ageWeight * (decisive ? 1.0 : 0.6);
        }

        private static bool SharesSubject(string[] a, string[] b)
        {
            if (a == null || b == null) return false;
            for (int i = 0; i < a.Length; i++)
                for (int j = 0; j < b.Length; j++)
                    if (string.Equals(a[i], b[j], StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
