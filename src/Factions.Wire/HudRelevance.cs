using System;
using System.Collections.Generic;

namespace Factions.Wire
{
    /// <summary>What the scanner HUD shows. Follows SE's own signal mode (the H key).</summary>
    public enum HudMode : byte
    {
        /// <summary>Only what a pilot needs at a glance: threats, the places they are flying to,
        /// within <see cref="HudRelevance.DefaultBudget"/> markers. SE's DefaultMode and NoNames.</summary>
        Threat = 0,
        /// <summary>Every contact the sensor holds. SE's FullDisplay.</summary>
        All = 1,
        /// <summary>No scanner markers. SE's Off.</summary>
        Off = 2,
    }

    /// <summary>One held contact, as the relevance filter sees it.</summary>
    public struct HudCandidate
    {
        public byte Kind;
        public byte Relation;
        public double DistanceM;
        /// <summary>A plain GPS of the player's stands at it.</summary>
        public bool Pinned;
        /// <summary>Its traffic controller is talking.</summary>
        public bool Speaking;
    }

    /// <summary>
    /// Which contacts the scanner HUD draws (FAC-598, FAC-599, FAC-600). A HUD carries what a pilot
    /// needs in the next minute, and the map carries the rest. So in <see cref="HudMode.Threat"/> a
    /// contact draws only for one of these reasons, ranked in this order:
    /// <list type="number">
    /// <item>a hostile ship, grid or raid, at any range;</item>
    /// <item>an unidentified grid within <see cref="CloseUnknownM"/>;</item>
    /// <item>a station whose controller is speaking;</item>
    /// <item>a place the player has a GPS on (pinned);</item>
    /// <item>the nearest non-hostile station-like place within <see cref="NearestDockM"/>;</item>
    /// <item>a hostile-owned place within <see cref="HostileNodeM"/>.</item>
    /// </list>
    /// Ties within a reason go to the nearer contact. At most a budget of them draw. The cap does not
    /// grow with antenna count, so a longer sensor range gives earlier warning rather than more
    /// markers. Everything else is counted, not drawn.
    /// </summary>
    public static class HudRelevance
    {
        public const double CloseUnknownM = 10000.0;
        public const double NearestDockM = 20000.0;
        public const double HostileNodeM = 25000.0;
        public const int DefaultBudget = 12;
        public const int Sectors = 8;

        private const byte RelationUnknown = (byte)WireRelation.Unknown;
        private const byte RelationEnemy = 3;

        /// <summary>SE's <c>MyHudMarkerRender.SignalMode</c> ordinal (DefaultMode, FullDisplay,
        /// NoNames, Off) to the scanner's mode.</summary>
        public static HudMode FromSignalMode(int seSignalMode)
        {
            switch (seSignalMode)
            {
                case 1: return HudMode.All;
                case 3: return HudMode.Off;
                default: return HudMode.Threat;
            }
        }

        /// <summary>Why a contact draws in Threat mode, as a rank (lower is more urgent), or -1 when
        /// it does not. <paramref name="nearestDock"/> marks the one place picked by
        /// <see cref="NearestDock"/>.</summary>
        public static int Reason(HudCandidate c, bool nearestDock)
        {
            bool place = HudOverride.IsPlace(c.Kind);
            if (!place && c.Relation == RelationEnemy) return 0;
            if (c.Kind == FactionsWire.ContactKindGrid && c.Relation == RelationUnknown && c.DistanceM <= CloseUnknownM) return 1;
            if (c.Speaking) return 2;
            if (c.Pinned) return 3;
            if (nearestDock) return 4;
            if (place && c.Relation == RelationEnemy && c.DistanceM <= HostileNodeM) return 5;
            return -1;
        }

        /// <summary>The index of the nearest non-hostile place with a structure within
        /// <see cref="NearestDockM"/>, or -1.</summary>
        public static int NearestDock(IList<HudCandidate> candidates)
        {
            int best = -1;
            double bestM = NearestDockM;
            for (int i = 0; i < candidates.Count; i++)
            {
                HudCandidate c = candidates[i];
                if (!HudOverride.HasStructure(c.Kind) || c.Relation == RelationEnemy) continue;
                if (c.DistanceM <= bestM) { best = i; bestM = c.DistanceM; }
            }
            return best;
        }

        /// <summary>
        /// Fills <paramref name="show"/> (at least <c>candidates.Count</c> long) with which contacts
        /// draw, and returns how many held contacts do not. <see cref="HudMode.All"/> draws every one;
        /// <see cref="HudMode.Off"/> draws none and reports none hidden, because there is no line to
        /// report them on.
        /// </summary>
        public static int Select(IList<HudCandidate> candidates, HudMode mode, int budget, bool[] show)
        {
            int n = candidates.Count;
            if (mode != HudMode.Threat)
            {
                for (int i = 0; i < n; i++) show[i] = mode == HudMode.All;
                return 0;
            }

            int dock = NearestDock(candidates);
            var ranked = new List<KeyValuePair<long, int>>(n);
            for (int i = 0; i < n; i++)
            {
                show[i] = false;
                int reason = Reason(candidates[i], i == dock);
                if (reason < 0) continue;
                // Reason in the high bits, whole metres below: one sort key, nearest first per reason.
                long metres = (long)Math.Min(candidates[i].DistanceM, 1e12);
                ranked.Add(new KeyValuePair<long, int>(((long)reason << 40) | metres, i));
            }
            ranked.Sort((a, b) => a.Key.CompareTo(b.Key));
            int take = Math.Min(Math.Max(budget, 0), ranked.Count);
            for (int k = 0; k < take; k++) show[ranked[k].Value] = true;
            return n - take;
        }

        /// <summary>Which of <see cref="Sectors"/> screen-edge sectors a direction falls in: sector
        /// 0 is centred on +X, numbered in the direction of +Y. The direction is from screen centre in
        /// any unit.</summary>
        public static int Sector(double dx, double dy)
        {
            double width = 2.0 * Math.PI / Sectors;
            double angle = Math.Atan2(dy, dx) + width / 2.0;
            int s = (int)Math.Floor(angle / width) % Sectors;
            return s < 0 ? s + Sectors : s;
        }

        /// <summary>The direction at the centre of a sector, as a unit vector.</summary>
        public static void SectorDirection(int sector, out double dx, out double dy)
        {
            double angle = sector * (2.0 * Math.PI / Sectors);
            dx = Math.Cos(angle);
            dy = Math.Sin(angle);
        }
    }
}
