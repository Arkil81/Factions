using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Why a story is publishable now. Byte values are persisted on published items; append
    /// only.</summary>
    public enum NewsCandidateKind : byte
    {
        /// <summary>A single occurrence: a station taken, a faction fallen.</summary>
        Event = 0,
        /// <summary>A trend story reached a new stage (opening included).</summary>
        Stage = 1,
        /// <summary>A trend story fell below its exit threshold and closed.</summary>
        Resolved = 2,
        /// <summary>An open story that has not changed stage for <see cref="FactionTuning.NewsRefreshHours"/>.</summary>
        Ongoing = 3,
        /// <summary>An open story's momentum flipped sign and held.</summary>
        Tide = 4,
        /// <summary>A claim story's fact was reversed.</summary>
        Contradiction = 5,
        /// <summary>A ranking read off current state, for the quiet floor only.</summary>
        Standing = 6,
    }

    /// <summary>
    /// One story a detector found, or a host submitted through <see cref="NewsDesk.Submit"/>. Carries
    /// only what the headline may disclose (tags and word slots) plus operator-only fields
    /// (<see cref="Fact"/>) that never reach a template.
    /// </summary>
    public sealed class NewsCandidate
    {
        public NewsArchetype Archetype;
        public NewsCandidateKind Kind;

        /// <summary>Ordinal on the archetype's ladder. 0 for an event archetype with one wording; an
        /// event archetype with several sub-kinds numbers them from 1.</summary>
        public int Stage;

        /// <summary>Faction tags in slot order: <c>{A}</c>, <c>{B}</c>, <c>{C}</c>. At most three. The
        /// template chosen must name exactly this many.</summary>
        public string[] Subjects = new string[0];

        /// <summary>0..1: how far past the threshold, or how large the event was for its subject.</summary>
        public double Magnitude = 0.5;

        /// <summary>Major by rule (the Event stories table), whatever the score.</summary>
        public bool Major;

        /// <summary>True when any subject is a player faction; raises reach.</summary>
        public bool NamesPlayerFaction;

        /// <summary>Word slots beyond the subject tags, e.g. <c>holding</c>, <c>AgeBand</c>,
        /// <c>adverb</c>. Values are words, never figures: <see cref="NewsTemplates.Render"/> is
        /// pinned by the disclosure test.</summary>
        public Dictionary<string, string> Slots;

        /// <summary>Momentum class for an ongoing or tide item; adds to the template key. Null
        /// otherwise.</summary>
        public string MomentumClass;

        /// <summary>The story's momentum balance when this candidate was made, stored on the story at
        /// publication. Null for archetypes without one.</summary>
        public double? Momentum;

        /// <summary>True when the voice presents the text as the speaker's statement. Set by the voice
        /// step, not by detectors.</summary>
        public bool Claim;

        /// <summary>For a claim, the condition that would contradict it; stored on the story.</summary>
        public string ContradictionCondition;

        /// <summary>The fact the headline was built from, for the operator (dashboard, trace, Sim).
        /// May carry figures and node ids; never rendered into a headline.</summary>
        public string Fact;

        /// <summary>Which detector produced it, or <c>submit</c>.</summary>
        public string Origin;

        /// <summary>Made only because the feed has been quiet for <see cref="FactionTuning.NewsQuietHours"/>.
        /// The desk publishes at most one such candidate per beat and drops the rest at the end of the
        /// beat they were made on.</summary>
        public bool QuietFloor;

        /// <summary>For a quiet-floor ranking, what it says (the leader, the pair, the bank's mode); the
        /// desk remembers it on publication, and the ranking is not republished until it changes.
        /// Operator-only; never rendered.</summary>
        public string Answer;

        /// <summary>A trend story opened inside its archetype's baseline window: a level that already held
        /// when the desk began watching it. Its stage is already recorded; the desk counts it
        /// (<see cref="NewsDeskStats.Baselined"/>) and does not queue it.</summary>
        public bool Baseline;

        // ---- set by the desk ----
        public string StoryKey;
        public DateTime CreatedUtc;
        public DateTime ExpiresUtc;
        /// <summary>How many same-key occurrences were merged into this one while it queued.</summary>
        public int Merged;
        /// <summary>The named stations of the occurrences merged into this one, itself included; null
        /// until a merge.</summary>
        public List<string> Stations;
        /// <summary>Score as last computed, for queue order and the trace.</summary>
        public double Score;

        public string Slot(string name)
        {
            string v;
            return Slots != null && Slots.TryGetValue(name, out v) ? v : null;
        }

        public NewsCandidate WithSlot(string name, string value)
        {
            if (Slots == null) Slots = new Dictionary<string, string>(StringComparer.Ordinal);
            Slots[name] = value;
            return this;
        }
    }
}
