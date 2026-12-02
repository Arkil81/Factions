using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>What a player did to an NPC faction that the faction holds against them
    /// (docs/player-base-raids.md §2).</summary>
    public enum PlayerActKind
    {
        /// <summary>A fleet hull of the faction destroyed, or shot out of action, by the player's fire.</summary>
        HullDestroyed,
        /// <summary>A hull of the faction ground by the player.</summary>
        HullGround,
        /// <summary>An occupation of the faction's station by the player, ended, taken or not.</summary>
        Occupation,
    }

    /// <summary>
    /// One player act against the faction that holds it, keyed by the player's owner key
    /// (<see cref="PlayerSiteBook.OwnerKeyOf"/>), so a player in no faction is as nameable as one in a
    /// registered player faction. Repeats of one act (same owner, kind and place) fold into one
    /// record: <see cref="Count"/> rises and <see cref="Utc"/> moves to the latest.
    ///
    /// <para>Kept apart from <see cref="FactionState.Fights"/>: a fight record carries both sides'
    /// guns and feeds the defence budget, which a player act cannot size, and a burst of acts would
    /// push a war's fights out of that list's cap.</para>
    /// </summary>
    public struct PlayerAct
    {
        public string OwnerKey;
        public PlayerActKind Kind;
        /// <summary>Node id where it happened; null when the hull was between nodes.</summary>
        public string Place;
        /// <summary>The identity behind the latest repeat.</summary>
        public long IdentityId;
        public int Count;
        public DateTime FirstUtc;
        public DateTime Utc;
    }

    public static partial class FightLedger
    {
        /// <summary>Records <paramref name="kind"/> by <paramref name="ownerKey"/> against
        /// <paramref name="victim"/> at <paramref name="place"/>, folding it into an earlier record of
        /// the same owner, kind and place, then drops the least recent past <paramref name="cap"/>.
        /// Answers the record as it now stands; default when nothing was recorded (no victim, no
        /// owner key).</summary>
        public static PlayerAct RecordPlayerAct(FactionState victim, string ownerKey, long identityId,
            PlayerActKind kind, string place, DateTime nowUtc, int cap)
        {
            if (victim == null || string.IsNullOrEmpty(ownerKey)) return default(PlayerAct);
            List<PlayerAct> acts = victim.PlayerActs;
            for (int i = 0; i < acts.Count; i++)
            {
                PlayerAct a = acts[i];
                if (a.Kind != kind || !string.Equals(a.OwnerKey, ownerKey, StringComparison.Ordinal)
                    || !string.Equals(a.Place, place, StringComparison.Ordinal)) continue;
                a.Count = Math.Max(1, a.Count) + 1;
                a.IdentityId = identityId;
                if (nowUtc > a.Utc) a.Utc = nowUtc;
                acts[i] = a;
                return a;
            }
            var act = new PlayerAct
            {
                OwnerKey = ownerKey, Kind = kind, Place = place, IdentityId = identityId,
                Count = 1, FirstUtc = nowUtc, Utc = nowUtc,
            };
            acts.Add(act);
            int limit = Math.Max(1, cap);
            if (acts.Count > limit)
            {
                acts.Sort(MostRecentActFirst);
                acts.RemoveRange(limit, acts.Count - limit);
            }
            return act;
        }

        /// <summary>Every owner key that acted against <paramref name="s"/> at or after
        /// <paramref name="sinceUtc"/>. The player counterpart of <see cref="RecentAttackers"/>,
        /// which names factions by tag; an owner key never equals a tag. Empty, never null.</summary>
        public static HashSet<string> RecentPlayerAttackers(FactionState s, DateTime sinceUtc)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (s == null) return result;
            foreach (PlayerAct a in s.PlayerActs)
                if (a.Utc >= sinceUtc && !string.IsNullOrEmpty(a.OwnerKey)) result.Add(a.OwnerKey);
            return result;
        }

        /// <summary>The <c>factions acts [tag]</c> reply: each faction's player acts, most recent
        /// first. <paramref name="tag"/> null or empty lists every faction.</summary>
        public static string DescribePlayerActs(IList<FactionState> states, string tag, DateTime nowUtc,
                                                double windowSeconds)
        {
            var inv = CultureInfo.InvariantCulture;
            var body = new StringBuilder();
            int factions = 0, total = 0, recent = 0;
            DateTime since = nowUtc.AddSeconds(-Math.Max(0, windowSeconds));
            if (states != null)
                foreach (FactionState st in states)
                {
                    if (st == null || st.PlayerActs.Count == 0) continue;
                    if (!string.IsNullOrEmpty(tag) && !string.Equals(st.Tag, tag, StringComparison.OrdinalIgnoreCase)) continue;
                    factions++;
                    var acts = new List<PlayerAct>(st.PlayerActs);
                    acts.Sort(MostRecentActFirst);
                    foreach (PlayerAct a in acts)
                    {
                        total++;
                        bool inWindow = a.Utc >= since;
                        if (inWindow) recent++;
                        body.Append("\n  ").Append(st.Tag)
                            .Append(" owner=").Append(a.OwnerKey)
                            .Append(" kind=").Append(a.Kind)
                            .Append(" place=").Append(a.Place ?? "-")
                            .Append(" count=").Append(a.Count)
                            .Append(" identity=").Append(a.IdentityId)
                            .Append(" agoMin=").Append(Math.Max(0, (nowUtc - a.Utc).TotalMinutes).ToString("0", inv))
                            .Append(" firstUtc=").Append(a.FirstUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", inv))
                            .Append(inWindow ? " recent" : "");
                    }
                }
            var sb = new StringBuilder();
            sb.Append("acts: factions=").Append(factions).Append(" acts=").Append(total)
              .Append(" recent=").Append(recent)
              .Append(" windowH=").Append((windowSeconds / 3600.0).ToString("0.#", inv));
            if (!string.IsNullOrEmpty(tag)) sb.Append(" tag=").Append(tag);
            if (total == 0) sb.Append(" (no faction holds a player act)");
            sb.Append(body);
            return sb.ToString();
        }

        private static int MostRecentActFirst(PlayerAct a, PlayerAct b)
        {
            return b.Utc.CompareTo(a.Utc);
        }
    }
}
