using System;
using System.Collections.Generic;
using System.ComponentModel;
using Newtonsoft.Json;

namespace Factions.Core
{
    /// <summary>
    /// <c>news.json</c>: the desk's world-level state, in the shared data directory beside
    /// <c>central_bank_state.json</c>. Belongs to no faction, so it lives in no brain file. Empty
    /// collections and default values are omitted. A missing or older file loads as an empty desk with
    /// a full bucket.
    ///
    /// <para>Not persisted, by design: the candidate queue, dwell timers and windowed counters. All
    /// three rebuild after a restart and each errs toward silence.</para>
    /// </summary>
    public sealed class NewsDoc
    {
        /// <summary>Schema version of this file. 1 = the first layout.</summary>
        public int Version { get; set; }

        /// <summary>The last item id issued. Item ids are this desk's sequence numbers.</summary>
        public long Seq { get; set; }

        /// <summary>Published broadcasts, oldest first, at most <see cref="FactionTuning.NewsRingCap"/>.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<NewsItem> Items { get; set; }

        /// <summary>Open stories, and closed ones for <see cref="FactionTuning.NewsNoveltyHours"/>; hard cap
        /// <see cref="NewsStories.HardCap"/>. What stops a restart re-firing every open story.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<NewsStoryDoc> Stories { get; set; }

        /// <summary>What each quiet-floor ranking last published, and when.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<NewsRankingDoc> Rankings { get; set; }

        /// <summary>When the desk first sampled each trend archetype, by archetype key (<c>border</c>,
        /// <c>trade-ties</c>). Starts that archetype's baseline window; an archetype with no entry, in a
        /// new file or an older one, gets one on its first beat.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, DateTime> WatchedSince { get; set; }

        /// <summary>Trend archetypes whose baseline window has closed under one uninterrupted watch. An
        /// archetype not listed, including every one in a file written before this field, opens a new
        /// window at its first beat after load.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public List<string> BaselineSettled { get; set; }

        /// <summary>Token-bucket level. Below zero after a major borrowed ahead.</summary>
        public double BucketLevel { get; set; }

        /// <summary>When the bucket was last refilled.</summary>
        public DateTime BucketRefillUtc { get; set; }

        /// <summary>When a major last borrowed a token ahead; one borrow an hour.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime LastBorrowUtc { get; set; }

        /// <summary>The digest's window: when it opened and what it has collected. Absent in a file written
        /// before digests; the first step then opens a window.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public NewsDigestDoc Digest { get; set; }
    }

    /// <summary>
    /// One published broadcast. The headline is rendered once, at publication, and stored: every
    /// reader (client, dashboard, chat, Sim) shows identical text, and a later template edit does not
    /// rewrite history. Carries every field <c>WireNewsItem</c> sends plus operator-only ones
    /// (<see cref="StoryKey"/>, <see cref="Score"/>, <see cref="Fact"/>) the dashboard shows.
    /// </summary>
    public sealed class NewsItem
    {
        /// <summary>The desk's sequence number; unique and increasing.</summary>
        public long Id { get; set; }
        public DateTime Utc { get; set; }
        public NewsArchetype Archetype { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Stage { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public NewsCandidateKind Kind { get; set; }

        /// <summary>Wire <c>Priority</c> 1 when true, 0 otherwise.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Major { get; set; }

        /// <summary>Wire <c>Flags</c> bit 0: the text is the source's statement.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool Claim { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public NewsVoice Voice { get; set; }

        /// <summary>The speaking faction's tag; null for the wire.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string SourceTag { get; set; }

        /// <summary>The outlet's name; null for the wire, which a reader shows as <c>Wire</c>.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string SourceName { get; set; }

        public string Headline { get; set; }

        /// <summary>Subject faction tags in slot order, at most three.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string[] Subjects { get; set; }

        // ---- operator-only ----
        public string StoryKey { get; set; }
        public double Score { get; set; }

        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string Fact { get; set; }

        /// <summary>Template variant index used; the next item of the same key skips it.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Variant { get; set; }
    }

    /// <summary>
    /// What the desk remembers about one story key between publications. Every field the design's
    /// persistence table names; those a slice does not yet use stay at their defaults and are omitted
    /// from the JSON.
    /// </summary>
    public sealed class NewsStoryDoc
    {
        public string Key { get; set; }
        public NewsArchetype Archetype { get; set; }

        /// <summary>Subject tags in slot order, so a reloaded story can be voiced and rendered.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string[] Subjects { get; set; }

        /// <summary>Current stage; 0 when closed or for an event story.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public int Stage { get; set; }

        /// <summary>When the story first reached stage 1; its age is measured from here.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime OpenedUtc { get; set; }

        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime LastPublishedUtc { get; set; }

        /// <summary>When the story closed (resolved, or an event story's publication). Default while
        /// open. A closed story is forgotten <see cref="FactionTuning.NewsNoveltyHours"/> later.</summary>
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public DateTime ClosedUtc { get; set; }

        /// <summary>Template variant last used, so the next publication of the key picks another.
        /// -1 when none.</summary>
        [DefaultValue(-1)]
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.IgnoreAndPopulate)]
        public int LastVariant { get; set; } = -1;

        /// <summary>Momentum balance when the story opened.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? MomentumAtOpen { get; set; }

        /// <summary>Momentum balance at the story's last publication.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public double? MomentumAtLast { get; set; }

        /// <summary>Momentum class at the last publication (<c>A-gaining</c>, <c>stalemate</c>, ...).</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string LastMomentumClass { get; set; }

        /// <summary>For a claim story, the condition that would contradict it. Cleared once the
        /// contradiction is published, so it fires once.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string ContradictionCondition { get; set; }

        /// <summary>The speaker of the claim, for the contradiction's wording.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string ClaimSourceTag { get; set; }

        /// <summary>The faction that voiced the story's last voiced publication, so a two-sided story
        /// alternates sides.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string LastSpeakerTag { get; set; }

        [JsonIgnore]
        public bool IsOpen { get { return ClosedUtc == DateTime.MinValue && Stage > 0; } }
    }

    /// <summary>One quiet-floor ranking's last publication: its answer (a leader's tag, a pair, the
    /// bank's mode) and when it went out.</summary>
    public sealed class NewsRankingDoc
    {
        /// <summary>The ranking's name: <c>landholder</c>, <c>wealthiest</c>, <c>rivals</c>,
        /// <c>partners</c>, <c>bank</c>.</summary>
        public string Name { get; set; }

        public string Answer { get; set; }

        public DateTime LastPublishedUtc { get; set; }
    }
}
