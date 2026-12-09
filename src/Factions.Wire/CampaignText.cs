using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Wire
{
    /// <summary>
    /// The words for why a campaign is not acting, the terms it is placed under, the yard a doctrine
    /// line builds at, and the ores a Mine hub can reach. Here rather than in the client so the wire
    /// tests reach it. ASCII only.
    /// </summary>
    public static class CampaignText
    {
        /// <summary><see cref="WireCampaign.Hold"/> as a sentence, or empty for 0 (it acted, or
        /// nothing was due). <paramref name="defend"/> words a defend circuit rather than a strike;
        /// <paramref name="price"/> is the cost of one, 0 when not known.</summary>
        public static string HoldLine(byte hold, bool defend, long price)
        {
            string what = defend ? "circuit" : "strike";
            switch (hold)
            {
                case 1:
                    return defend
                        ? "Waiting: no station in the region is due a visit."
                        : "Waiting: no target it may strike right now.";
                case 2:
                    return "Held: the treasury holds less than one " + what
                           + (price > 0 ? " (" + UiText.Credits(price) + ")" : "") + ".";
                case 3:
                    return "Held: the faction's spending limit for " + what + "s in this window is used up.";
                case 4:
                    return defend
                        ? "Held: no station can field a patrol ship. Build one, or add a doctrine line for it."
                        : "Held: no station can field a combat ship for it. Build one, or add a doctrine line for it.";
                case 5:
                    return "Held: one of the faction's own stations is under attack and unanswered; defence comes first.";
                default:
                    return "";
            }
        }

        /// <summary>The one-word form for a table cell: "no target", "treasury", "budget", "no ships",
        /// "home threat", or empty for 0.</summary>
        public static string HoldShort(byte hold)
        {
            switch (hold)
            {
                case 1: return "no target";
                case 2: return "treasury";
                case 3: return "budget";
                case 4: return "no ships";
                case 5: return "home threat";
                default: return "";
            }
        }

        /// <summary>"It stands for 6 h 00 min unless you cancel it." Empty when the duration was not
        /// sent.</summary>
        public static string DurationLine(long durationSeconds)
        {
            if (durationSeconds <= 0) return "";
            return "It stands for " + UiText.Duration(durationSeconds) + " unless you cancel it.";
        }

        /// <summary>The state cell of a doctrine line that is building: "building 2 at Kirkwood Yard",
        /// "building 3 at Kirkwood Yard and 1 other yard". Without a yard (an older server) it is
        /// "building 2", as before.</summary>
        public static string BuildingAt(int building, string yardName, string yardId, int yards)
        {
            string head = "building " + building.ToString(CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(yardId) || yards <= 0) return head;
            string text = head + " at " + UiText.Place(yardName, yardId);
            int others = yards - 1;
            if (others > 0)
                text += " and " + others.ToString(CultureInfo.InvariantCulture)
                        + (others == 1 ? " other yard" : " other yards");
            return text;
        }

        /// <summary>The ore name a Mine order's weight list uses for yield key <paramref name="key"/>
        /// ("Ore:Iron" is "Iron"), or null for a key the list cannot name. Mirrors
        /// <c>Factions.Core.OreWeightSpec.TokenName</c>, which the server parses with.</summary>
        public static string OreToken(string key)
        {
            const string prefix = "Ore:";
            if (string.IsNullOrEmpty(key) || !key.StartsWith(prefix, StringComparison.Ordinal)) return null;
            string name = key.Substring(prefix.Length);
            return name.Length == 0 || name.IndexOf(':') >= 0 || name.IndexOf(',') >= 0 ? null : name;
        }

        /// <summary>"In reach: Iron (4 deposits), Nickel (1 deposit)", the first
        /// <paramref name="max"/> then "and N more" (it is one label line). Empty for no ores or a
        /// server that does not send them.</summary>
        public static string OresInReach(WireCatchmentOre[] ores, int max = 5)
        {
            if (ores == null || ores.Length == 0) return "";
            var sb = new StringBuilder("In reach: ");
            bool first = true;
            int shown = 0, more = 0;
            foreach (WireCatchmentOre ore in ores)
            {
                string name = OreToken(ore.Key);
                if (name == null) continue;
                if (shown >= max) { more++; continue; }
                shown++;
                if (!first) sb.Append(", ");
                first = false;
                sb.Append(name).Append(" (").Append(ore.Deposits.ToString(CultureInfo.InvariantCulture))
                  .Append(ore.Deposits == 1 ? " deposit)" : " deposits)");
            }
            if (first) return "";
            if (more > 0) sb.Append(" and ").Append(more.ToString(CultureInfo.InvariantCulture)).Append(" more");
            return sb.ToString();
        }

        /// <summary><paramref name="current"/> with <paramref name="oreName"/> added at weight 1, or
        /// unchanged when it already names that ore. Weights are relative, so "Iron:1, Nickel:1" is
        /// an even split the player can then edit.</summary>
        public static string AddOre(string current, string oreName)
        {
            if (string.IsNullOrEmpty(oreName)) return current ?? "";
            string text = (current ?? "").Trim();
            foreach (string raw in text.Split(','))
            {
                string token = raw.Trim();
                int colon = token.IndexOf(':');
                string name = colon >= 0 ? token.Substring(0, colon).Trim() : token;
                if (string.Equals(name, oreName, StringComparison.OrdinalIgnoreCase)) return text;
            }
            return text.Length == 0 ? oreName + ":1" : text + ", " + oreName + ":1";
        }
    }
}
