using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace Factions.Core
{
    /// <summary>What a presence source can say about one player's last time online.</summary>
    public enum PresenceAnswer : byte
    {
        /// <summary>Never seen online. Read as no evidence either way, the way a player index that has
        /// not met them reads.</summary>
        NeverSeen = 0,
        /// <summary>Last seen at the time given.</summary>
        Seen = 1,
        /// <summary>The source cannot say: a Nexus agent whose copy of the authority's player index is
        /// missing, unreadable or stale.</summary>
        Unknown = 2,
    }

    /// <summary>
    /// The online state of a victim faction (or factionless owner), folded from each human member's
    /// last-seen (FAC-534, FAC-689). Online when any member was seen within the online slack; otherwise
    /// offline since the most recent member's last-seen. A member the source cannot answer for makes an
    /// offline reading untrustworthy, so the victim is then not judgeable unless another member is online.
    /// </summary>
    public struct VictimPresence
    {
        public bool Online;
        /// <summary>The most recent member's last-seen; <see cref="DateTime.MinValue"/> when no member's is known.</summary>
        public DateTime OfflineSinceUtc;
        public bool LastSeenKnown;
        /// <summary>The member last seen.</summary>
        public long LastMember;
        /// <summary>At least one member's last-seen could not be read.</summary>
        public bool AnyUnknown;

        public static VictimPresence Empty()
        {
            return new VictimPresence { OfflineSinceUtc = DateTime.MinValue };
        }

        /// <summary>Whether an offline reading can be acted on: a member is online, or every member's
        /// last-seen was readable.</summary>
        public bool Judgeable { get { return Online || !AnyUnknown; } }

        /// <summary>Null when online: the argument <see cref="OfflineRaidLedger.Classify"/> takes.</summary>
        public DateTime? OfflineSince { get { return Online ? (DateTime?)null : OfflineSinceUtc; } }

        public void Observe(long member, PresenceAnswer answer, DateTime seenUtc, DateTime nowUtc, TimeSpan onlineSlack)
        {
            if (answer == PresenceAnswer.Unknown) { AnyUnknown = true; return; }
            if (answer != PresenceAnswer.Seen) return;
            if (nowUtc - seenUtc < onlineSlack) Online = true;
            if (!LastSeenKnown || seenUtc > OfflineSinceUtc)
            {
                OfflineSinceUtc = seenUtc;
                LastMember = member;
                LastSeenKnown = true;
            }
        }
    }

    /// <summary>
    /// The authority's <c>players.json</c> as a Nexus agent reads it from the shared data directory
    /// (FAC-689). The authority rewrites it every 10 s with every player on the cluster, its own and
    /// the agents', so it is the agent's only cluster-wide answer to "is this player online".
    ///
    /// <para>Keyed by SteamID: the file's identity ids are the authority's, and Nexus does not promise
    /// the same identity id on every shard.</para>
    /// </summary>
    public sealed class SharedPlayerIndex
    {
        private readonly Dictionary<ulong, DateTime> _lastSeen = new Dictionary<ulong, DateTime>();
        private readonly HashSet<ulong> _online = new HashSet<ulong>();

        /// <summary>When the authority wrote the file.</summary>
        public DateTime AtUtc { get; private set; }

        public int KnownCount { get { return _lastSeen.Count; } }
        public int OnlineCount { get { return _online.Count; } }

        /// <summary>False for text that is not a player index with a write time.</summary>
        public static bool TryParse(string json, out SharedPlayerIndex index)
        {
            index = null;
            if (string.IsNullOrEmpty(json)) return false;
            FileDto file;
            try
            {
                file = JsonConvert.DeserializeObject<FileDto>(json,
                    new JsonSerializerSettings { DateTimeZoneHandling = DateTimeZoneHandling.Utc });
            }
            catch (JsonException) { return false; }
            if (file == null || file.At == default(DateTime)) return false;

            var result = new SharedPlayerIndex { AtUtc = file.At };
            if (file.Known != null)
            {
                foreach (KeyValuePair<string, KnownDto> p in file.Known)
                {
                    ulong steam;
                    if (p.Value == null || !TryParseSteam(p.Key, out steam)) continue;
                    result._lastSeen[steam] = p.Value.LastSeenUtc;
                }
            }
            if (file.Online != null)
            {
                for (int i = 0; i < file.Online.Count; i++)
                {
                    ulong steam;
                    if (file.Online[i] != null && TryParseSteam(file.Online[i].SteamId, out steam)) result._online.Add(steam);
                }
            }
            index = result;
            return true;
        }

        /// <summary>Written within <paramref name="maxAge"/> of <paramref name="nowUtc"/>.</summary>
        public bool IsFresh(DateTime nowUtc, TimeSpan maxAge)
        {
            return nowUtc - AtUtc <= maxAge;
        }

        /// <summary>A player on the latest write's online list is online now: the file is fresh, and
        /// reading its write time instead would age a connected player by the file's age. Anyone else
        /// is their recorded last-seen. A stale file answers <see cref="PresenceAnswer.Unknown"/> for
        /// everyone: it would age every remote player into offline while the authority is down.</summary>
        public PresenceAnswer LastSeen(ulong steamId, DateTime nowUtc, TimeSpan maxAge, out DateTime seenUtc)
        {
            seenUtc = default(DateTime);
            if (!IsFresh(nowUtc, maxAge)) return PresenceAnswer.Unknown;
            if (steamId == 0) return PresenceAnswer.NeverSeen;
            if (_online.Contains(steamId)) { seenUtc = nowUtc; return PresenceAnswer.Seen; }
            DateTime seen;
            if (!_lastSeen.TryGetValue(steamId, out seen)) return PresenceAnswer.NeverSeen;
            seenUtc = seen;
            return PresenceAnswer.Seen;
        }

        private static bool TryParseSteam(string s, out ulong steam)
        {
            return ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out steam) && steam != 0;
        }

        private sealed class FileDto
        {
            public DateTime At { get; set; }
            public List<OnlineDto> Online { get; set; }
            public Dictionary<string, KnownDto> Known { get; set; }
        }

        private sealed class OnlineDto
        {
            public string SteamId { get; set; }
        }

        private sealed class KnownDto
        {
            public DateTime LastSeenUtc { get; set; }
        }
    }
}
