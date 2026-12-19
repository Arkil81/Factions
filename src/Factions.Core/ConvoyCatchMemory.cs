using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One fleet that caught a convoy: when, whose, and the firepower it brought.</summary>
    public struct ConvoyCatch
    {
        public DateTime Utc;
        public string By;
        public float Dps;
    }

    /// <summary>
    /// What has actually caught a faction's convoys, kept on the victim's state
    /// (<see cref="FactionState.ConvoyCatches"/>) for <see cref="FactionTuning.ConvoyCatchMemoryHours"/>.
    /// Route pricing (<see cref="TransitRisk"/>) reads it as the catchers to expect in that faction's
    /// space: a catch is made by one fleet, which is a small part of what its region holds.
    /// <para>Filed at every convoy meeting the sim settles, whatever its outcome. Player factions file
    /// nothing: their convoys are not priced.</para>
    /// </summary>
    public static class ConvoyCatchMemory
    {
        public const int Cap = 64;

        public static void Note(FactionState victim, string byTag, double dps, DateTime nowUtc, FactionTuning t)
        {
            if (victim == null || victim.IsPlayerFaction || string.IsNullOrEmpty(byTag) || dps <= 0) return;
            TimeSpan window = Window(t);
            if (window <= TimeSpan.Zero) return;
            List<ConvoyCatch> list = victim.ConvoyCatches;
            list.RemoveAll(c => nowUtc - c.Utc >= window);
            list.Add(new ConvoyCatch { Utc = nowUtc, By = byTag, Dps = (float)dps });
            if (list.Count > Cap) list.RemoveRange(0, list.Count - Cap);
        }

        /// <summary>The firepower of each remembered catch by <paramref name="byTag"/>, ascending; null when
        /// there is none inside the window.</summary>
        public static double[] Met(FactionState victim, string byTag, DateTime nowUtc, FactionTuning t)
        {
            if (victim == null || byTag == null || victim.ConvoyCatches.Count == 0) return null;
            TimeSpan window = Window(t);
            List<double> met = null;
            foreach (ConvoyCatch c in victim.ConvoyCatches)
            {
                if (nowUtc - c.Utc >= window || !string.Equals(c.By, byTag, StringComparison.Ordinal)) continue;
                (met ?? (met = new List<double>())).Add(c.Dps);
            }
            if (met == null) return null;
            met.Sort();
            return met.ToArray();
        }

        private static TimeSpan Window(FactionTuning t)
        {
            return t != null && t.ConvoyCatchMemoryHours > 0 ? TimeSpan.FromHours(t.ConvoyCatchMemoryHours) : TimeSpan.Zero;
        }
    }
}
