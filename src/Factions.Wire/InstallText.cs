using System;

namespace Factions.Wire
{
    /// <summary>
    /// How the client words a station upgrade under way (<see cref="WireNodeDetail.InstallCap"/>,
    /// <see cref="WireAssetNode.InstallCap"/>, <see cref="WireDevelopBlock.Installing"/>). One place,
    /// so the station window, the develop menu and the Assets page say it the same way, and so it can
    /// be tested without a game.
    /// </summary>
    public static class InstallText
    {
        /// <summary>True when the fields describe an upgrade under way.</summary>
        public static bool Any(string cap, int level)
        {
            return !string.IsNullOrEmpty(cap) && level > 0;
        }

        /// <summary>"12 min left", or "finishing" once the time has passed and the server has not yet
        /// landed it. Empty when there is no finish time.</summary>
        public static string Left(long untilTicks, long nowTicks)
        {
            if (untilTicks <= 0) return "";
            string left = DiplomacyText.Remaining(untilTicks, nowTicks);
            return left == "now" ? "finishing" : left + " left";
        }

        /// <summary>"Refinery level 3: 12 min left". Empty when nothing is under way.</summary>
        public static string Line(string cap, int level, long untilTicks, long nowTicks)
        {
            if (!Any(cap, level)) return "";
            string left = Left(untilTicks, nowTicks);
            return UiText.Capability(cap) + " level " + level + (left.Length > 0 ? ": " + left : "");
        }

        /// <summary>The develop menu's status cell for a row at a busy station: the row being
        /// installed says so, every other row says what it waits behind.</summary>
        public static string Short(string rowCap, string cap, long untilTicks, long nowTicks)
        {
            string left = Left(untilTicks, nowTicks);
            if (string.Equals(rowCap, cap, StringComparison.OrdinalIgnoreCase))
                return "Installing" + (left.Length > 0 ? ", " + left : "");
            return "Busy";
        }

        /// <summary>The develop menu's detail sentence for a row at a busy station.</summary>
        public static string Long(string cap, int level, long untilTicks, long nowTicks)
        {
            return "This station is installing " + Line(cap, level, untilTicks, nowTicks)
                   + ". A station runs one upgrade at a time; the next can start when it lands.";
        }
    }
}
