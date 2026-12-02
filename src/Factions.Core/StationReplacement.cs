using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>A grid standing where a station's grid vanished.</summary>
    public struct ReplacementCandidate
    {
        public long EntityId;
        /// <summary>Between its origin and the vanished grid's.</summary>
        public double DistanceM;
        public int Blocks;
        public bool SameGridSize;
        public bool Static;
        /// <summary>Already part of a station that stands.</summary>
        public bool Tracked;
    }

    /// <summary>Which grid, if any, took the place of a station grid that vanished (FAC-581). A cut and
    /// paste closes the grid and adds a copy under a new entity id, at the same origin, a moment later.</summary>
    public static class StationReplacement
    {
        /// <summary>How long a vanished grid is waited for before its station counts as gone.</summary>
        public const double WaitSeconds = 5.0;

        /// <summary>A copy keeps the origin of the grid it was pasted from.</summary>
        public const double MaxDistanceM = 1.0;

        /// <summary>A fragment a station sheds keeps its origin too, and is far smaller than the station.</summary>
        public const double MinBlockShare = 0.5;

        /// <summary>The largest grid that can be the vanished one, or 0.</summary>
        public static long Pick(int vanishedBlocks, IList<ReplacementCandidate> candidates)
        {
            long best = 0;
            int bestBlocks = 0;
            for (int i = 0; candidates != null && i < candidates.Count; i++)
            {
                ReplacementCandidate c = candidates[i];
                if (c.EntityId == 0 || c.Tracked || !c.Static || !c.SameGridSize) continue;
                if (c.DistanceM > MaxDistanceM || c.Blocks < vanishedBlocks * MinBlockShare) continue;
                if (c.Blocks <= bestBlocks) continue;
                best = c.EntityId;
                bestBlocks = c.Blocks;
            }
            return best;
        }

        public static bool Waiting(double vanishedSeconds)
        {
            return vanishedSeconds < WaitSeconds;
        }
    }
}
