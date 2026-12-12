using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Whose a block that Restore places is. A restore may be paid for by anyone the ship's
    /// owner shares a block with, and the ship it rebuilds stays the owner's: a block that went to
    /// the payer would be shared on the payer's terms, so a payer outside the owner's faction would
    /// leave the owner a ship they can no longer fully use.</summary>
    public static class RestorationOwner
    {
        /// <summary>The payer when they are one of <paramref name="bigOwners"/>, so a co-owner's
        /// restore keeps their own blocks theirs; otherwise the first non-zero big owner; and the
        /// payer when the ship has none.</summary>
        public static long For(IList<long> bigOwners, long payer)
        {
            if (bigOwners == null || bigOwners.Count == 0) return payer;
            if (payer != 0 && bigOwners.Contains(payer)) return payer;
            foreach (long owner in bigOwners)
                if (owner != 0) return owner;
            return payer;
        }
    }
}
