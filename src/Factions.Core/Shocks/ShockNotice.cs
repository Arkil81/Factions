using System;

namespace Factions.Core
{
    /// <summary>
    /// A phase change of an armed shock, returned by <see cref="ShockEngine.Step"/> for the caller to turn
    /// into a news candidate (docs/world-shocks.md, Reporting through the news desk). A dry shock
    /// produces none.
    /// </summary>
    public sealed class ShockNotice
    {
        public long ShockId;
        public ShockKind Kind;
        /// <summary>The phase entered: <see cref="ShockPhase.Brewing"/>, <see cref="ShockPhase.Ramp"/>
        /// (onset) or <see cref="ShockPhase.Ended"/>.</summary>
        public ShockPhase Phase;
        /// <summary>The factions it names; empty for a world-wide shock.</summary>
        public string[] Subjects = new string[0];
        /// <summary>Why it ended, for <see cref="ShockPhase.Ended"/>: as <see cref="ShockHistoryDoc.Reason"/>.</summary>
        public string Reason;
        /// <summary>The scope the shock is reported under (an item key for a commodity shock); the
        /// world for a world-wide shock.</summary>
        public ShockScope Scope = ShockScope.World;
        /// <summary>For <see cref="ShockPhase.Ended"/>: true when the shock reached its onset, false when
        /// it ended while brewing or was stopped at its onset.</summary>
        public bool Began;
        public DateTime Utc;
    }
}
