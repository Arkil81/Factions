using System;
using System.Collections.Generic;

namespace Factions.Core
{
    public sealed partial class WorldModel
    {
        /// <summary>Every player the host can place this pass, replaced wholesale each time the host
        /// samples them. Empty in the sim and before the first sample, which reads as nobody present:
        /// a site raid needs an owner at the site (docs/player-base-raids.md, locked decision 1).
        /// Not persisted.</summary>
        public readonly List<PlayerPresence> PlayersPresent = new List<PlayerPresence>();

        /// <summary>Reputation changes site raids owe SE (<see cref="WarDeclaration"/>), drained by
        /// the host on the game thread. Not persisted: a declaration lost to a restart leaves a raid
        /// whose hulls hold fire, which the owner-near gate ends with the visit.</summary>
        public readonly List<WarDeclaration> PendingWarDeclarations = new List<WarDeclaration>();

        /// <summary>What site owners are to be told about raids on their bases, drained by the host
        /// with <see cref="PendingWarDeclarations"/>. Not persisted: a notice lost to a restart is a
        /// raid that arrives unannounced, which is what it was before slice 5.</summary>
        public readonly List<SiteRaidNotice> PendingSiteRaidNotices = new List<SiteRaidNotice>();

        /// <summary>What player station owners are to be told about raids on their shields
        /// (<see cref="StationShield"/>), drained by the host with <see cref="PendingSiteRaidNotices"/>.
        /// Queued for any owner; the host delivers only to a player faction's online members. Not
        /// persisted.</summary>
        public readonly List<ShieldNotice> PendingShieldNotices = new List<ShieldNotice>();

        /// <summary>Raids whose owner has had the engaged notice, by fleet log id, so a siege's later
        /// dwells do not repeat it. Not persisted: a restart may tell a running raid once more.</summary>
        public readonly HashSet<string> ShieldEngagedTold = new HashSet<string>();

        /// <summary>When a pilot was first seen on the server, by identity, from the host's player
        /// index (<c>players.json</c> <c>FirstSeenUtc</c>); null when the host has never seen them. The
        /// new-player grace of a player hunt reads it (<see cref="PlayerHuntGuard"/>, FAC-617 slice 4b),
        /// and an unknown pilot is treated as new. Null in the sim, where nobody is ever prey.</summary>
        public Func<long, DateTime?> PlayerFirstSeen;
    }
}
