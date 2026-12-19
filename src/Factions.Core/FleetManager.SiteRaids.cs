using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Factions.Core
{
    /// <summary>Raids on player sites (docs/player-base-raids.md §3–§4): the dispatch and the
    /// owner-near break-off. <see cref="SiteRaids"/> decides which site; this pays for it, assembles the
    /// squadron, and turns it home when the owner leaves.</summary>
    public sealed partial class FleetManager
    {
        /// <summary>Break-off reason when no owner is within <see cref="FactionTuning.ObservationRadiusKm"/>
        /// of the site any more.</summary>
        public const string OwnerAbsentReason = "owner_absent";

        /// <summary>Break-off reason when the faction no longer remembers the site, or it now sits in
        /// a safe zone.</summary>
        public const string SiteGoneReason = "site_gone";

        /// <summary>Last site-raid decision per faction tag, so one faction weighs its sites once per
        /// <see cref="FactionTuning.OffensiveTempo"/> rather than every tick. Not persisted.</summary>
        private readonly Dictionary<string, DateTime> _siteRaidTempo = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        /// <summary>A site raid gathering at its origin before it leaves, so the owner gets
        /// <see cref="FactionTuning.SiteRaidMinWarningMinutes"/> of warning. One per faction; the
        /// faction weighs nothing else while it musters. Not persisted: a restart drops it, and the
        /// site's cooldown, stamped when the muster began, still holds.</summary>
        private struct SiteRaidMuster
        {
            public SiteRaidPick Pick;
            public string SiteId;
            public DateTime LaunchUtc;
            public DateTime EtaUtc;
        }

        private readonly Dictionary<string, SiteRaidMuster> _siteRaidMusters = new Dictionary<string, SiteRaidMuster>(StringComparer.Ordinal);

        private void ManageSiteRaids(FactionState st, IList<FactionState> states, WorldModel world,
                                     FactionTuning tuning, List<string> log)
        {
            if (st == null || st.IsPlayerFaction) return;
            BreakOffSiteRaids(st, world, tuning, log);
            DateTime now = world.UtcNow;

            SiteRaidMuster muster;
            if (_siteRaidMusters.TryGetValue(st.Tag, out muster))
            {
                string drop = MusterDropReason(st, muster, world, tuning);
                if (drop == null && now < muster.LaunchUtc) return;
                _siteRaidMusters.Remove(st.Tag);
                if (drop == null && !CanAffordSiteRaid(st, world, tuning, now)) drop = "budget";
                if (drop == null)
                {
                    PlayerSite msite = SiteRaids.FindSite(st, muster.SiteId);
                    SiteRaidPick launch = muster.Pick;
                    double km;
                    SiteRaids.OwnerNear(world.PlayersPresent, msite, tuning, out km);
                    launch.Site = msite;
                    launch.WantedDps = msite.DefenceDps * Math.Max(1.0, tuning.RaidOverwhelmMargin);
                    launch.OwnerKm = km;
                    launch.DeclaresWar = !msite.Hostile;
                    if (DispatchSitePick(st, states, world, tuning, launch, log)) return;
                    drop = "not_sent";
                }
                DropMuster(st, muster, drop, world, log);
                return;
            }

            if (!FeatureSwitch.IsOn(FeatureSwitch.SiteRaids)) return;
            if (st.PlayerSites.Count == 0) return;

            DateTime last;
            if (_siteRaidTempo.TryGetValue(st.Tag, out last) && now - last < tuning.OffensiveTempo) return;
            _siteRaidTempo[st.Tag] = now;

            Personality personality = EffectivePersonality.Resolve(st.PersonalityId, st.Tag, world.Modifiers);
            double aggression = personality != null ? personality.Traits.Aggression : 0.0;
            double windowSeconds = Math.Max(0.0, tuning.WarFatigueActWindowSeconds);
            double clockSeconds = now.Ticks / (double)TimeSpan.TicksPerSecond;
            HashSet<string> attackers = FightLedger.RecentAttackers(st, now.AddSeconds(-Math.Min(windowSeconds, clockSeconds)));
            List<SpatialNode> origins = world.SuitableShipOrigins(st.Tag, ActionKind.Raid).ToList();
            AddRaidRosterOrigins(st, origins, world, tuning);
            if (origins.Count == 0) return;
            double ceilingDps = RaidReach.CeilingDps(world.Graph.OwnedBy(st.Tag), world.PrefabCatalogue, tuning);

            SiteRaidPick pick;
            if (!SiteRaids.TryPick(st, aggression, attackers, world.PlayersPresent, origins, ceilingDps,
                                   tuning, now, SiteRaids.OwnerLastRaids(states), out pick))
                return;
            if (!CanAffordSiteRaid(st, world, tuning, now)) return;

            // A flight shorter than the warning the owner is owed musters first, for the difference.
            double flight = SiteRaids.ShortestFlightMinutes(origins, pick.Site, tuning);
            double lead = tuning.SiteRaidMinWarningMinutes - flight;
            if (lead > 0)
            {
                PlayerSite site = pick.Site;
                var m = new SiteRaidMuster
                {
                    Pick = pick, SiteId = site.SiteId,
                    LaunchUtc = now.AddMinutes(lead), EtaUtc = now.AddMinutes(tuning.SiteRaidMinWarningMinutes),
                };
                _siteRaidMusters[st.Tag] = m;
                site.LastRaidUtc = now;
                world.PendingSiteRaidNotices.Add(new SiteRaidNotice
                {
                    Kind = SiteRaidNoticeKind.Mustering, FactionTag = st.Tag, OwnerKey = site.OwnerKey, SiteId = site.SiteId,
                    GridEntityId = SiteRaids.HeadGrid(site), Motive = pick.Motive, EtaUtc = m.EtaUtc,
                });
                var inv = CultureInfo.InvariantCulture;
                log.Add(st.Tag + " RAID_MUSTERING target=" + SiteRaids.TargetPrefix + site.SiteId
                        + " motive=" + pick.Motive
                        + " owner=" + site.OwnerKey
                        + " flightMin=" + flight.ToString("0.0", inv)
                        + " launchUtc=" + m.LaunchUtc.ToUniversalTime().ToString("o", inv)
                        + " etaUtc=" + m.EtaUtc.ToUniversalTime().ToString("o", inv));
                return;
            }
            DispatchSitePick(st, states, world, tuning, pick, log);
        }

        /// <summary>Why a muster must not launch, or null: the switch went off, the site is gone or
        /// safe-zoned, or its owner left. The same conditions that turn a flying raid home.</summary>
        private static string MusterDropReason(FactionState st, SiteRaidMuster muster, WorldModel world, FactionTuning tuning)
        {
            if (!FeatureSwitch.IsOn(FeatureSwitch.SiteRaids)) return "switch_off";
            PlayerSite site = SiteRaids.FindSite(st, muster.SiteId);
            if (site == null || site.SafeZoned) return SiteGoneReason;
            double km;
            if (!SiteRaids.OwnerNear(world.PlayersPresent, site, tuning, out km)) return OwnerAbsentReason;
            return null;
        }

        /// <summary>Ends a muster that will not launch: the owner is told the raiders turned back.</summary>
        private static void DropMuster(FactionState st, SiteRaidMuster muster, string reason, WorldModel world, IList<string> log)
        {
            PlayerSite site = SiteRaids.FindSite(st, muster.SiteId);
            string ownerKey; long head;
            SiteRaids.ParseSiteId(muster.SiteId, out ownerKey, out head);
            world.PendingSiteRaidNotices.Add(new SiteRaidNotice
            {
                Kind = SiteRaidNoticeKind.BrokeOff, FactionTag = st.Tag,
                OwnerKey = site != null ? site.OwnerKey : ownerKey, SiteId = muster.SiteId,
                GridEntityId = site != null ? SiteRaids.HeadGrid(site) : head,
            });
            log.Add(st.Tag + " RAID_MUSTER_DROPPED target=" + SiteRaids.TargetPrefix + muster.SiteId + " reason=" + reason);
        }

        /// <summary>The musters gathering now, one line each, for <c>factions raids</c>.</summary>
        public List<string> DescribeSiteRaidMusters(DateTime nowUtc)
        {
            var lines = new List<string>();
            var inv = CultureInfo.InvariantCulture;
            foreach (KeyValuePair<string, SiteRaidMuster> kv in _siteRaidMusters)
                lines.Add(kv.Key + " mustering -> " + SiteRaids.TargetPrefix + kv.Value.SiteId
                          + " launch in " + Math.Max(0, (kv.Value.LaunchUtc - nowUtc).TotalMinutes).ToString("0.0", inv) + "m");
            return lines;
        }

        /// <summary>Drops the musters <paramref name="key"/> names (an attacking faction's tag, or
        /// <c>all</c>) for the admin cancel: the owner is told, and the site's cooldown restarts now.
        /// Answers how many, appending one line each to <paramref name="reply"/>.</summary>
        public int CancelSiteRaidMusters(IList<FactionState> states, string key, WorldModel world,
                                         IList<string> log, List<string> reply)
        {
            bool all = string.Equals(key, "all", StringComparison.OrdinalIgnoreCase);
            var tags = new List<string>();
            foreach (string tag in _siteRaidMusters.Keys)
                if (all || string.Equals(tag, key, StringComparison.OrdinalIgnoreCase)) tags.Add(tag);
            int n = 0;
            for (int i = 0; i < tags.Count; i++)
            {
                FactionState st = null;
                for (int s = 0; s < states.Count; s++)
                    if (states[s] != null && states[s].Tag == tags[i]) { st = states[s]; break; }
                SiteRaidMuster m = _siteRaidMusters[tags[i]];
                _siteRaidMusters.Remove(tags[i]);
                if (st == null) continue;
                PlayerSite site = SiteRaids.FindSite(st, m.SiteId);
                if (site != null) site.LastRaidUtc = world.UtcNow;
                DropMuster(st, m, RaidCancel.Reason, world, log);
                reply.Add(st.Tag + " mustering -> " + SiteRaids.TargetPrefix + m.SiteId);
                n++;
            }
            return n;
        }

        private bool CanAffordSiteRaid(FactionState st, WorldModel world, FactionTuning tuning, DateTime now)
        {
            long cost = tuning.RaidCost;
            long treasury = world.GetTreasury(st.Tag);
            if (treasury < cost) return false;
            long surplus = tuning.RaidWealthFractionPerWindow > 0
                ? Economy.SpendableTreasurySurplus(treasury, world.GetNetFlow(st.Tag), tuning)
                : 0;
            return _offensiveBudget.CanSpend(st.Tag, now, st.CentralBankRecentIncome, cost,
                                             tuning.RaidMaxIncomeFractionPerWindow, tuning.RaidBudgetFloor,
                                             tuning.SpendBudgetWindowSeconds, surplus, tuning.RaidWealthFractionPerWindow);
        }

        /// <summary>Dispatches <paramref name="pick"/>: the squadron, the spend, the launch notice and
        /// any war declaration. Answers whether a fleet left.</summary>
        private bool DispatchSitePick(FactionState st, IList<FactionState> states, WorldModel world,
                                      FactionTuning tuning, SiteRaidPick pick, List<string> log)
        {
            DateTime now = world.UtcNow;
            PlayerSite site = pick.Site;
            long cost = tuning.RaidCost;

            var intent = new FactionIntent
            {
                Kind = ActionKind.Raid,
                TargetSiteId = site.SiteId,
                TargetPosKm = site.PositionKm,
                Cost = cost,
            };
            double wanted = pick.WantedDps;
            bool refused = false;
            double refusedHave = 0;
            string refusedOrigin = null;
            PendingFleetAction fleet;
            bool sent = OffensiveDispatch.Dispatch(st, intent, world, tuning,
                immediate: false, prefabCatalogue: world.PrefabCatalogue,
                itemVolumes: null, itemMasses: null,
                blockedReports: _offensiveBlockedReports,
                log: line => log.Add(line), eventWriter: null,
                fleet: out fleet, objectiveId: null,
                // Sized to the site's guns and no more (FAC-562); an unarmed site is refused before
                // it gets here.
                targetDps: Math.Max(1.0, wanted), sizeToTarget: true,
                roster: RosterDispatch.ForRaid(st, tuning, null), poolRoster: true,
                commit: candidate =>
                {
                    double have = ShipPool.TotalDps(candidate.WeaponBands);
                    if (have >= wanted) return true;
                    refused = true;
                    refusedHave = have;
                    refusedOrigin = candidate.OriginNodeId;
                    return false;
                });

            var inv = CultureInfo.InvariantCulture;
            if (!sent)
            {
                if (!refused) return false;   // no eligible stock: Dispatch wrote FLEET_BLOCKED; nothing decided
                site.RaidRefusedUtc = now;
                string shortTokens = "";
                if (RaidShortfall.Tracks(st, tuning))
                {
                    shortTokens = RaidShortfall.Tokens(st, wanted, wanted, refusedHave);
                    RaidShortfall.Record(st, RaidShortfall.SitePrefix + site.SiteId, site.OwnerKey, wanted, refusedHave, now, tuning);
                }
                log.Add(st.Tag + " RAID_REFUSED target=" + SiteRaids.TargetPrefix + site.SiteId
                        + " motive=" + pick.Motive
                        + " owner=" + site.OwnerKey
                        + " origin=" + (refusedOrigin ?? "unknown")
                        + " haveDps=" + refusedHave.ToString("0", inv)
                        + " wantDps=" + wanted.ToString("0", inv)
                        + " siteDps=" + site.DefenceDps.ToString("0", inv)
                        + shortTokens);
                return false;
            }
            RaidShortfall.Clear(st, RaidShortfall.SitePrefix + site.SiteId);

            // Dispatch appended the fleet; it carries the site's strength as dispatched, for the outcome.
            for (int i = st.PendingFleets.Count - 1; i >= 0; i--)
                if (st.PendingFleets[i].FleetId == fleet.FleetId && st.PendingFleets[i].TargetSiteId == site.SiteId)
                {
                    PendingFleetAction pf = st.PendingFleets[i];
                    pf.TargetSiteDps = site.DefenceDps;
                    st.PendingFleets[i] = pf;
                    break;
                }
            world.Spend(st.Tag, cost, MoneyCause.Offensive);
            _offensiveBudget.Record(st.Tag, now, cost, tuning.SpendBudgetWindowSeconds);
            site.LastRaidUtc = now;
            world.PendingSiteRaidNotices.Add(new SiteRaidNotice
            {
                Kind = SiteRaidNoticeKind.Launched, FactionTag = st.Tag, OwnerKey = site.OwnerKey, SiteId = site.SiteId,
                GridEntityId = SiteRaids.HeadGrid(site), Motive = pick.Motive, EtaUtc = fleet.EstimatedArrivalUtc,
                DeclaredWar = pick.DeclaresWar,
            });
            string warOn = null;
            if (pick.DeclaresWar)
            {
                FactionState registered = RegisteredPlayerFaction(states, site.OwnerKey);
                if (registered != null)
                {
                    // Its members' SE field follows this standing (MemberReputationSync), so a write to
                    // the field alone would be projected back over on the next pass.
                    Diplomacy.DeclareWar(st, registered.Tag, tuning, now);
                    warOn = "standing";
                }
                else
                {
                    world.PendingWarDeclarations.Add(new WarDeclaration { FactionTag = st.Tag, OwnerKey = site.OwnerKey });
                    warOn = "reputation";
                }
            }
            log.Add(st.Tag + " RAID_DISPATCHED target=" + SiteRaids.TargetPrefix + site.SiteId
                    + " motive=" + pick.Motive
                    + " owner=" + site.OwnerKey
                    + " fleetId=" + (fleet.FleetId ?? "unknown")
                    + " origin=" + (fleet.OriginNodeId ?? "unknown")
                    + " hulls=" + (fleet.Squadron != null && fleet.Squadron.Count > 0 ? fleet.Squadron.Count : fleet.ConvoySize)
                    + " gotDps=" + ShipPool.TotalDps(fleet.WeaponBands).ToString("0", inv)
                    + " wantDps=" + wanted.ToString("0", inv)
                    + " siteDps=" + site.DefenceDps.ToString("0", inv)
                    + " ownerKm=" + pick.OwnerKm.ToString("0.#", inv)
                    + (warOn != null ? " declaresWar=" + warOn : "")
                    + " etaUtc=" + fleet.EstimatedArrivalUtc.ToUniversalTime().ToString("o", inv));
            return true;
        }

        /// <summary>The registered player faction an <c>f&lt;id&gt;</c> owner key names, or null.</summary>
        private static FactionState RegisteredPlayerFaction(IList<FactionState> states, string ownerKey)
        {
            long id;
            if (states == null || ownerKey == null || ownerKey.Length < 2 || ownerKey[0] != 'f'
                || !long.TryParse(ownerKey.Substring(1), System.Globalization.NumberStyles.Integer,
                                  System.Globalization.CultureInfo.InvariantCulture, out id) || id == 0) return null;
            for (int i = 0; i < states.Count; i++)
                if (states[i] != null && states[i].IsPlayerFaction && states[i].FactionId == id) return states[i];
            return null;
        }

        /// <summary>Decision 1 on every leg: a site raid whose owner has left the site, or whose site
        /// is forgotten or now safe-zoned, turns home. Runs whether or not the switch is on, so turning
        /// it off mid-raid still ends the raids already flying by the same rule.</summary>
        private static void BreakOffSiteRaids(FactionState st, WorldModel world, FactionTuning tuning, List<string> log)
        {
            for (int i = 0; i < st.PendingFleets.Count; i++)
            {
                PendingFleetAction f = st.PendingFleets[i];
                if (f.TargetSiteId == null || f.Resolved || f.RetreatReason != null) continue;
                if (!SiteRaidOutbound(f)) continue;

                PlayerSite site = SiteRaids.FindSite(st, f.TargetSiteId);
                double ownerKm = double.MaxValue;
                string reason = null;
                if (site == null || site.SafeZoned) reason = SiteGoneReason;
                else if (!SiteRaids.OwnerNear(world.PlayersPresent, site, tuning, out ownerKm)) reason = OwnerAbsentReason;
                if (reason == null) continue;

                bool engaging = f.CurrentStopKind == FleetStopKind.Engage;
                if (!PendingFleetResolver.BreakOffSiteRaid(st, i, world, tuning, reason, log)) continue;
                string ownerKey; long head;
                SiteRaids.ParseSiteId(f.TargetSiteId, out ownerKey, out head);
                world.PendingSiteRaidNotices.Add(new SiteRaidNotice
                {
                    Kind = SiteRaidNoticeKind.BrokeOff, FactionTag = st.Tag,
                    OwnerKey = site != null ? site.OwnerKey : ownerKey, SiteId = f.TargetSiteId,
                    GridEntityId = site != null ? SiteRaids.HeadGrid(site) : head,
                });
                log.Add(st.Tag + " RAID_BROKE_OFF " + f.LogId
                        + " target=" + SiteRaids.TargetPrefix + f.TargetSiteId
                        + " reason=" + reason
                        + " leg=" + (engaging ? "engage" : "outbound")
                        + " ownerKm=" + (ownerKm == double.MaxValue ? "-" : ownerKm.ToString("0.#", CultureInfo.InvariantCulture)));
            }
        }

        /// <summary>Still on its way to the site or holding at it: the legs a break-off can end.</summary>
        private static bool SiteRaidOutbound(PendingFleetAction f)
        {
            if (f.CurrentStopKind == FleetStopKind.Engage) return true;
            if (f.RemainingStops == null) return false;
            for (int i = 0; i < f.RemainingStops.Count; i++)
                if (f.RemainingStops[i].Kind == FleetStopKind.Engage) return true;
            return false;
        }
    }
}
