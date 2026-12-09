using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>How one faction speaks on the news: whether at all, its leaning, and its outlet.</summary>
    public struct NewsVoiceProfile
    {
        /// <summary>True when the faction never broadcasts. Others still report on it.</summary>
        public bool Silent;

        /// <summary>The faction's leaning: <see cref="NewsVoice.Business"/>,
        /// <see cref="NewsVoice.Populist"/>, <see cref="NewsVoice.Bellicose"/>, or
        /// <see cref="NewsVoice.Official"/> for a faction with no leaning, which still speaks as an
        /// official about itself.</summary>
        public NewsVoice Leaning;

        /// <summary>The outlet a broadcast in this faction's voice is attributed to.</summary>
        public string Outlet;
    }

    /// <summary>
    /// Voices (docs/news-broadcasts.md, Voice): a faction's leaning derived from its personality
    /// traits, its outlet name, and the word phrases voiced templates use in place of a speaker's tag.
    ///
    /// <para>Derivation, first match wins: <see cref="Traits.Implacable"/> is silent;
    /// <see cref="Traits.Mercantilism"/> at or above <see cref="BusinessMercantilism"/> is business;
    /// <see cref="Traits.Expansionism"/> at or above <see cref="PopulistExpansionism"/> with
    /// <see cref="Traits.Aggression"/> below <see cref="PopulistAggressionBelow"/> is populist;
    /// aggression at or above <see cref="BellicoseAggression"/> is bellicose; anything else has no
    /// leaning and speaks only as an official. A player faction never speaks. An entry in
    /// <c>news_voices.json</c> (<see cref="NewsVoiceOverrides"/>) replaces the derived voice, silence
    /// included, and the derived outlet name.</para>
    /// </summary>
    public static class NewsVoices
    {
        public const double BusinessMercantilism = 0.5;
        public const double PopulistExpansionism = 0.9;
        public const double PopulistAggressionBelow = 0.5;
        public const double BellicoseAggression = 0.7;

        /// <summary>Slot: the speaking faction's tag, set only when the speaker is a subject of the
        /// story.</summary>
        public const string SpeakerSlot = "speaker";
        /// <summary>Slot: the other subject of a two-sided story whose speaker is a subject.</summary>
        public const string RivalSlot = "rival";
        /// <summary>Slot: a word phrase for a speaker that is not a subject ("socialist influencers").
        /// Never a tag, so a bystander's identity stays in the source attribution only.</summary>
        public const string SpeakersSlot = "speakers";
        /// <summary>Slot: how long ago a claim was made ("only hours", "weeks").</summary>
        public const string SinceSlot = "since";

        /// <summary>Every slot the voice step and the contradiction detector fill.</summary>
        public static readonly string[] SlotNames = { SpeakerSlot, RivalSlot, SpeakersSlot, SinceSlot };

        private static readonly Dictionary<string, NewsVoiceProfile> ByPersonality = BuildByPersonality();

        /// <summary>The voice a personality's traits give, before any override.</summary>
        public static NewsVoiceProfile Derive(Traits traits)
        {
            var p = new NewsVoiceProfile { Leaning = NewsVoice.Official };
            if (traits == null) return p;
            if (traits.Implacable) { p.Silent = true; return p; }
            if (traits.Mercantilism >= BusinessMercantilism) p.Leaning = NewsVoice.Business;
            else if (traits.Expansionism >= PopulistExpansionism && traits.Aggression < PopulistAggressionBelow) p.Leaning = NewsVoice.Populist;
            else if (traits.Aggression >= BellicoseAggression) p.Leaning = NewsVoice.Bellicose;
            return p;
        }

        /// <summary>
        /// How <paramref name="state"/> speaks, with <paramref name="overrides"/> applied. Null state,
        /// a player faction or the neutral graveyard is silent.
        /// </summary>
        public static NewsVoiceProfile ProfileFor(FactionState state, NewsVoiceOverrides overrides)
        {
            if (state == null || state.IsPlayerFaction || string.IsNullOrEmpty(state.Tag) || state.Tag == NeutralFaction.Tag)
                return new NewsVoiceProfile { Silent = true, Leaning = NewsVoice.Official };

            NewsVoiceProfile p = ForPersonality(state.PersonalityId);
            NewsVoiceOverride o = overrides != null ? overrides.Get(state.Tag) : null;
            if (o != null && o.HasVoice)
            {
                p.Silent = o.Silent;
                p.Leaning = o.Silent ? NewsVoice.Official : o.Voice;
            }
            p.Outlet = o != null && !string.IsNullOrEmpty(o.Outlet) ? o.Outlet : OutletName(state.Tag, p.Leaning);
            return p;
        }

        private static NewsVoiceProfile ForPersonality(string personalityId)
        {
            NewsVoiceProfile p;
            if (personalityId != null && ByPersonality.TryGetValue(personalityId, out p)) return p;
            return ByPersonality["default"];
        }

        private static Dictionary<string, NewsVoiceProfile> BuildByPersonality()
        {
            var d = new Dictionary<string, NewsVoiceProfile>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, Personality> kv in Personalities.All()) d[kv.Key] = Derive(kv.Value.Traits);
            return d;
        }

        // ---- outlets ----

        /// <summary>A plausible outlet name for a faction, chosen from its leaning's list by a stable
        /// hash of the tag: the same faction keeps the same outlet in every process.</summary>
        public static string OutletName(string tag, NewsVoice leaning)
        {
            string[] names;
            switch (leaning)
            {
                case NewsVoice.Business:
                    names = new[] { "{T} Market Wire", "{T} Exchange Bulletin", "The {T} Ledger", "{T} Trade Courier" };
                    break;
                case NewsVoice.Populist:
                    names = new[] { "{T} People's Voice", "Free {T} Radio", "{T} Commons Broadcast", "The {T} Settler" };
                    break;
                case NewsVoice.Bellicose:
                    names = new[] { "{T} War Herald", "{T} Frontline", "The {T} Banner", "{T} Command Dispatch" };
                    break;
                default:
                    names = new[] { "{T} Command", "{T} Information Office", "{T} Public Affairs", "The {T} Gazette" };
                    break;
            }
            return names[Pick(tag + "|outlet|" + (int)leaning, names.Length)].Replace("{T}", tag ?? "");
        }

        /// <summary>The word phrase for a speaker that is not a subject of the story, by its voice.
        /// Stable per speaker.</summary>
        public static string SpeakersPhrase(string speakerTag, NewsVoice voice)
        {
            string[] phrases;
            switch (voice)
            {
                case NewsVoice.Populist:
                    phrases = new[] { "socialist influencers", "settler collectives", "populist agitators" };
                    break;
                case NewsVoice.Business:
                    phrases = new[] { "rival trade houses", "market analysts", "independent traders" };
                    break;
                case NewsVoice.Bellicose:
                    phrases = new[] { "hardline commentators", "war hawks" };
                    break;
                default:
                    phrases = new[] { "rival officials" };
                    break;
            }
            return phrases[Pick(speakerTag + "|speakers", phrases.Length)];
        }

        /// <summary>How long ago a claim was made, as words: <c>only hours</c>, <c>days</c>,
        /// <c>over a week</c>, <c>weeks</c>, <c>months</c>.</summary>
        public static string SinceWords(TimeSpan age)
        {
            if (age.TotalDays < 1.0) return "only hours";
            return NewsWords.AgeBand(age);
        }

        /// <summary>A stable index in <c>[0, count)</c>, mixed so every bit of the hash counts:
        /// <see cref="WorldRecipe.StableHash"/>'s low bits follow the parity of the input's
        /// characters.</summary>
        public static int Pick(string s, int count)
        {
            if (count <= 1) return 0;
            unchecked
            {
                uint h = (uint)WorldRecipe.StableHash(s);
                h ^= h >> 16;
                h *= 0x85EBCA6B;
                h ^= h >> 13;
                h *= 0xC2B2AE35;
                h ^= h >> 16;
                return (int)(h % (uint)count);
            }
        }
    }
}
