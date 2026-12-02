using System;

namespace Factions.Core
{
    /// <summary>What to do with a standing station whose node may have changed owner.</summary>
    public enum OwnerRespawn
    {
        /// <summary>It stands for the node's owner, or the owner cannot stand one.</summary>
        Keep,
        /// <summary>It is to be rebuilt, and a player is aboard.</summary>
        Hold,
        /// <summary>Close it now; it spawns again as the new owner's.</summary>
        Respawn
    }

    /// <summary>A station grid is owned by the faction it spawned for, so a change of owner rebuilds
    /// it (FAC-578).</summary>
    public static class StationOwnerRespawn
    {
        /// <summary>Whether the grid standing for <paramref name="stoodFor"/> is not its node's owner's.</summary>
        public static bool Due(string stoodFor, string owner)
        {
            return !string.IsNullOrEmpty(stoodFor) && !string.IsNullOrEmpty(owner)
                && !string.Equals(stoodFor, owner, StringComparison.OrdinalIgnoreCase);
        }

        /// <param name="ownerCanStand">The owner can spawn a station and holds this one's record, so
        /// a close is followed by a spawn.</param>
        public static OwnerRespawn Decide(string stoodFor, string owner, bool ownerCanStand, bool playerAboard)
        {
            if (!Due(stoodFor, owner) || !ownerCanStand) return OwnerRespawn.Keep;
            return playerAboard ? OwnerRespawn.Hold : OwnerRespawn.Respawn;
        }

        /// <summary>What players near a held station are told.</summary>
        public static string HeldNotice(string nodeId, string owner)
        {
            return "The station at " + nodeId + " is " + owner + "'s now. It rebuilds as theirs when everyone is clear of it.";
        }
    }
}
