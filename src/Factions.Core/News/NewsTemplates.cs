using System;
using System.Collections.Generic;
using System.Text;

namespace Factions.Core
{
    /// <summary>One template cell: every variant for one key.</summary>
    public sealed class NewsTemplateRow
    {
        public NewsArchetype Archetype;
        public int Stage;
        public NewsCandidateKind Kind;
        public NewsVoice Voice;
        /// <summary>Null for every kind but an ongoing or tide item.</summary>
        public string MomentumClass;
        /// <summary>How many subject tags the variants name (<c>{A}</c>..<c>{C}</c>); a candidate with
        /// a different count uses a different row.</summary>
        public int Arity;
        /// <summary>For a candidate that stands for several merged occurrences
        /// (<see cref="NewsCandidate.Merged"/> above 0); its variants may use <c>{count}</c>.</summary>
        public bool Repeated;
        /// <summary>For a candidate whose station has a name: its variants use <c>{station}</c>.</summary>
        public bool Named;
        public string[] Variants;
    }

    /// <summary>
    /// The editorial table: headline templates keyed by
    /// <c>(archetype, stage, kind, voice, momentum class, arity)</c>, and the per-archetype base weights
    /// scoring reads. Adding a row or a variant touches nothing else.
    ///
    /// <para>Slots: <c>{A}</c>, <c>{B}</c>, <c>{C}</c> are the candidate's subject tags in order; any
    /// other <c>{name}</c> is read from <see cref="NewsCandidate.Slots"/>. A slot value is a word or
    /// a tag, never a figure. The first letter of a rendered headline is capitalised, so a slot may
    /// open a sentence.</para>
    ///
    /// <para>The variant is <c>WorldRecipe.StableHash(storyKey|stage|sequence) mod count</c>, skipping
    /// the one the same key used last. <see cref="WorldRecipe.StableHash"/> and never
    /// <see cref="string.GetHashCode"/>, which is per-process on net9.</para>
    /// </summary>
    public static partial class NewsTemplates
    {
        private static readonly List<NewsTemplateRow> Rows = Build();

        public static IList<NewsTemplateRow> All { get { return Rows.AsReadOnly(); } }

        private static List<NewsTemplateRow> Build()
        {
            var r = new List<NewsTemplateRow>();

            // ---- event stories ----
            // station-taken: {A} winner, {B} loser, {holding} names the station from the loser's side.
            Event(r, NewsArchetype.StationTaken, 0, 2,
                "{A} seizes {holding}.",
                "{holding} falls to {A}.",
                "{A} forces take {holding}.",
                "{A} captures {holding} by force.");
            // The same cell when the station has a name: {taken} is the name, the region and the loser's
            // side, and closes the sentence.
            Named(r, NewsArchetype.StationTaken, 0, 2,
                "{A} seizes {taken}.",
                "{A} forces take {taken}.",
                "{A} storms and captures {taken}.");

            // faction-fallen: {A} the fallen faction; {B} the last to take ground from it.
            Event(r, NewsArchetype.FactionFallen, 0, 1,
                "{A} collapses, its last holdings gone and its treasury spent.",
                "The {A} faction has fallen silent, stripped of territory and credit.",
                "{A} is no more: no stations, no money, no voice.");
            Event(r, NewsArchetype.FactionFallen, 0, 2,
                "{A} collapses after losing its last ground to {B}.",
                "{B} pressure finishes {A}: the faction has fallen.",
                "With its last station gone to {B}, {A} has collapsed.");

            // pirates-routed: {A} the victor, {B} the routed faction; {A} alone is the routed faction
            // when nobody is credited.
            Event(r, NewsArchetype.PiratesRouted, 0, 2,
                "The last known {B} stronghold has fallen to {A}.",
                "{A} drives {B} from its final station.",
                "{B} pirates routed as {A} takes their last holdout.");
            Event(r, NewsArchetype.PiratesRouted, 0, 1,
                "The last known {A} stronghold has fallen.",
                "{A} pirates have been driven from their final station.");

            // pirates-return: {A} the returning faction.
            Event(r, NewsArchetype.PiratesReturn, 0, 1,
                "{A} raiders resurface, holding a station once more.",
                "Pirate activity returns as {A} seizes new ground.",
                "{A} is back: the pirates hold a station again.");

            // station-turned: {A} the resurgent faction, {B} the former owner. Stage 1 abandoned
            // ground, stage 2 a mutiny.
            Event(r, NewsArchetype.StationTurned, 1, 2,
                "A station abandoned by {B} has been taken over by {A}.",
                "{A} moves into ground {B} left behind.");
            Event(r, NewsArchetype.StationTurned, 1, 1,
                "{A} occupies an abandoned station.",
                "An abandoned station has gone over to {A}.");
            Event(r, NewsArchetype.StationTurned, 2, 2,
                "The crew of one of {B}'s stations mutinies and joins {A}.",
                "Mutiny: a neglected {B} outpost goes over to {A}.");
            Event(r, NewsArchetype.StationTurned, 2, 1,
                "A station crew mutinies and joins {A}.",
                "Mutineers hand a station to {A}.");
            // The same four cells when the station has a name.
            Named(r, NewsArchetype.StationTurned, 1, 2,
                "{station}, abandoned by {B}, has been taken over by {A}.",
                "{A} moves into {station}, left behind by {B}.");
            Named(r, NewsArchetype.StationTurned, 1, 1,
                "{A} occupies {station}, an abandoned station.",
                "{station}, an abandoned station, has gone over to {A}.");
            Named(r, NewsArchetype.StationTurned, 2, 2,
                "The {B} crew of {station} mutinies and joins {A}.",
                "Mutiny: {station} goes over from {B} to {A}.");
            Named(r, NewsArchetype.StationTurned, 2, 1,
                "The crew of {station} mutinies and joins {A}.",
                "Mutineers hand {station} to {A}.");

            // truce-broken: {A} the breaker, {B} the victim.
            Event(r, NewsArchetype.TruceBroken, 0, 2,
                "{A} breaks its truce with {B}.",
                "Truce shattered: {A} attacks {B}.",
                "{B} reports an attack by {A} in breach of their truce.");

            // raid-destroyed: {A} the defender, {B} the raider.
            Event(r, NewsArchetype.RaidDestroyed, 0, 2,
                "{A} defenders destroy {B}'s raiding party to the last ship.",
                "{B} raid on {A} ends with every ship lost.",
                "{A} wipes out a raiding force sent by {B}.");

            // convoy-plundered: {A} the raider, {B} the convoy's owner.
            Event(r, NewsArchetype.ConvoyPlundered, 0, 2,
                "{A} raiders plunder one of {B}'s convoys.",
                "{B} convoy stripped of its cargo by {A}.",
                "{A} intercepts and loots one of {B}'s cargo runs.");

            BuildTrends(r);

            AddVoicedRows(r);
            AddShockRows(r);
            return r;
        }

        private static void Event(List<NewsTemplateRow> r, NewsArchetype a, int stage, int arity, params string[] variants)
        {
            Add(r, a, stage, NewsCandidateKind.Event, NewsVoice.Wire, null, arity, variants);
        }

        private static void Named(List<NewsTemplateRow> r, NewsArchetype a, int stage, int arity, params string[] variants)
        {
            NamedVoiced(r, a, stage, NewsVoice.Wire, arity, variants);
        }

        private static void NamedVoiced(List<NewsTemplateRow> r, NewsArchetype a, int stage, NewsVoice voice, int arity, params string[] variants)
        {
            Add(r, a, stage, NewsCandidateKind.Event, voice, null, arity, variants);
            r[r.Count - 1].Named = true;
        }

        private static void Add(List<NewsTemplateRow> r, NewsArchetype a, int stage, NewsCandidateKind kind,
                                NewsVoice voice, string momentum, int arity, params string[] variants)
        {
            r.Add(new NewsTemplateRow
            {
                Archetype = a, Stage = stage, Kind = kind, Voice = voice,
                MomentumClass = momentum, Arity = arity, Variants = variants,
            });
        }

        /// <summary>The row for a candidate in a voice, or null when the table has none. A candidate
        /// standing for several merged occurrences takes a <see cref="NewsTemplateRow.Repeated"/> row when
        /// the cell has one, one with a named station a <see cref="NewsTemplateRow.Named"/> row, and any other
        /// the plain row.</summary>
        public static NewsTemplateRow Find(NewsCandidate c, NewsVoice voice)
        {
            if (c.Merged > 0)
            {
                NewsTemplateRow repeated = (c.Slot("stations") != null ? Find(c, voice, true, true) : null)
                                           ?? Find(c, voice, true, false);
                if (repeated != null) return repeated;
            }
            return (c.Slot("station") != null ? Find(c, voice, false, true) : null) ?? Find(c, voice, false, false);
        }

        private static NewsTemplateRow Find(NewsCandidate c, NewsVoice voice, bool repeated, bool named)
        {
            int arity = c.Subjects == null ? 0 : c.Subjects.Length;
            for (int i = 0; i < Rows.Count; i++)
            {
                NewsTemplateRow row = Rows[i];
                if (row.Archetype == c.Archetype && row.Stage == c.Stage && row.Kind == c.Kind
                    && row.Voice == voice && row.Arity == arity && row.Repeated == repeated && row.Named == named
                    && string.Equals(row.MomentumClass, c.MomentumClass, StringComparison.Ordinal))
                    return row;
            }
            return null;
        }

        /// <summary>Which variant to use: a stable hash of key, stage and sequence, stepping past the
        /// one the key used last when there is a choice.</summary>
        public static int ChooseVariant(string storyKey, int stage, long sequence, int count, int lastVariant)
        {
            if (count <= 1) return 0;
            int v = WorldRecipe.StableHash(storyKey + "|" + stage + "|" + sequence) % count;
            if (v == lastVariant) v = (v + 1) % count;
            return v;
        }

        /// <summary>
        /// Fills a template's slots from the candidate. Returns null and names the first slot it could
        /// not fill in <paramref name="unresolved"/>; a broadcast with a hole in it is never published.
        /// </summary>
        public static string Render(string template, NewsCandidate c, out string unresolved)
        {
            unresolved = null;
            if (template == null) { unresolved = "(template)"; return null; }
            var sb = new StringBuilder(template.Length + 32);
            int i = 0;
            while (i < template.Length)
            {
                char ch = template[i];
                if (ch != '{') { sb.Append(ch); i++; continue; }
                int close = template.IndexOf('}', i + 1);
                if (close < 0) { unresolved = template.Substring(i); return null; }
                string name = template.Substring(i + 1, close - i - 1);
                string value = SlotValue(name, c);
                if (string.IsNullOrEmpty(value)) { unresolved = name; return null; }
                sb.Append(value);
                i = close + 1;
            }
            if (sb.Length > 0 && char.IsLower(sb[0])) sb[0] = char.ToUpperInvariant(sb[0]);
            return sb.ToString();
        }

        /// <summary>The names of every slot a template uses.</summary>
        public static List<string> SlotNames(string template)
        {
            var names = new List<string>();
            int i = 0;
            while (template != null && i < template.Length)
            {
                int open = template.IndexOf('{', i);
                if (open < 0) break;
                int close = template.IndexOf('}', open + 1);
                if (close < 0) break;
                names.Add(template.Substring(open + 1, close - open - 1));
                i = close + 1;
            }
            return names;
        }

        private static string SlotValue(string name, NewsCandidate c)
        {
            if (name.Length == 1 && name[0] >= 'A' && name[0] <= 'C')
            {
                int idx = name[0] - 'A';
                return c.Subjects != null && idx < c.Subjects.Length ? c.Subjects[idx] : null;
            }
            return c.Slot(name);
        }

        // ---- base weights ----

        /// <summary>
        /// The editorial weight of an archetype at a stage, before magnitude, novelty and reach. A
        /// higher stage weighs more. Archetypes the Event stories table marks not major sit below
        /// <see cref="FactionTuning.NewsMajorScore"/>'s default so they cannot score into it.
        /// </summary>
        public static double BaseWeight(NewsArchetype a, int stage)
        {
            switch (a)
            {
                case NewsArchetype.FactionFallen: return 1.0;
                case NewsArchetype.PiratesRouted: return 0.95;
                case NewsArchetype.PiratesReturn: return 0.9;
                case NewsArchetype.TruceBroken: return 0.85;
                case NewsArchetype.StationTaken: return 0.75;
                case NewsArchetype.StationTurned: return stage >= 2 ? 0.55 : 0.5;
                case NewsArchetype.RaidDestroyed: return 0.55;
                case NewsArchetype.ConvoyPlundered: return 0.45;
                case NewsArchetype.BankPolicy: return 0.4;
                case NewsArchetype.Hoard: return Ladder(stage, 0.5, 0.65, 0.85);
                case NewsArchetype.Border: return Ladder(stage, 0.5, 0.7, 0.9);
                case NewsArchetype.WarWeary: return Ladder(stage, 0.5, 0.65, 0.65);
                case NewsArchetype.Standing: return 0.45;
                case NewsArchetype.Piracy: return 0.5;
                case NewsArchetype.Fortunes: return 0.5;
                case NewsArchetype.TradeTies: return 0.4;
                case NewsArchetype.Insolvent: return 0.5;
                case NewsArchetype.Ranking: return 0.2;
                // A warning and an end are never major by score; an onset is major by rule.
                case NewsArchetype.ShockWarning: return 0.5;
                case NewsArchetype.ShockBegins: return 0.8;
                case NewsArchetype.ShockEnds: return 0.45;
                default: return 0.3;
            }
        }

        private static double Ladder(int stage, double s1, double s2, double s3)
        {
            if (stage >= 3) return s3;
            if (stage == 2) return s2;
            return s1;
        }
    }
}
