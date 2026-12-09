using System;

namespace Factions.Core
{
    /// <summary>Who a broadcast reads as. Byte values are persisted on published items; append only.</summary>
    public enum NewsVoice : byte
    {
        /// <summary>No faction: flat and factual. The default, and the fallback when a template cell has
        /// no row for the chosen voice.</summary>
        Wire = 0,
        /// <summary>A subject of the story speaking about itself; self-flattering.</summary>
        Official = 1,
        /// <summary>Markets, reserves, trade lanes.</summary>
        Business = 2,
        /// <summary>Blame, grievance, "influencers".</summary>
        Populist = 3,
        /// <summary>Threats and boasts.</summary>
        Bellicose = 4,
    }

    /// <summary>The source a broadcast is attributed to.</summary>
    public struct NewsSource
    {
        public NewsVoice Voice;
        /// <summary>The speaking faction's tag; null for the wire.</summary>
        public string Tag;
        /// <summary>The outlet's name; null for the wire.</summary>
        public string Name;

        public static readonly NewsSource WireSource = new NewsSource { Voice = NewsVoice.Wire };

        public bool IsWire { get { return Voice == NewsVoice.Wire; } }
    }

    /// <summary>Who may speak for a story, by archetype, kind and arity.</summary>
    public enum NewsSpeakerRole : byte
    {
        /// <summary>Always the wire.</summary>
        None = 0,
        /// <summary>A success: its winner speaks, half the time.</summary>
        Winner = 1,
        /// <summary>A single grievance: the wronged subject speaks, half the time.</summary>
        Aggrieved = 2,
        /// <summary>A grievance about one subject told by a third party: the faction whose standing
        /// toward the subject is lowest, every time. Named in the headline only as a word phrase.</summary>
        Bystander = 3,
        /// <summary>A two-sided grievance: the subjects take turns, every time.</summary>
        Rivals = 4,
        /// <summary>A two-sided success (trade ties): the subjects take turns, every time.</summary>
        Partners = 5,
    }

    /// <summary>
    /// Picks the speaker for a candidate about to be published (docs/news-broadcasts.md, Voice) and
    /// fills the voice slots on it.
    ///
    /// <list type="bullet">
    /// <item>A success (<c>station-taken</c>, <c>faction-fallen</c> and <c>pirates-routed</c> when
    /// credited, <c>raid-destroyed</c>) is told by its winner half the time and by the wire otherwise;
    /// a single grievance (<c>truce-broken</c>, <c>convoy-plundered</c>) the same way by the wronged
    /// side. The coin is a stable hash of the story key and the item's sequence number.</item>
    /// <item><c>hoard</c> (a stage or an ongoing item) is told by the faction whose standing toward
    /// the hoarder is lowest among those with a voiced row, ties to the lower tag.</item>
    /// <item><c>border</c> from stage 2 alternates between its two sides: the side that did not speak
    /// last (<see cref="NewsStoryDoc.LastSpeakerTag"/>), the first time a stable hash of the key.
    /// <c>trade-ties</c> at stage 1 alternates the same way.</item>
    /// <item>A world shock's onset naming one faction is told, half the time, by that faction: the
    /// recipient of a windfall, the faction a harm hits (<see cref="ShockStories.SideOf(int)"/>).</item>
    /// <item><c>fortunes</c> expanding is told by the expanding faction, and the resolution of
    /// <c>piracy</c> (when it credits a defender) and of <c>insolvent</c> by its subject, each half the
    /// time; <c>insolvent</c> (a stage or an ongoing item) by a bystander, as <c>hoard</c>.</item>
    /// </list>
    ///
    /// <para>A speaker uses its leaning when the table has a row for it, else <c>official</c>, else
    /// the story stays on the wire. A silent faction (<see cref="NewsVoices"/>) is never chosen. A
    /// voiced item is a claim; a success whose scope can be reversed records its contradiction
    /// condition (<see cref="NewsClaims"/>), and is told by the wire instead when that condition
    /// already holds, so no claim is false when it is made.</para>
    /// </summary>
    public static class NewsVoiceSelector
    {
        /// <param name="candidate">The story being published; its voice slots, <c>Claim</c> and
        /// <c>ContradictionCondition</c> are set here.</param>
        /// <param name="ctx">The step's read-only view of the world.</param>
        /// <param name="story">The story's memory before this publication; null for a first one.</param>
        /// <param name="sequence">The id the item is about to take.</param>
        /// <param name="overrides">Operator voice overrides; null for none.</param>
        public static NewsSource Select(NewsCandidate candidate, NewsContext ctx, NewsStoryDoc story,
                                        long sequence, NewsVoiceOverrides overrides)
        {
            if (candidate == null || ctx == null) return NewsSource.WireSource;
            candidate.Claim = false;
            candidate.ContradictionCondition = null;
            int arity = candidate.Subjects == null ? 0 : candidate.Subjects.Length;
            int index;
            switch (RoleOf(candidate.Archetype, candidate.Kind, candidate.Stage, arity, out index))
            {
                case NewsSpeakerRole.Winner:
                case NewsSpeakerRole.Aggrieved:
                    if (!Speaks(candidate.StoryKey, sequence)) return NewsSource.WireSource;
                    return AsSubject(candidate, ctx, index, overrides);
                case NewsSpeakerRole.Rivals:
                case NewsSpeakerRole.Partners:
                    return AsSubject(candidate, ctx, NextRival(candidate, ctx, story, overrides), overrides);
                case NewsSpeakerRole.Bystander:
                    return AsBystander(candidate, ctx, index, overrides);
                default:
                    return NewsSource.WireSource;
            }
        }

        /// <summary>The speaker role of a template cell; <paramref name="subjectIndex"/> is the
        /// speaking subject for a winner or a wronged side, the subject spoken about for a bystander,
        /// -1 otherwise.</summary>
        public static NewsSpeakerRole RoleOf(NewsArchetype a, NewsCandidateKind kind, int stage, int arity, out int subjectIndex)
        {
            subjectIndex = -1;
            if (kind == NewsCandidateKind.Event && arity == 2)
            {
                switch (a)
                {
                    case NewsArchetype.StationTaken:
                    case NewsArchetype.PiratesRouted:
                    case NewsArchetype.RaidDestroyed:
                        subjectIndex = 0;
                        return NewsSpeakerRole.Winner;
                    case NewsArchetype.FactionFallen:
                        subjectIndex = 1;
                        return NewsSpeakerRole.Winner;
                    case NewsArchetype.TruceBroken:
                    case NewsArchetype.ConvoyPlundered:
                        subjectIndex = 1;
                        return NewsSpeakerRole.Aggrieved;
                }
            }
            if ((a == NewsArchetype.Hoard || a == NewsArchetype.Insolvent) && arity == 1 && stage >= 1
                && (kind == NewsCandidateKind.Stage || kind == NewsCandidateKind.Ongoing))
            {
                subjectIndex = 0;
                return NewsSpeakerRole.Bystander;
            }
            if (arity == 1 && kind == NewsCandidateKind.Resolved && (a == NewsArchetype.Piracy || a == NewsArchetype.Insolvent))
            {
                subjectIndex = 0;
                return NewsSpeakerRole.Winner;
            }
            if (a == NewsArchetype.Fortunes && arity == 1 && kind == NewsCandidateKind.Stage && stage == FortunesStoryDetector.Expanding)
            {
                subjectIndex = 0;
                return NewsSpeakerRole.Winner;
            }
            if (a == NewsArchetype.ShockBegins && kind == NewsCandidateKind.Event && arity == 1)
            {
                switch (ShockStories.SideOf(stage))
                {
                    case ShockStorySide.Windfall:
                        subjectIndex = 0;
                        return NewsSpeakerRole.Winner;
                    case ShockStorySide.Harm:
                        subjectIndex = 0;
                        return NewsSpeakerRole.Aggrieved;
                }
            }
            if (a == NewsArchetype.Border && arity == 2 && stage >= 2 && kind == NewsCandidateKind.Stage)
                return NewsSpeakerRole.Rivals;
            if (a == NewsArchetype.TradeTies && arity == 2 && stage >= 1 && kind == NewsCandidateKind.Stage)
                return NewsSpeakerRole.Partners;
            return NewsSpeakerRole.None;
        }

        /// <summary>The half-the-time coin for a single occurrence.</summary>
        public static bool Speaks(string storyKey, long sequence)
        {
            return NewsVoices.Pick(storyKey + "|" + sequence + "|voice", 2) == 0;
        }

        private static NewsSource AsSubject(NewsCandidate c, NewsContext ctx, int index, NewsVoiceOverrides overrides)
        {
            if (index < 0 || c.Subjects == null || index >= c.Subjects.Length) return NewsSource.WireSource;
            FactionState speaker = ctx.State(c.Subjects[index]);
            NewsVoiceProfile profile = NewsVoices.ProfileFor(speaker, overrides);
            if (profile.Silent) return NewsSource.WireSource;

            string condition = NewsClaims.ConditionFor(c);
            if (condition != null && NewsClaims.IsMet(condition, ctx)) return NewsSource.WireSource;

            NewsVoice voice = VoiceWithRow(c, profile.Leaning);
            if (voice == NewsVoice.Wire) return NewsSource.WireSource;

            c.WithSlot(NewsVoices.SpeakerSlot, c.Subjects[index]);
            if (c.Subjects.Length == 2) c.WithSlot(NewsVoices.RivalSlot, c.Subjects[1 - index]);
            c.Claim = true;
            c.ContradictionCondition = condition;
            return new NewsSource { Voice = voice, Tag = c.Subjects[index], Name = profile.Outlet };
        }

        private static NewsSource AsBystander(NewsCandidate c, NewsContext ctx, int index, NewsVoiceOverrides overrides)
        {
            if (index < 0 || c.Subjects == null || index >= c.Subjects.Length || ctx.States == null) return NewsSource.WireSource;
            string about = c.Subjects[index];
            FactionState best = null;
            NewsVoiceProfile bestProfile = default(NewsVoiceProfile);
            NewsVoice bestVoice = NewsVoice.Wire;
            double bestRelation = double.MaxValue;
            for (int i = 0; i < ctx.States.Count; i++)
            {
                FactionState s = ctx.States[i];
                if (s == null || IsSubject(c, s.Tag)) continue;
                NewsVoiceProfile p = NewsVoices.ProfileFor(s, overrides);
                if (p.Silent) continue;
                NewsVoice v = VoiceWithRow(c, p.Leaning);
                if (v == NewsVoice.Wire) continue;
                double rel = s.RelationTo(about);
                if (best != null && (rel > bestRelation || (rel == bestRelation && string.CompareOrdinal(s.Tag, best.Tag) > 0)))
                    continue;
                best = s;
                bestProfile = p;
                bestVoice = v;
                bestRelation = rel;
            }
            if (best == null) return NewsSource.WireSource;

            c.WithSlot(NewsVoices.SpeakersSlot, NewsVoices.SpeakersPhrase(best.Tag, bestVoice));
            c.Claim = true;
            return new NewsSource { Voice = bestVoice, Tag = best.Tag, Name = bestProfile.Outlet };
        }

        /// <summary>The subject index to speak next on a two-sided story, or -1 when neither side
        /// may speak.</summary>
        private static int NextRival(NewsCandidate c, NewsContext ctx, NewsStoryDoc story, NewsVoiceOverrides overrides)
        {
            if (c.Subjects == null || c.Subjects.Length != 2) return -1;
            bool can0 = !NewsVoices.ProfileFor(ctx.State(c.Subjects[0]), overrides).Silent;
            bool can1 = !NewsVoices.ProfileFor(ctx.State(c.Subjects[1]), overrides).Silent;
            if (!can0 && !can1) return -1;
            if (!can0) return 1;
            if (!can1) return 0;

            string last = story != null ? story.LastSpeakerTag : null;
            if (string.Equals(last, c.Subjects[0], StringComparison.OrdinalIgnoreCase)) return 1;
            if (string.Equals(last, c.Subjects[1], StringComparison.OrdinalIgnoreCase)) return 0;

            // First time: a stable pick over the sorted pair, so the subjects' order does not matter.
            bool firstIsLower = NewsVoices.Pick(c.StoryKey + "|first", 2) == 0;
            bool zeroIsLower = string.CompareOrdinal(c.Subjects[0], c.Subjects[1]) <= 0;
            return firstIsLower == zeroIsLower ? 0 : 1;
        }

        /// <summary>The speaker's leaning when the table has a row for it, else <c>official</c> when it
        /// has one of those, else <see cref="NewsVoice.Wire"/> (nothing to say in a voice).</summary>
        private static NewsVoice VoiceWithRow(NewsCandidate c, NewsVoice leaning)
        {
            if (leaning != NewsVoice.Official && leaning != NewsVoice.Wire && NewsTemplates.Find(c, leaning) != null)
                return leaning;
            if (NewsTemplates.Find(c, NewsVoice.Official) != null) return NewsVoice.Official;
            return NewsVoice.Wire;
        }

        private static bool IsSubject(NewsCandidate c, string tag)
        {
            if (c.Subjects == null) return false;
            for (int i = 0; i < c.Subjects.Length; i++)
                if (string.Equals(c.Subjects[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }
    }
}
