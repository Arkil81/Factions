using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Factions.Core
{
    /// <summary>
    /// Rewrites a space-engineers.com voter list so that each voter's <c>nickname</c> is the in-game
    /// display name of the Steam ID it was ranked by (FAC-560).
    ///
    /// <para>VoteRewards' <c>!topreward</c> asks for the list with <c>rank=steamid</c> and then looks
    /// for the entry whose <c>Nickname</c> equals the player's display name. A list ranked by Steam ID
    /// does not carry the display name, so the lookup misses and the player is told they have 0 votes.
    /// The Steam ID is taken from a <c>steamid</c> field when the entry has one, otherwise from a
    /// <c>nickname</c> that parses as one; the real shape is not documented and both are accepted.</para>
    ///
    /// <para>Anything that is not a voter list (the plugin's own <c>Error: ...</c> strings, malformed
    /// JSON, an entry whose Steam ID resolves to no name) is returned or left as it came.</para>
    /// </summary>
    public static class VoterListNames
    {
        /// <summary>The list with resolvable nicknames replaced, and how many were.
        /// <paramref name="nameOf"/> returns null for a Steam ID it does not know.</summary>
        public static string Rewrite(string json, Func<ulong, string> nameOf, out int rewritten)
        {
            rewritten = 0;
            if (string.IsNullOrEmpty(json) || nameOf == null) return json;
            string trimmed = json.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] != '{') return json;

            JObject root;
            try { root = JObject.Parse(json); }
            catch (JsonException) { return json; }

            JArray voters = Property(root, "voters") as JArray;
            if (voters == null) return json;

            foreach (JToken token in voters)
            {
                JObject voter = token as JObject;
                if (voter == null) continue;
                ulong steamId;
                if (!TryReadSteamId(Property(voter, "steamid"), out steamId)
                    && !TryReadSteamId(Property(voter, "nickname"), out steamId))
                    continue;
                string name = nameOf(steamId);
                if (string.IsNullOrEmpty(name)) continue;

                JProperty existing = FindProperty(voter, "nickname");
                if (existing != null) existing.Value = name;
                else voter["nickname"] = name;
                rewritten++;
            }
            return rewritten == 0 ? json : root.ToString(Formatting.None);
        }

        /// <summary>A Steam ID: a 64-bit individual account id, written as a number or a string.</summary>
        private static bool TryReadSteamId(JToken token, out ulong steamId)
        {
            steamId = 0;
            if (token == null) return false;
            string text = token.Type == JTokenType.Integer || token.Type == JTokenType.String
                ? token.ToString().Trim() : null;
            if (string.IsNullOrEmpty(text) || text.Length != 17) return false;
            return ulong.TryParse(text, System.Globalization.NumberStyles.None,
                                  System.Globalization.CultureInfo.InvariantCulture, out steamId)
                   && steamId >= 76561197960265728UL;
        }

        private static JToken Property(JObject o, string name)
        {
            JProperty p = FindProperty(o, name);
            return p == null ? null : p.Value;
        }

        private static JProperty FindProperty(JObject o, string name)
        {
            foreach (JProperty p in o.Properties())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }
    }
}
