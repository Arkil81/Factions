using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>The admin verb <c>factions raids [cancel &lt;fleetId|tag|all&gt;]</c>: lists every attack
    /// in flight (a site raid, or a Raid, Retaliate or Conquer on a node) and turns the chosen ones home
    /// with <see cref="PendingFleetResolver.BreakOffAttack"/>, the same break-off an owner leaving a site
    /// causes. Operator, 2026-11-29, after a site raid on a production base that an admin could not stop.
    ///
    /// <para>A cancelled site raid tells the site's owner it turned back, exactly as an organic break-off
    /// does, and restarts that faction's <see cref="FactionTuning.SiteRaidCooldownMinutes"/> on the site
    /// from now, so the next decision does not relaunch it. The hulls come home and are credited back.</para></summary>
    public static class RaidCancel
    {
        public const string Reason = "admin_cancel";

        /// <summary>An attack still on its way to its target or holding at it: the legs a break-off ends.</summary>
        public static bool IsCancellable(PendingFleetAction f)
        {
            if (f.Kind != ActionKind.Raid && f.Kind != ActionKind.Retaliate && f.Kind != ActionKind.Conquer) return false;
            if (f.Resolved || f.Intercepted || f.RetreatReason != null) return false;
            if (f.CurrentStopKind == FleetStopKind.Engage) return true;
            if (f.RemainingStops == null) return false;
            for (int i = 0; i < f.RemainingStops.Count; i++)
                if (f.RemainingStops[i].Kind == FleetStopKind.Engage) return true;
            return false;
        }

        public static string Describe(IList<FactionState> states, DateTime nowUtc)
        {
            var sb = new StringBuilder();
            int n = 0;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState st = states[si];
                if (st == null) continue;
                for (int fi = 0; fi < st.PendingFleets.Count; fi++)
                {
                    PendingFleetAction f = st.PendingFleets[fi];
                    if (!IsCancellable(f)) continue;
                    n++;
                    sb.Append("\n  ").Append(Line(f, nowUtc));
                }
            }
            return "raids: in flight=" + n + sb
                   + (n > 0 ? "\n  'factions raids cancel <fleetId|tag|all>' turns them home." : "");
        }

        /// <summary>Turns home every attack <paramref name="selector"/> names: a fleet id (with or
        /// without its brackets), an attacking faction's tag, or <c>all</c>. Answers what it did.</summary>
        public static string Cancel(IList<FactionState> states, WorldModel world, FactionTuning tuning,
                                    string selector, IList<string> log)
        {
            if (string.IsNullOrEmpty(selector)) return "Usage: factions raids cancel <fleetId|tag|all>";
            string key = selector.Trim().TrimStart('[').TrimEnd(']');
            bool all = string.Equals(key, "all", StringComparison.OrdinalIgnoreCase);
            DateTime now = world.UtcNow;

            var sb = new StringBuilder();
            int cancelled = 0;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState st = states[si];
                if (st == null) continue;
                for (int fi = 0; fi < st.PendingFleets.Count; fi++)
                {
                    PendingFleetAction f = st.PendingFleets[fi];
                    if (!IsCancellable(f)) continue;
                    bool named = all
                                 || string.Equals(f.FleetId, key, StringComparison.OrdinalIgnoreCase)
                                 || string.Equals(f.ActorTag, key, StringComparison.OrdinalIgnoreCase);
                    if (!named) continue;

                    string line = Line(f, now);
                    bool engaging = f.CurrentStopKind == FleetStopKind.Engage;
                    if (!PendingFleetResolver.BreakOffAttack(st, fi, world, tuning, Reason, log)) continue;
                    cancelled++;
                    sb.Append("\n  ").Append(line);

                    if (f.TargetSiteId != null)
                    {
                        PlayerSite site = SiteRaids.FindSite(st, f.TargetSiteId);
                        string ownerKey; long head;
                        SiteRaids.ParseSiteId(f.TargetSiteId, out ownerKey, out head);
                        if (site != null) site.LastRaidUtc = now;
                        world.PendingSiteRaidNotices.Add(new SiteRaidNotice
                        {
                            Kind = SiteRaidNoticeKind.BrokeOff, FactionTag = st.Tag,
                            OwnerKey = site != null ? site.OwnerKey : ownerKey, SiteId = f.TargetSiteId,
                            GridEntityId = site != null ? SiteRaids.HeadGrid(site) : head,
                        });
                    }
                    log.Add(st.Tag + " RAID_CANCELLED " + f.LogId
                            + " target=" + Target(f)
                            + " leg=" + (engaging ? "engage" : "outbound"));
                }
            }
            if (cancelled == 0)
                return "raids cancel: nothing in flight matches '" + selector + "'. 'factions raids' lists them.";
            return "raids cancel: turned home " + cancelled + sb;
        }

        private static string Target(PendingFleetAction f)
        {
            return f.TargetSiteId != null ? SiteRaids.TargetPrefix + f.TargetSiteId
                                          : (f.TargetNodeId ?? "?") + " (" + (f.TargetTag ?? "?") + ")";
        }

        private static string Line(PendingFleetAction f, DateTime nowUtc)
        {
            bool engaging = f.CurrentStopKind == FleetStopKind.Engage;
            double minutes = (f.EstimatedArrivalUtc - nowUtc).TotalMinutes;
            return f.LogId + " " + f.ActorTag + " " + f.Kind + " -> " + Target(f)
                   + (engaging ? " engaging" : " outbound eta=" + Math.Max(0, minutes).ToString("0.0", CultureInfo.InvariantCulture) + "m");
        }
    }
}
