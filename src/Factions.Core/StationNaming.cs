using System;
using System.Text;

namespace Factions.Core
{
    /// <summary>What a player faction wants done with a station's name when the station becomes
    /// theirs — founded, claimed, captured or given. Ask is the default, and ordinal 0, so a brain file
    /// that never stored a policy reads as Ask.</summary>
    public enum StationRenamePolicy
    {
        /// <summary>Keep the name; store the theme's suggestion for the player to take or leave in
        /// the station window. Never opens anything on its own.</summary>
        Ask = 0,
        /// <summary>Rename from the faction's theme, as NPC factions always do.</summary>
        Always = 1,
        /// <summary>Keep the name and suggest nothing.</summary>
        Keep = 2,
    }

    /// <summary>What to do with a station's name on acquisition, decided by
    /// <see cref="StationNaming.Decide"/>.</summary>
    public enum StationNameAction
    {
        Apply,
        Suggest,
        Keep,
    }

    /// <summary>
    /// The player faction's naming theme and rename policy: which catalogue bucket a faction's
    /// station names come from, and whether an acquisition renames.
    ///
    /// <para>A theme is a player-facing word for one of the catalogue's personality buckets
    /// (<c>StationNameCatalogue</c>): the five a faction can sensibly carry. Derelict and Factorum are
    /// buckets too, and deliberately not themes.</para>
    /// </summary>
    public static class StationNaming
    {
        public const string Military = "Military";
        public const string Miner = "Miner";
        public const string Trader = "Trader";
        public const string Builder = "Builder";
        public const string Pirate = "Pirate";

        /// <summary>The themes a player may pick, in the order a picker shows them. Military first:
        /// it is what a faction with no theme draws from.</summary>
        public static readonly string[] Themes = { Military, Miner, Trader, Builder, Pirate };

        /// <summary>Longest station name a player may set. Long enough for any catalogue name,
        /// short enough to stay readable on a HUD marker and a table row.</summary>
        public const int MaxNameLength = 40;

        /// <summary>The canonical spelling of <paramref name="theme"/>, or null for anything that is
        /// not one of <see cref="Themes"/> and for Military itself, which is the default and so is
        /// stored as nothing.</summary>
        public static string NormaliseTheme(string theme)
        {
            if (string.IsNullOrEmpty(theme)) return null;
            string t = theme.Trim();
            for (int i = 0; i < Themes.Length; i++)
            {
                if (!string.Equals(Themes[i], t, StringComparison.OrdinalIgnoreCase)) continue;
                return Themes[i] == Military ? null : Themes[i];
            }
            return null;
        }

        /// <summary>True when <paramref name="theme"/> names one of <see cref="Themes"/>.</summary>
        public static bool IsTheme(string theme)
        {
            if (string.IsNullOrEmpty(theme)) return false;
            string t = theme.Trim();
            for (int i = 0; i < Themes.Length; i++)
                if (string.Equals(Themes[i], t, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The theme a faction shows as: its stored theme, or Military.</summary>
        public static string ThemeOf(FactionState st)
        {
            string t = st != null ? NormaliseTheme(st.NamingTheme) : null;
            return t ?? Military;
        }

        /// <summary>The catalogue personality bucket a faction's station names come from. A player
        /// faction draws from its theme; an NPC faction from its personality, as it always has.</summary>
        public static string NamePoolFor(FactionState st)
        {
            if (st == null) return null;
            if (!st.IsPlayerFaction) return st.PersonalityId;
            switch (ThemeOf(st))
            {
                case Miner: return "miner";
                case Trader: return "mercantile";
                case Builder: return "settler";
                case Pirate: return "raider";
                default: return "default";
            }
        }

        /// <summary>What an acquisition does to the station's name for <paramref name="newOwner"/>.
        /// An NPC faction always renames: there is nobody to ask.</summary>
        public static StationNameAction Decide(FactionState newOwner)
        {
            if (newOwner == null || !newOwner.IsPlayerFaction) return StationNameAction.Apply;
            switch (newOwner.RenamePolicy)
            {
                case StationRenamePolicy.Always: return StationNameAction.Apply;
                case StationRenamePolicy.Keep: return StationNameAction.Keep;
                default: return StationNameAction.Suggest;
            }
        }

        /// <summary>A stored policy ordinal, with anything unknown reading as Ask.</summary>
        public static StationRenamePolicy PolicyFromOrdinal(int? ordinal)
        {
            if (!ordinal.HasValue) return StationRenamePolicy.Ask;
            switch (ordinal.Value)
            {
                case (int)StationRenamePolicy.Always: return StationRenamePolicy.Always;
                case (int)StationRenamePolicy.Keep: return StationRenamePolicy.Keep;
                default: return StationRenamePolicy.Ask;
            }
        }

        /// <summary>The pending suggestion on <paramref name="node"/> for <paramref name="ownerTag"/>,
        /// or null when there is none or it was made for a faction that no longer owns the node.</summary>
        public static string PendingSuggestion(SpatialNode node, string ownerTag)
        {
            if (node == null || string.IsNullOrEmpty(node.SuggestedName)) return null;
            if (!string.Equals(node.SuggestedNameTag, ownerTag, StringComparison.OrdinalIgnoreCase)) return null;
            if (!string.Equals(node.OwnerFactionTag, ownerTag, StringComparison.OrdinalIgnoreCase)) return null;
            return node.SuggestedName;
        }

        public static void ClearSuggestion(SpatialNode node)
        {
            if (node == null) return;
            node.SuggestedName = null;
            node.SuggestedNameTag = null;
        }

        public static void Suggest(SpatialNode node, string ownerTag, string name)
        {
            if (node == null) return;
            if (string.IsNullOrEmpty(name) || string.Equals(name, node.DisplayName, StringComparison.Ordinal))
            {
                ClearSuggestion(node);
                return;
            }
            node.SuggestedName = name;
            node.SuggestedNameTag = ownerTag;
        }

        /// <summary>True when the node carries a name of its own rather than none or its id — the
        /// rule the map labels by.</summary>
        public static bool HasOwnName(SpatialNode node)
        {
            return node != null && !string.IsNullOrWhiteSpace(node.DisplayName)
                && !string.Equals(node.DisplayName, node.Id, StringComparison.Ordinal);
        }

        /// <summary>A player-typed name made safe to put on a grid: control characters dropped, runs of
        /// whitespace collapsed, trimmed and capped at <see cref="MaxNameLength"/>. Null when nothing
        /// is left.</summary>
        public static string CleanName(string raw)
        {
            if (raw == null) return null;
            var sb = new StringBuilder(raw.Length);
            bool space = false;
            foreach (char c in raw)
            {
                if (char.IsControl(c)) continue;
                if (char.IsWhiteSpace(c))
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (space) { sb.Append(' '); space = false; }
                sb.Append(c);
                if (sb.Length >= MaxNameLength) break;
            }
            string name = sb.ToString().Trim();
            return name.Length == 0 ? null : name;
        }
    }
}
