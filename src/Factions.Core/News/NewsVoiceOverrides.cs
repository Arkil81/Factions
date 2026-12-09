using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Factions.Core
{
    /// <summary>One tag's entry in <c>news_voices.json</c>.</summary>
    public sealed class NewsVoiceOverride
    {
        public string Tag;

        /// <summary>The outlet name; null keeps the derived one.</summary>
        public string Outlet;

        /// <summary>True when the entry names a voice; false keeps the derived voice.</summary>
        public bool HasVoice;

        /// <summary>With <see cref="HasVoice"/>: the faction never broadcasts.</summary>
        public bool Silent;

        /// <summary>With <see cref="HasVoice"/> and not <see cref="Silent"/>: the leaning.
        /// <see cref="NewsVoice.Official"/> is a faction with no leaning.</summary>
        public NewsVoice Voice;
    }

    /// <summary>
    /// <c>news_voices.json</c>: an optional operator input mapping a faction tag to an outlet name and
    /// a voice, overriding what <see cref="NewsVoices"/> derives from the personality.
    ///
    /// <code>
    /// {
    ///   "IGSL": { "Outlet": "IGSL Commons", "Voice": "populist" },
    ///   "FCTM": { "Voice": "official" },
    ///   "NBS":  { "Outlet": "NBS Bulletin" }
    /// }
    /// </code>
    ///
    /// <para>Voices: <c>official</c> (no leaning), <c>business</c>, <c>populist</c>,
    /// <c>bellicose</c>, <c>none</c> (never broadcasts). Property names and voices are
    /// case-insensitive; a key starting with <c>_</c> is a comment. An entry that names a voice
    /// replaces the derived one, silence included: an <c>Implacable</c> faction given a voice
    /// speaks. A player faction never speaks whatever the file says.</para>
    ///
    /// <para><see cref="Parse"/> never throws and logs nothing: an absent file is empty with no
    /// errors, a malformed one is empty with one error, and a bad entry is skipped (or keeps its valid
    /// part) with an error naming it. The host logs the errors.</para>
    /// </summary>
    public sealed class NewsVoiceOverrides
    {
        public const string FileName = "news_voices.json";

        /// <summary>Longest outlet name kept; a longer one is cut.</summary>
        public const int OutletMaxLength = 48;

        public static readonly NewsVoiceOverrides Empty = new NewsVoiceOverrides();

        private readonly Dictionary<string, NewsVoiceOverride> _byTag =
            new Dictionary<string, NewsVoiceOverride>(StringComparer.OrdinalIgnoreCase);

        public int Count { get { return _byTag.Count; } }

        /// <summary>The entry for <paramref name="tag"/>, or null.</summary>
        public NewsVoiceOverride Get(string tag)
        {
            NewsVoiceOverride o;
            return tag != null && _byTag.TryGetValue(tag, out o) ? o : null;
        }

        /// <summary>Entries in tag order.</summary>
        public List<NewsVoiceOverride> Entries()
        {
            var list = new List<NewsVoiceOverride>(_byTag.Values);
            list.Sort((a, b) => string.CompareOrdinal(a.Tag, b.Tag));
            return list;
        }

        public void Set(NewsVoiceOverride o)
        {
            if (o == null || string.IsNullOrEmpty(o.Tag)) return;
            _byTag[o.Tag] = o;
        }

        /// <summary>
        /// Reads the file's text. <paramref name="json"/> null or blank (the file is absent or empty)
        /// gives an empty set and no errors.
        /// </summary>
        public static NewsVoiceOverrides Parse(string json, out List<string> errors)
        {
            errors = new List<string>();
            var result = new NewsVoiceOverrides();
            if (string.IsNullOrWhiteSpace(json)) return result;

            JObject root;
            try
            {
                JToken token = JToken.Parse(json);
                root = token as JObject;
                if (root == null)
                {
                    errors.Add(FileName + ": expected an object mapping tag to { Outlet, Voice }, found " + token.Type);
                    return result;
                }
            }
            catch (JsonException ex)
            {
                errors.Add(FileName + ": not valid JSON: " + ex.Message);
                return result;
            }

            foreach (JProperty prop in root.Properties())
            {
                string tag = prop.Name == null ? "" : prop.Name.Trim();
                if (tag.StartsWith("_", StringComparison.Ordinal)) continue;
                if (tag.Length == 0) { errors.Add(FileName + ": an entry has an empty tag"); continue; }

                JObject entry = prop.Value as JObject;
                if (entry == null) { errors.Add(FileName + ": " + tag + ": expected { Outlet, Voice }"); continue; }

                var o = new NewsVoiceOverride { Tag = tag };
                foreach (JProperty field in entry.Properties())
                {
                    string name = field.Name ?? "";
                    if (name.StartsWith("_", StringComparison.Ordinal)) continue;
                    if (string.Equals(name, "Outlet", StringComparison.OrdinalIgnoreCase))
                    {
                        string outlet = field.Value.Type == JTokenType.String ? ((string)field.Value).Trim() : null;
                        if (string.IsNullOrEmpty(outlet)) { errors.Add(FileName + ": " + tag + ": Outlet is not a non-empty string"); continue; }
                        if (outlet.Length > OutletMaxLength) outlet = outlet.Substring(0, OutletMaxLength).TrimEnd();
                        o.Outlet = outlet;
                    }
                    else if (string.Equals(name, "Voice", StringComparison.OrdinalIgnoreCase))
                    {
                        string voice = field.Value.Type == JTokenType.String ? ((string)field.Value).Trim() : null;
                        bool silent;
                        NewsVoice v;
                        if (!TryParseVoice(voice, out v, out silent))
                        {
                            errors.Add(FileName + ": " + tag + ": unknown Voice '" + (voice ?? field.Value.ToString())
                                       + "' (official, business, populist, bellicose, none)");
                            continue;
                        }
                        o.HasVoice = true;
                        o.Silent = silent;
                        o.Voice = v;
                    }
                    else
                    {
                        errors.Add(FileName + ": " + tag + ": unknown field '" + name + "'");
                    }
                }
                if (o.Outlet == null && !o.HasVoice) { errors.Add(FileName + ": " + tag + ": nothing to apply"); continue; }
                result.Set(o);
            }
            return result;
        }

        /// <summary>Reads a voice name. <c>none</c> and <c>silent</c> mean the faction never
        /// broadcasts.</summary>
        public static bool TryParseVoice(string s, out NewsVoice voice, out bool silent)
        {
            voice = NewsVoice.Official;
            silent = false;
            switch ((s ?? "").Trim().ToLowerInvariant())
            {
                case "official": voice = NewsVoice.Official; return true;
                case "business": voice = NewsVoice.Business; return true;
                case "populist": voice = NewsVoice.Populist; return true;
                case "bellicose": voice = NewsVoice.Bellicose; return true;
                case "none":
                case "silent": silent = true; return true;
                default: return false;
            }
        }
    }
}
