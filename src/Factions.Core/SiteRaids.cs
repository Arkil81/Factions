using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>A player standing at a position this pass, as the host reports it. One per online
    /// player whose character or controlled grid has a position; SE-free numbers only.</summary>
    public struct PlayerPresence
    {
        public long IdentityId;
        /// <summary>SE faction id, zero when the player is in none.</summary>
        public long FactionId;
        public Vec3 PositionKm;

        /// <summary>The owner key this player answers to, in <see cref="PlayerSiteBook.OwnerKeyOf"/>'s
        /// form.</summary>
        public string OwnerKey { get { return PlayerSiteBook.OwnerKeyOf(FactionId, IdentityId); } }
    }

    /// <summary>A reputation change a site raid owes SE, queued by Core and applied by the host on the
    /// game thread. Written when a faction in <see cref="FactionTuning.SiteRaidAnyRelationTags"/>
    /// raids an owner SE does not yet rate Enemies.</summary>
    public struct WarDeclaration
    {
        public string FactionTag;
        public string OwnerKey;
    }

    public enum SiteRaidNoticeKind
    {
        Launched = 0,
        BrokeOff = 1,
        /// <summary>The raid is gathering and will reach the site at <see cref="SiteRaidNotice.EtaUtc"/>;
        /// it has not left yet (<see cref="FactionTuning.SiteRaidMinWarningMinutes"/>).</summary>
        Mustering = 2,
    }

    /// <summary>What a site's owners are told about a raid on it (docs/player-base-raids.md slice 5),
    /// queued by Core and delivered by the host to every online identity <see cref="OwnerKey"/> names.</summary>
    public struct SiteRaidNotice
    {
        public SiteRaidNoticeKind Kind;
        public string FactionTag;
        public string OwnerKey;
        public string SiteId;
        /// <summary>The site's most valuable grid, whose name the notice gives the base.</summary>
        public long GridEntityId;
        public SiteRaidMotive Motive;
        public DateTime EtaUtc;
        public bool DeclaredWar;
    }

    /// <summary>Why a faction raids a player site (docs/player-base-raids.md §3).</summary>
    public enum SiteRaidMotive
    {
        Retaliation = 0,
        Hostile = 1,
        Predation = 2,
    }

    /// <summary>One site a faction would raid now, and on what terms.</summary>
    public struct SiteRaidPick
    {
        public PlayerSite Site;
        public SiteRaidMotive Motive;
        public double Score;
        /// <summary>The DPS the squadron has to bring: <c>DefenceDps × RaidOverwhelmMargin</c>.</summary>
        public double WantedDps;
        /// <summary>Distance from the site of the nearest owner, km.</summary>
        public double OwnerKm;
        /// <summary>The owner is not Enemies yet; the dispatch declares war.</summary>
        public bool DeclaresWar;
    }

    /// <summary>
    /// Raids on player sites (docs/player-base-raids.md §3 and §4): which site a faction raids, on
    /// which motive, and against what strength. The pure half; <c>FleetManager</c> dispatches the pick
    /// and the host materialises and fights it.
    ///
    /// <para><b>Gates, all of them hard.</b> The owner must be within
    /// <see cref="FactionTuning.ObservationRadiusKm"/> of the site (locked decision 1), so the fight is
    /// always materialised. A safe-zoned site is never a target, nor is one with no guns or worth less
    /// than <see cref="FactionTuning.SiteRaidMinValue"/>. The owner must be Enemies of the
    /// raiding faction in SE, the relation its hulls fire on, unless the faction is listed in
    /// <see cref="FactionTuning.SiteRaidAnyRelationTags"/>. One raid per site at a time, and
    /// <see cref="FactionTuning.SiteRaidCooldownMinutes"/> between dispatches; a site the commit gate
    /// refused waits out <see cref="FactionTuning.RaidRefusalMemory"/>.</para>
    ///
    /// <para><b>Motive and score.</b> Retaliation (the owner key is a recent attacker) ranks above
    /// everything. Hostile standing scores <c>(0.4 + 0.6 × value) × weakness</c>, Predation
    /// <c>value × weakness × predation</c>, both divided by the node path's distance falloff. Value is
    /// the site's book value over the richest site this faction knows; weakness is
    /// <c>1 / (1 + DefenceDps / ceiling)</c> against the strongest squadron the faction could field.</para>
    /// </summary>
    public static class SiteRaids
    {
        /// <summary>Prefix of a site raid's target in log lines, <c>site:&lt;SiteId&gt;</c>.</summary>
        public const string TargetPrefix = "site:";

        /// <summary>Score Retaliation adds, so a site whose owner attacked us outranks any other.</summary>
        private const double RetaliationRank = 2.0;

        public static bool IgnoresRelation(string tag, FactionTuning t)
        {
            if (tag == null || t == null || t.SiteRaidAnyRelationTags == null) return false;
            for (int i = 0; i < t.SiteRaidAnyRelationTags.Length; i++)
                if (string.Equals(t.SiteRaidAnyRelationTags[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Distance from <paramref name="site"/> of the nearest player answering to its owner
        /// key, km; <see cref="double.MaxValue"/> when none is present.</summary>
        public static double NearestOwnerKm(IList<PlayerPresence> presence, PlayerSite site)
        {
            double best = double.MaxValue;
            if (presence == null || site == null || site.OwnerKey == null) return best;
            Vec3 at = site.PositionKm;
            for (int i = 0; i < presence.Count; i++)
            {
                if (presence[i].OwnerKey != site.OwnerKey) continue;
                double d = presence[i].PositionKm.DistanceTo(at);
                if (d < best) best = d;
            }
            return best;
        }

        public static bool OwnerNear(IList<PlayerPresence> presence, PlayerSite site, FactionTuning t, out double km)
        {
            km = NearestOwnerKm(presence, site);
            return t != null && t.ObservationRadiusKm > 0 && km <= t.ObservationRadiusKm;
        }

        /// <summary>The owner key and grid a site id names (<c>&lt;ownerKey&gt;:&lt;gridEntityId&gt;</c>),
        /// for a site already forgotten.</summary>
        public static bool ParseSiteId(string siteId, out string ownerKey, out long gridEntityId)
        {
            ownerKey = null;
            gridEntityId = 0;
            int colon = siteId != null ? siteId.LastIndexOf(':') : -1;
            if (colon <= 0) return false;
            ownerKey = siteId.Substring(0, colon);
            long.TryParse(siteId.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out gridEntityId);
            return true;
        }

        /// <summary>The site's most valuable grid, the one a notice names the base by.</summary>
        public static long HeadGrid(PlayerSite site)
        {
            long best = 0, bestValue = long.MinValue;
            if (site == null) return 0;
            for (int i = 0; i < site.Grids.Count; i++)
                if (site.Grids[i].Value > bestValue) { bestValue = site.Grids[i].Value; best = site.Grids[i].GridEntityId; }
            return best;
        }

        public static PlayerSite FindSite(FactionState st, string siteId)
        {
            if (st == null || siteId == null) return null;
            for (int i = 0; i < st.PlayerSites.Count; i++)
                if (st.PlayerSites[i].SiteId == siteId) return st.PlayerSites[i];
            return null;
        }

        /// <summary>A site raid of this faction is still pending against the site.</summary>
        public static bool InFlight(FactionState st, string siteId)
        {
            if (st == null || siteId == null) return false;
            for (int i = 0; i < st.PendingFleets.Count; i++)
                if (!st.PendingFleets[i].Resolved && st.PendingFleets[i].TargetSiteId == siteId) return true;
            return false;
        }

        /// <summary>Predation from <see cref="Traits.Aggression"/>: 0 at or below
        /// <see cref="FactionTuning.RaidPredationAggressionFloor"/>, 1 at full aggression. The brain's
        /// node-raid rule.</summary>
        public static double Predation(double aggression, FactionTuning t)
        {
            return MathUtil.Clamp01((aggression - t.RaidPredationAggressionFloor)
                                    / Math.Max(0.0001, 1.0 - t.RaidPredationAggressionFloor));
        }

        /// <summary>Why <paramref name="site"/> is not a target for <paramref name="st"/> right now, or
        /// null when it is. The gates in the class summary, in order; the motive is decided after.</summary>
        public static string Refusal(FactionState st, PlayerSite site, IList<PlayerPresence> presence,
                                     FactionTuning t, DateTime nowUtc, out double ownerKm)
        {
            return Refusal(st, site, presence, t, nowUtc, null, out ownerKm);
        }

        /// <summary><see cref="Refusal(FactionState, PlayerSite, IList{PlayerPresence}, FactionTuning, DateTime, out double)"/>
        /// with the owner gap: <paramref name="ownerLastRaid"/> is <see cref="OwnerLastRaids"/>, the
        /// latest raid any faction launched at each owner, and a site whose owner was raided inside
        /// <see cref="FactionTuning.SiteRaidOwnerGapMinutes"/> is refused <c>owner_gap</c>.</summary>
        public static string Refusal(FactionState st, PlayerSite site, IList<PlayerPresence> presence,
                                     FactionTuning t, DateTime nowUtc, IDictionary<string, DateTime> ownerLastRaid,
                                     out double ownerKm)
        {
            ownerKm = double.MaxValue;
            if (site == null || site.Grids.Count == 0) return "no_site";
            if (site.SafeZoned) return "safe_zone";
            // Operator, 2026-11-30 (FAC-562): a base with no guns, or worth less than the floor, is
            // never raided, whatever the motive.
            if (site.DefenceDps <= 0) return "unarmed";
            if (site.Value < t.SiteRaidMinValue) return "low_value";
            if (!site.Hostile && !IgnoresRelation(st.Tag, t)) return "not_enemies";
            if (InFlight(st, site.SiteId)) return "in_flight";
            if (site.LastRaidUtc.HasValue && t.SiteRaidCooldownMinutes > 0
                && (nowUtc - site.LastRaidUtc.Value).TotalMinutes < t.SiteRaidCooldownMinutes) return "cooldown";
            if (!site.LastRaidUtc.HasValue && t.SiteRaidGraceMinutes > 0
                && (nowUtc - site.FirstSensedUtc).TotalMinutes < t.SiteRaidGraceMinutes) return "grace";
            DateTime ownerLast;
            if (ownerLastRaid != null && t.SiteRaidOwnerGapMinutes > 0 && site.OwnerKey != null
                && ownerLastRaid.TryGetValue(site.OwnerKey, out ownerLast)
                && (nowUtc - ownerLast).TotalMinutes < t.SiteRaidOwnerGapMinutes) return "owner_gap";
            if (site.RaidRefusedUtc.HasValue && nowUtc - site.RaidRefusedUtc.Value < t.RaidRefusalMemory) return "refused_recently";
            if (!OwnerNear(presence, site, t, out ownerKm)) return "owner_absent";
            return null;
        }

        /// <summary>The site <paramref name="st"/> raids now, if any. <paramref name="recentAttackers"/>
        /// is <see cref="FightLedger.RecentAttackers"/> over the war-fatigue window; <paramref name="origins"/>
        /// the nodes a raid could launch from; <paramref name="ceilingDps"/> the strongest squadron the
        /// faction could field (0 when unknown, which reads every site as fully weak).</summary>
        public static bool TryPick(FactionState st, double aggression, ICollection<string> recentAttackers,
                                   IList<PlayerPresence> presence, IList<SpatialNode> origins, double ceilingDps,
                                   FactionTuning t, DateTime nowUtc, out SiteRaidPick pick)
        {
            return TryPick(st, aggression, recentAttackers, presence, origins, ceilingDps, t, nowUtc, null, out pick);
        }

        /// <summary>The latest raid any faction launched or mustered at each owner, by owner key: the
        /// newest <see cref="PlayerSite.LastRaidUtc"/> across every faction's memory of that owner's
        /// sites. Persisted per site, so the gap survives a restart.</summary>
        public static Dictionary<string, DateTime> OwnerLastRaids(IList<FactionState> states)
        {
            var last = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            if (states == null) return last;
            for (int s = 0; s < states.Count; s++)
            {
                FactionState st = states[s];
                if (st == null) continue;
                for (int i = 0; i < st.PlayerSites.Count; i++)
                {
                    PlayerSite site = st.PlayerSites[i];
                    if (site == null || site.OwnerKey == null || !site.LastRaidUtc.HasValue) continue;
                    DateTime seen;
                    if (!last.TryGetValue(site.OwnerKey, out seen) || site.LastRaidUtc.Value > seen)
                        last[site.OwnerKey] = site.LastRaidUtc.Value;
                }
            }
            return last;
        }

        /// <summary>The shortest flight to <paramref name="site"/> from any of <paramref name="origins"/>,
        /// minutes, on the straight-leg schedule; 0 when there is no origin. A raid's real leg is never
        /// shorter, so a muster sized from this gives at least the warning it promises.</summary>
        public static double ShortestFlightMinutes(IList<SpatialNode> origins, PlayerSite site, FactionTuning t)
        {
            if (origins == null || origins.Count == 0 || site == null || t == null) return 0;
            double best = double.MaxValue;
            Vec3 at = site.PositionKm;
            for (int o = 0; o < origins.Count; o++)
                best = Math.Min(best, t.TransitTimeMins(origins[o].Position.DistanceTo(at)));
            return best == double.MaxValue ? 0 : Math.Max(0, best);
        }

        public static bool TryPick(FactionState st, double aggression, ICollection<string> recentAttackers,
                                   IList<PlayerPresence> presence, IList<SpatialNode> origins, double ceilingDps,
                                   FactionTuning t, DateTime nowUtc, IDictionary<string, DateTime> ownerLastRaid,
                                   out SiteRaidPick pick)
        {
            pick = default(SiteRaidPick);
            if (st == null || t == null || st.IsPlayerFaction || st.PlayerSites.Count == 0) return false;

            double predation = Predation(aggression, t);
            long richest = 0;
            for (int i = 0; i < st.PlayerSites.Count; i++)
                if (st.PlayerSites[i].Value > richest) richest = st.PlayerSites[i].Value;

            bool found = false;
            for (int i = 0; i < st.PlayerSites.Count; i++)
            {
                PlayerSite site = st.PlayerSites[i];
                double ownerKm;
                if (Refusal(st, site, presence, t, nowUtc, ownerLastRaid, out ownerKm) != null) continue;

                double value = richest > 0 ? (double)site.Value / richest : 0.0;
                double weakness = ceilingDps > 0 ? 1.0 / (1.0 + site.DefenceDps / ceilingDps) : 1.0;
                SiteRaidMotive motive;
                double score;
                if (recentAttackers != null && recentAttackers.Contains(site.OwnerKey))
                {
                    motive = SiteRaidMotive.Retaliation;
                    score = RetaliationRank + weakness;
                }
                else if (site.Hostile)
                {
                    motive = SiteRaidMotive.Hostile;
                    score = (0.4 + 0.6 * value) * weakness;
                }
                else if (predation > 0)
                {
                    motive = SiteRaidMotive.Predation;
                    score = value * weakness * predation;
                }
                else continue;

                if (origins != null && origins.Count > 0 && t.RaidDistanceHalfValueKm > 0)
                {
                    double nearestKm = double.MaxValue;
                    Vec3 at = site.PositionKm;
                    for (int o = 0; o < origins.Count; o++)
                        nearestKm = Math.Min(nearestKm, origins[o].Position.DistanceTo(at));
                    score /= 1.0 + nearestKm / t.RaidDistanceHalfValueKm;
                }
                if (score <= 0) continue;

                if (found && (score < pick.Score
                              || (score == pick.Score && string.CompareOrdinal(site.SiteId, pick.Site.SiteId) > 0)))
                    continue;
                pick = new SiteRaidPick
                {
                    Site = site,
                    Motive = motive,
                    Score = score,
                    WantedDps = site.DefenceDps * Math.Max(1.0, t.RaidOverwhelmMargin),
                    OwnerKm = ownerKm,
                    DeclaresWar = !site.Hostile,
                };
                found = true;
            }
            return found;
        }

        /// <summary>The sentence a site's owner reads for <paramref name="n"/>. <paramref name="baseName"/>
        /// is the head grid's name, or null when the host cannot read it.</summary>
        public static string NoticeText(SiteRaidNotice n, string baseName, DateTime nowUtc)
        {
            string tag = "[" + (n.FactionTag ?? "?") + "]";
            string where = string.IsNullOrEmpty(baseName) ? "your base" : "your base " + baseName;
            if (n.Kind == SiteRaidNoticeKind.BrokeOff)
                return "The " + tag + " raiders bound for " + where + " have turned back.";

            int minutes = (int)Math.Ceiling((n.EtaUtc - nowUtc).TotalMinutes);
            string why;
            switch (n.Motive)
            {
                case SiteRaidMotive.Retaliation: why = "They are answering your attack on them."; break;
                case SiteRaidMotive.Hostile:     why = "You are at war with them."; break;
                default:                         why = "They are after what it holds."; break;
            }
            if (n.Kind == SiteRaidNoticeKind.Mustering)
                return tag + " raiders are gathering to strike " + where + ". They will be there in about "
                       + Math.Max(1, minutes) + " minutes. " + why;
            string eta = minutes <= 1 ? "less than a minute out" : "about " + minutes + " minutes out";
            string war = n.DeclaredWar ? tag + " has declared war on you. " : "";
            return war + tag + " raiders are on their way to " + where + ", " + eta + ". " + why;
        }

        /// <summary><c>factions sites</c>' raid column for one site: what a raid on it would be now.</summary>
        public static string DescribeGate(FactionState st, PlayerSite site, IList<PlayerPresence> presence,
                                          FactionTuning t, DateTime nowUtc)
        {
            return DescribeGate(st, site, presence, t, nowUtc, null);
        }

        public static string DescribeGate(FactionState st, PlayerSite site, IList<PlayerPresence> presence,
                                          FactionTuning t, DateTime nowUtc, IDictionary<string, DateTime> ownerLastRaid)
        {
            var inv = CultureInfo.InvariantCulture;
            double ownerKm;
            string refusal = Refusal(st, site, presence, t, nowUtc, ownerLastRaid, out ownerKm);
            return " hostile=" + (site.Hostile ? "yes" : "no")
                   + " safeZone=" + (site.SafeZoned ? "yes" : "no")
                   + " ownerKm=" + (ownerKm == double.MaxValue ? "-" : ownerKm.ToString("0.#", inv))
                   + " raid=" + (refusal ?? "eligible")
                   + " wantDps=" + (site.DefenceDps * Math.Max(1.0, t.RaidOverwhelmMargin)).ToString("0", inv);
        }
    }
}
