namespace Factions.Core
{
    /// <summary>What a viewer may be told about a station's store. A byte, because it rides the
    /// map and node-detail wire.</summary>
    public enum StoreState : byte
    {
        /// <summary>Not identified yet, or no station stands there: nothing is known.</summary>
        Unknown = 0,
        /// <summary>Identified, and its owner keeps no store for players.</summary>
        None = 1,
        /// <summary>Identified, and its owner trades with players there.</summary>
        Trades = 2,
    }

    /// <summary>
    /// The one rule for whether a station's store may be named to a viewer, shared by the map marker
    /// and the node window so the two cannot disagree (FAC-575, STN-1/STN-9/MAP-13).
    ///
    /// <para><b>A store is an Identity-tier fact.</b> Whether a faction trades is a property of who
    /// owns the station, so it opens with the owner's name and never before it
    /// (docs/fog-of-war.md, Intelligence grades). What the store sells is a further step: listing
    /// counts follow the market's own Offered channel, which shows an enemy nothing, and a station
    /// out of sensor contact gets no counts at all, because a count from memory would be a number
    /// nobody measured.</para>
    /// </summary>
    public static class StoreDisclosure
    {
        /// <param name="tier">The viewer's intel tier for the node.</param>
        /// <param name="hasStation">A station stands on the node.</param>
        /// <param name="keepsStore">The node has an owner, and that owner's faction type keeps a
        /// player store (<see cref="FactionStorePolicy.HasPlayerStore"/>).</param>
        public static StoreState Of(IntelTier tier, bool hasStation, bool keepsStore)
        {
            if (!IntelGrade.ShowsIdentity(tier) || !hasStation) return StoreState.Unknown;
            return keepsStore ? StoreState.Trades : StoreState.None;
        }

        /// <summary>Whether the store's listing counts may be shown: a trading store, not hostile to
        /// the viewer, and either the viewer's own or under a sensor now.</summary>
        public static bool ShowsListingCounts(StoreState state, bool own, bool hostile, bool live)
        {
            if (state != StoreState.Trades) return false;
            if (own) return true;
            return !hostile && live;
        }
    }
}
