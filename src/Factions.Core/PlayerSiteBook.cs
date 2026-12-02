using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One static player grid a faction has sensed, as remembered in a
    /// <see cref="PlayerSite"/>.</summary>
    public sealed class SiteGrid
    {
        public long GridEntityId;
        public Vec3 PositionKm;
        public double Dps;
        public long Value;
        public DateTime LastSensedUtc;
        /// <summary>Inside an enabled safe zone when last sensed.</summary>
        public bool SafeZoned;
    }

    /// <summary>
    /// A cluster of static player grids under one owner, as one faction knows it
    /// (docs/player-base-raids.md §1).
    ///
    /// <para>Each grid is remembered on its own clock. A site whose grids a sensor sees only in part
    /// keeps the rest for <see cref="FactionTuning.PlayerSiteMemoryHours"/>, so a base does not
    /// shrink and regrow with the angle of a passing fleet. <see cref="DefenceDps"/> and
    /// <see cref="Value"/> are what was last sensed: a base that adds turrets unseen is
    /// under-estimated until it is seen again.</para>
    /// </summary>
    public sealed class PlayerSite
    {
        /// <summary>Owner key and the entity id of the grid the site was first sensed by. Kept when
        /// that grid is lost and when another site merges into this one.</summary>
        public string SiteId;
        public string OwnerKey;
        public DateTime FirstSensedUtc;
        public DateTime LastSensedUtc;
        public readonly List<SiteGrid> Grids = new List<SiteGrid>();

        /// <summary>The owner was Enemies of this faction at the last sensing pass that saw the site.
        /// An owner-level relation, so the most recent contact decides it.</summary>
        public bool Hostile;

        /// <summary>When this faction last dispatched a raid on the site; null when never.</summary>
        public DateTime? LastRaidUtc;

        /// <summary>When the commit gate last refused a raid on the site; null when never. A refused
        /// site is not retried inside <see cref="FactionTuning.RaidRefusalMemory"/>.</summary>
        public DateTime? RaidRefusedUtc;

        /// <summary>Any remembered grid sits in a safe zone. A safe-zoned site is never raided
        /// (operator, 2026-11-29).</summary>
        public bool SafeZoned
        {
            get { for (int i = 0; i < Grids.Count; i++) if (Grids[i].SafeZoned) return true; return false; }
        }

        public double DefenceDps
        {
            get { double d = 0; for (int i = 0; i < Grids.Count; i++) d += Grids[i].Dps; return d; }
        }

        public long Value
        {
            get { long v = 0; for (int i = 0; i < Grids.Count; i++) v += Grids[i].Value; return v; }
        }

        /// <summary>Centroid of the remembered grids; the origin when there are none.</summary>
        public Vec3 PositionKm
        {
            get
            {
                if (Grids.Count == 0) return new Vec3(0, 0, 0);
                double x = 0, y = 0, z = 0;
                for (int i = 0; i < Grids.Count; i++)
                {
                    x += Grids[i].PositionKm.X; y += Grids[i].PositionKm.Y; z += Grids[i].PositionKm.Z;
                }
                return new Vec3(x / Grids.Count, y / Grids.Count, z / Grids.Count);
            }
        }

        internal SiteGrid FindGrid(long gridEntityId)
        {
            for (int i = 0; i < Grids.Count; i++)
                if (Grids[i].GridEntityId == gridEntityId) return Grids[i];
            return null;
        }

        internal bool IsWithin(Vec3 posKm, double radiusKm)
        {
            double r2 = radiusKm * radiusKm;
            for (int i = 0; i < Grids.Count; i++)
                if (Sensing.DistanceSquared(Grids[i].PositionKm, posKm) <= r2) return true;
            return false;
        }
    }

    /// <summary>What one <see cref="PlayerSiteBook.Observe"/> changed: the sites first sensed, and the
    /// sites dropped with why.</summary>
    public sealed class PlayerSiteChanges
    {
        public readonly List<PlayerSite> Sensed = new List<PlayerSite>();
        public readonly List<KeyValuePair<PlayerSite, string>> Lost = new List<KeyValuePair<PlayerSite, string>>();

        public void Clear() { Sensed.Clear(); Lost.Clear(); }
    }

    /// <summary>Folds a faction's sensed player contacts into its <see cref="FactionState.PlayerSites"/>.
    /// Nothing decides on the records yet.</summary>
    public static class PlayerSiteBook
    {
        public const string LostMemory = "memory";
        public const string LostMerged = "merged";
        public const string LostCap = "cap";

        /// <summary><c>f&lt;factionId&gt;</c> for an owner in an SE faction, <c>i&lt;identityId&gt;</c> for
        /// one in none; null with neither.</summary>
        public static string OwnerKeyOf(long ownerFactionId, long identityId)
        {
            if (ownerFactionId != 0) return "f" + ownerFactionId;
            if (identityId != 0) return "i" + identityId;
            return null;
        }

        /// <summary>Updates <paramref name="sites"/> from this sweep's <paramref name="sensed"/>
        /// contacts, then expires, merges and caps. Only static contacts with an owner are sited.
        /// <paramref name="changes"/> may be null.</summary>
        public static void Observe(List<PlayerSite> sites, IList<PlayerContact> sensed, FactionTuning tuning,
                                   DateTime nowUtc, PlayerSiteChanges changes)
        {
            if (sites == null || tuning == null) return;
            double radiusKm = Math.Max(0, tuning.PlayerSiteClusterRadiusM) / 1000.0;

            if (sensed != null)
                for (int i = 0; i < sensed.Count; i++)
                {
                    PlayerContact c = sensed[i];
                    if (!c.IsStatic || c.GridEntityId == 0) continue;
                    string owner = c.OwnerKey;
                    if (owner == null) continue;
                    Place(sites, c, owner, radiusKm, nowUtc, changes);
                }

            Expire(sites, tuning, nowUtc, changes);
            Merge(sites, radiusKm, changes);
            Cap(sites, tuning, changes);
        }

        private static void Place(List<PlayerSite> sites, PlayerContact c, string owner, double radiusKm,
                                  DateTime nowUtc, PlayerSiteChanges changes)
        {
            PlayerSite home = null;
            SiteGrid grid = null;
            for (int s = 0; s < sites.Count && grid == null; s++)
            {
                grid = sites[s].FindGrid(c.GridEntityId);
                if (grid != null) home = sites[s];
            }

            // A grid that changed owner leaves its old site and is placed afresh.
            if (home != null && home.OwnerKey != owner)
            {
                home.Grids.Remove(grid);
                home = null;
                grid = null;
            }

            if (home == null)
                for (int s = 0; s < sites.Count; s++)
                    if (sites[s].OwnerKey == owner && sites[s].IsWithin(c.PositionKm, radiusKm))
                    {
                        home = sites[s];
                        break;
                    }

            if (home == null)
            {
                home = new PlayerSite
                {
                    SiteId = owner + ":" + c.GridEntityId,
                    OwnerKey = owner,
                    FirstSensedUtc = nowUtc,
                };
                sites.Add(home);
                if (changes != null) changes.Sensed.Add(home);
            }

            if (grid == null)
            {
                grid = new SiteGrid { GridEntityId = c.GridEntityId };
                home.Grids.Add(grid);
            }
            grid.PositionKm = c.PositionKm;
            grid.Dps = c.Dps > 0 ? c.Dps : 0;
            grid.Value = c.Value > 0 ? c.Value : 0;
            grid.LastSensedUtc = nowUtc;
            grid.SafeZoned = c.InSafeZone;
            home.LastSensedUtc = nowUtc;
            home.Hostile = c.Hostile;
        }

        private static void Expire(List<PlayerSite> sites, FactionTuning tuning, DateTime nowUtc,
                                   PlayerSiteChanges changes)
        {
            double memoryHours = tuning.PlayerSiteMemoryHours;
            int gridCap = Math.Max(1, tuning.PlayerSiteGridCap);
            for (int s = sites.Count - 1; s >= 0; s--)
            {
                PlayerSite site = sites[s];
                if (memoryHours > 0)
                    site.Grids.RemoveAll(g => (nowUtc - g.LastSensedUtc).TotalHours > memoryHours);
                if (site.Grids.Count > gridCap)
                {
                    site.Grids.Sort(MostRecentGridFirst);
                    site.Grids.RemoveRange(gridCap, site.Grids.Count - gridCap);
                }
                if (site.Grids.Count > 0) continue;
                sites.RemoveAt(s);
                Drop(changes, site, LostMemory);
            }
        }

        /// <summary>Two sites of one owner whose grids now lie within the cluster radius become one,
        /// kept under the older site's id. A grid placed between two bases bridges them.</summary>
        private static void Merge(List<PlayerSite> sites, double radiusKm, PlayerSiteChanges changes)
        {
            bool merged = true;
            while (merged)
            {
                merged = false;
                for (int a = 0; a < sites.Count && !merged; a++)
                    for (int b = a + 1; b < sites.Count && !merged; b++)
                    {
                        PlayerSite x = sites[a], y = sites[b];
                        if (x.OwnerKey != y.OwnerKey || !Touch(x, y, radiusKm)) continue;
                        PlayerSite keep = Older(x, y) ? x : y;
                        PlayerSite gone = keep == x ? y : x;
                        keep.Grids.AddRange(gone.Grids);
                        if (gone.FirstSensedUtc < keep.FirstSensedUtc) keep.FirstSensedUtc = gone.FirstSensedUtc;
                        if (gone.LastSensedUtc > keep.LastSensedUtc)
                        {
                            keep.LastSensedUtc = gone.LastSensedUtc;
                            keep.Hostile = gone.Hostile;
                        }
                        keep.LastRaidUtc = Later(keep.LastRaidUtc, gone.LastRaidUtc);
                        keep.RaidRefusedUtc = Later(keep.RaidRefusedUtc, gone.RaidRefusedUtc);
                        sites.Remove(gone);
                        Drop(changes, gone, LostMerged);
                        merged = true;
                    }
            }
        }

        private static DateTime? Later(DateTime? a, DateTime? b)
        {
            if (!a.HasValue) return b;
            if (!b.HasValue) return a;
            return a.Value >= b.Value ? a : b;
        }

        /// <summary>Records a dropped site. One first sensed this same sweep was never announced, so
        /// it is withdrawn rather than reported lost.</summary>
        private static void Drop(PlayerSiteChanges changes, PlayerSite site, string reason)
        {
            if (changes == null) return;
            if (changes.Sensed.Remove(site)) return;
            changes.Lost.Add(new KeyValuePair<PlayerSite, string>(site, reason));
        }

        private static bool Touch(PlayerSite x, PlayerSite y, double radiusKm)
        {
            for (int i = 0; i < y.Grids.Count; i++)
                if (x.IsWithin(y.Grids[i].PositionKm, radiusKm)) return true;
            return false;
        }

        private static bool Older(PlayerSite x, PlayerSite y)
        {
            if (x.FirstSensedUtc != y.FirstSensedUtc) return x.FirstSensedUtc < y.FirstSensedUtc;
            return string.CompareOrdinal(x.SiteId, y.SiteId) <= 0;
        }

        private static void Cap(List<PlayerSite> sites, FactionTuning tuning, PlayerSiteChanges changes)
        {
            int cap = Math.Max(0, tuning.PlayerSiteCap);
            if (sites.Count <= cap) return;
            sites.Sort(MostRecentSiteFirst);
            for (int s = sites.Count - 1; s >= cap; s--)
            {
                Drop(changes, sites[s], LostCap);
                sites.RemoveAt(s);
            }
        }

        /// <summary>The <c>factions sites [tag]</c> reply: each faction's remembered sites, most
        /// recently sensed first. <paramref name="tag"/> null or empty lists every faction.</summary>
        public static string Describe(IList<FactionState> states, string tag, DateTime nowUtc)
        {
            return Describe(states, tag, nowUtc, null);
        }

        /// <summary><paramref name="suffix"/>, when given, appends to each site's row (the site raid gate,
        /// <see cref="SiteRaids.DescribeGate"/>).</summary>
        public static string Describe(IList<FactionState> states, string tag, DateTime nowUtc,
                                      Func<FactionState, PlayerSite, string> suffix)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder();
            int factions = 0, total = 0;
            var body = new System.Text.StringBuilder();
            if (states != null)
                foreach (FactionState st in states)
                {
                    if (st == null || st.PlayerSites.Count == 0) continue;
                    if (!string.IsNullOrEmpty(tag) && !string.Equals(st.Tag, tag, StringComparison.OrdinalIgnoreCase)) continue;
                    factions++;
                    var sites = new List<PlayerSite>(st.PlayerSites);
                    sites.Sort(MostRecentSiteFirst);
                    foreach (PlayerSite site in sites)
                    {
                        total++;
                        Vec3 p = site.PositionKm;
                        body.Append("\n  ").Append(st.Tag).Append(' ').Append(site.SiteId)
                            .Append(" owner=").Append(site.OwnerKey)
                            .Append(" grids=").Append(site.Grids.Count)
                            .Append(" dps=").Append(site.DefenceDps.ToString("0", inv))
                            .Append(" value=").Append(site.Value.ToString(inv))
                            .Append(" seenAgoMin=").Append(Math.Max(0, (nowUtc - site.LastSensedUtc).TotalMinutes).ToString("0", inv))
                            .Append(" firstUtc=").Append(site.FirstSensedUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", inv))
                            .Append(" posKm=").Append(p.X.ToString("0.###", inv)).Append(',')
                            .Append(p.Y.ToString("0.###", inv)).Append(',').Append(p.Z.ToString("0.###", inv));
                        if (suffix != null) body.Append(suffix(st, site));
                    }
                }
            sb.Append("sites: factions=").Append(factions).Append(" sites=").Append(total);
            if (!string.IsNullOrEmpty(tag)) sb.Append(" tag=").Append(tag);
            if (total == 0) sb.Append(" (no faction remembers a player site)");
            sb.Append(body);
            return sb.ToString();
        }

        private static int MostRecentGridFirst(SiteGrid a, SiteGrid b)
        {
            int c = b.LastSensedUtc.CompareTo(a.LastSensedUtc);
            return c != 0 ? c : a.GridEntityId.CompareTo(b.GridEntityId);
        }

        private static int MostRecentSiteFirst(PlayerSite a, PlayerSite b)
        {
            int c = b.LastSensedUtc.CompareTo(a.LastSensedUtc);
            return c != 0 ? c : string.CompareOrdinal(a.SiteId, b.SiteId);
        }
    }
}
