using System;

namespace Factions.Core
{
    /// <summary>
    /// What a broadcast is about. Byte values are persisted in <c>news.json</c> and go on the wire as
    /// <c>WireNewsItem.Archetype</c>: append only, never renumber. A reader that does not know a value
    /// shows the stored headline unchanged, since the text is rendered on the server.
    /// </summary>
    public enum NewsArchetype : byte
    {
        Unknown = 0,

        // ---- event stories: one occurrence, one candidate ----
        /// <summary>A station changed hands by force (<see cref="FactionEventKind.NodeConquered"/>).</summary>
        StationTaken = 1,
        /// <summary>A faction was conquered and put to sleep (<see cref="FactionLifecycle"/>).</summary>
        FactionFallen = 2,
        /// <summary>A resurgent faction lost its last station (<see cref="ResurgenceEventKind.Routed"/>).</summary>
        PiratesRouted = 3,
        /// <summary>A landless resurgent faction took a station again (<see cref="ResurgenceEventKind.Resurged"/>).</summary>
        PiratesReturn = 4,
        /// <summary>A station went over to a resurgent faction: stage 1 abandoned ground
        /// (<see cref="ResurgenceEventKind.TurnedPirate"/>), stage 2 a mutiny
        /// (<see cref="ResurgenceEventKind.Mutinied"/>).</summary>
        StationTurned = 5,
        /// <summary>An attack under an active truce (<see cref="FactionEventKind.TruceBreach"/>).</summary>
        TruceBroken = 6,
        /// <summary>A raid stopped with every hull lost (<see cref="FactionEventKind.RaidRepelled"/> at ratio 1).</summary>
        RaidDestroyed = 7,
        /// <summary>A convoy's cargo taken (<see cref="FactionEventKind.ConvoyLooted"/>) above
        /// <see cref="FactionTuning.NewsLootFloor"/>.</summary>
        ConvoyPlundered = 8,
        /// <summary>The central bank's policy mode changed.</summary>
        BankPolicy = 9,

        // ---- trend stories: a level held past a threshold ----
        Hoard = 10,
        Border = 11,
        WarWeary = 12,
        Standing = 13,
        Piracy = 14,
        Fortunes = 15,
        TradeTies = 16,
        Insolvent = 17,

        // ---- standing stories for the quiet floor ----
        /// <summary>A ranking read off current state, generated only when the feed has been quiet for
        /// <see cref="FactionTuning.NewsQuietHours"/>.</summary>
        Ranking = 18,

        // ---- world shocks (docs/world-shocks.md, Reporting through the news desk) ----
        // Submitted by the caller of the shock engine, never by a detector. The stage is the
        // ShockKind's byte value, so one archetype covers every kind and the key names the kind.
        /// <summary>A shock is brewing: the lead broadcast, published once when it is chosen
        /// (<see cref="NewsCandidateKind.Event"/>), or the warning called off when it ends without
        /// beginning (<see cref="NewsCandidateKind.Contradiction"/>).</summary>
        ShockWarning = 19,
        /// <summary>A shock's onset (<see cref="NewsCandidateKind.Event"/>, major).</summary>
        ShockBegins = 20,
        /// <summary>A shock that began has ended, whatever ended it (<see cref="NewsCandidateKind.Resolved"/>).</summary>
        ShockEnds = 21,
    }

    /// <summary>The text form of each archetype, used in story keys, log lines and the Sim.</summary>
    public static class NewsArchetypes
    {
        /// <summary>The archetype's key segment: <c>station-taken</c>, <c>hoard</c>, ...</summary>
        public static string Key(NewsArchetype a)
        {
            switch (a)
            {
                case NewsArchetype.StationTaken: return "station-taken";
                case NewsArchetype.FactionFallen: return "faction-fallen";
                case NewsArchetype.PiratesRouted: return "pirates-routed";
                case NewsArchetype.PiratesReturn: return "pirates-return";
                case NewsArchetype.StationTurned: return "station-turned";
                case NewsArchetype.TruceBroken: return "truce-broken";
                case NewsArchetype.RaidDestroyed: return "raid-destroyed";
                case NewsArchetype.ConvoyPlundered: return "convoy-plundered";
                case NewsArchetype.BankPolicy: return "bank-policy";
                case NewsArchetype.Hoard: return "hoard";
                case NewsArchetype.Border: return "border";
                case NewsArchetype.WarWeary: return "war-weary";
                case NewsArchetype.Standing: return "standing";
                case NewsArchetype.Piracy: return "piracy";
                case NewsArchetype.Fortunes: return "fortunes";
                case NewsArchetype.TradeTies: return "trade-ties";
                case NewsArchetype.Insolvent: return "insolvent";
                case NewsArchetype.Ranking: return "ranking";
                case NewsArchetype.ShockWarning: return "shock-warning";
                case NewsArchetype.ShockBegins: return "shock-begins";
                case NewsArchetype.ShockEnds: return "shock-ends";
                default: return "unknown";
            }
        }

        /// <summary>Whether the story is the same whichever way round its subjects are named, so the
        /// key sorts them: <c>border|IMPR|UVCO</c> is one story from either side.</summary>
        public static bool IsSymmetric(NewsArchetype a)
        {
            return a == NewsArchetype.Border || a == NewsArchetype.WarWeary
                || a == NewsArchetype.Standing || a == NewsArchetype.TradeTies;
        }

        /// <summary>Whether the story is about the whole system, so its key carries no tags: a piracy
        /// story's resolution may credit a defender as <c>{A}</c> and is still the <c>piracy</c> story.</summary>
        public static bool IsWorldLevel(NewsArchetype a)
        {
            return a == NewsArchetype.Piracy || a == NewsArchetype.BankPolicy;
        }

        /// <summary>Whether a candidate of this archetype is a single occurrence (queue life 30
        /// minutes) rather than a sampled level (queue life four dwells).</summary>
        public static bool IsEvent(NewsArchetype a)
        {
            return (a >= NewsArchetype.StationTaken && a <= NewsArchetype.BankPolicy) || IsShock(a);
        }

        /// <summary>Whether the archetype reports a world shock: its stage is the shock kind.</summary>
        public static bool IsShock(NewsArchetype a)
        {
            return a == NewsArchetype.ShockWarning || a == NewsArchetype.ShockBegins || a == NewsArchetype.ShockEnds;
        }

        /// <summary>
        /// The story key: archetype plus subject tags, the tags sorted when the archetype is symmetric.
        /// Two candidates with one key are the same story; cooldowns, stages and novelty attach to it.
        /// </summary>
        public static string StoryKey(NewsArchetype a, string[] subjects)
        {
            string key = Key(a);
            if (subjects == null || subjects.Length == 0 || IsWorldLevel(a)) return key;
            string[] tags = (string[])subjects.Clone();
            if (IsSymmetric(a)) Array.Sort(tags, StringComparer.Ordinal);
            for (int i = 0; i < tags.Length; i++) key += "|" + tags[i];
            return key;
        }

        /// <summary>
        /// The key of a candidate: <see cref="StoryKey(NewsArchetype, string[])"/>, except that a
        /// <see cref="NewsArchetype.Ranking"/> names its ranking (<c>ranking-landholder|IMPR</c>), so two
        /// rankings about one faction are two stories, and a shock archetype names its kind
        /// (<c>shock-begins-ore-strike|IGSL</c>), so two shocks of different kinds on one faction are two
        /// stories.
        /// </summary>
        public static string StoryKey(NewsArchetype a, int stage, string[] subjects)
        {
            string key;
            if (IsShock(a)) key = Key(a) + "-" + ShockStories.KindKey(stage);
            else if (a == NewsArchetype.Ranking) key = Key(a) + "-" + RankingStoryDetector.KindName(stage);
            else return StoryKey(a, subjects);
            if (subjects != null)
                for (int i = 0; i < subjects.Length; i++) key += "|" + subjects[i];
            return key;
        }
    }
}
