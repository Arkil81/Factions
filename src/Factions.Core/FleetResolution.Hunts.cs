using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    public static partial class PendingFleetResolver
    {
        /// <summary>Reason a hunt ended without a meeting: the prey is gone (destroyed, docked or done).</summary>
        public const string HuntLostGone = "gone";
        /// <summary>Reason a hunt ended: another fleet holds the prey.</summary>
        public const string HuntLostHeld = "held";
        /// <summary>Reason a hunt ended: the prey left the track the meeting was planned on, and the one
        /// re-plan found no new meeting (or was already spent).</summary>
        public const string HuntLostMoved = "moved";
        /// <summary>Reason a hunt ended: the ambush ran out with the prey not met.</summary>
        public const string HuntLostMissed = "missed";
        /// <summary>The <see cref="PendingFleetAction.RetreatReason"/> of a hunter that was paid off.</summary>
        public const string HuntTollRetreat = "toll";
        /// <summary>The <see cref="PendingFleetAction.RetreatReason"/> of a hunter that robbed its prey.</summary>
        public const string HuntRobbedRetreat = "robbed";

        /// <summary>The <see cref="FightRecord.RegionKey"/> a hunt's fights are filed under.</summary>
        public static string HuntRegionKey(string preyFleetId)
        {
            return "hunt:" + (preyFleetId ?? "");
        }

        /// <summary>Whether <paramref name="raid"/> is the live hunt of <paramref name="prey"/>.</summary>
        private static bool IsHuntOn(PendingFleetAction raid, PendingFleetAction prey)
        {
            return raid.IsHunting && prey.FleetId != null
                   && string.Equals(raid.HuntPreyFleetId, prey.FleetId, StringComparison.Ordinal)
                   && string.Equals(raid.HuntPreyTag, prey.ActorTag, StringComparison.Ordinal);
        }

        /// <summary>
        /// Fleet hunts (FAC-617 slice 4a, docs/fleet-doctrine-plan.md): every live hunt is checked
        /// against its prey once per pass, before mid-transit meetings.
        /// <list type="bullet">
        /// <item>A hunter holding its ambush whose prey's track passes within
        /// <see cref="FactionTuning.HuntCatchKm"/> meets it (<see cref="MeetPrey"/>): the toll first, the
        /// robbery if it is refused.</item>
        /// <item>A prey that has left the planned track, or an ambush that ran out, is re-planned once
        /// from where the hunter is (<see cref="RetargetHunt"/>); otherwise <c>HUNT_LOST</c> and home.</item>
        /// <item>A prey that is gone, or held by another fleet, ends the hunt.</item>
        /// </list>
        /// Abstract only: when either fleet has a grid, the grids decide and nothing here runs. Runs
        /// whatever the switch says, so hunts already flying finish by the same rules after it is
        /// turned off.
        /// </summary>
        private static void ResolveHunts(IList<FactionState> states, WorldModel world, FactionTuning tuning,
            IRandom rng, IList<string> log, IItemPriceCatalogue prices, HashSet<(int si, int fi)> encountered)
        {
            DateTime now = world.UtcNow;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState st = states[si];
                if (st == null) continue;
                for (int fi = 0; fi < st.PendingFleets.Count; fi++)
                {
                    PendingFleetAction h = st.PendingFleets[fi];
                    if (!HuntPolicy.IsLiveHunt(h)) continue;
                    // A player hunt (slice 4b) is tracked by the host's pilot pass through
                    // PlayerHunts.Step, which keeps its hold open. A hold that ran out anyway means
                    // the pass stopped seeing the prey: say so before the hunter flies home.
                    if (PlayerHunts.IsPlayerHunt(h))
                    {
                        if (h.CurrentStopKind == FleetStopKind.Intercept && h.HasArrived(now))
                            PlayerHunts.Expire(st, fi, world, tuning, log);
                        continue;
                    }
                    if (h.MaterialisedEntityId != 0) continue;

                    (int si, int fi) preyRef = FindFleet(states, h.HuntPreyTag, h.HuntPreyFleetId);
                    string lost = null;
                    bool replan = false;
                    if (preyRef.si < 0) lost = HuntLostGone;
                    else
                    {
                        PendingFleetAction prey = states[preyRef.si].PendingFleets[preyRef.fi];
                        if (prey.CurrentStopKind == FleetStopKind.Intercept
                            && string.Equals(prey.InterceptedByFleetId, h.FleetId, StringComparison.Ordinal))
                            continue;   // caught: the window decides it
                        if (prey.MaterialisedEntityId != 0) continue;
                        if (prey.Intercepted || prey.Resolved) lost = HuntLostGone;
                        else if (prey.CurrentStopKind == FleetStopKind.Intercept) lost = HuntLostHeld;
                        else if (h.CurrentStopKind == FleetStopKind.Intercept)
                        {
                            Vec3 at;
                            if (HuntPlanner.Caught(h, prey, now, tuning, out at)
                                && (encountered == null || !encountered.Contains(preyRef)))
                            {
                                MeetPrey((si, fi), preyRef, at, states, world, tuning, rng, log, prices, encountered);
                                continue;
                            }
                            if (h.HasArrived(now)) { lost = HuntLostMissed; replan = true; }
                            else if (!HuntPlanner.StillOnTrack(h.TargetPosKm, prey, now, tuning))
                            { lost = HuntLostMoved; replan = true; }
                        }
                        else
                        {
                            Vec3 meet;
                            if (!HuntPlanner.TryMeetPoint(h, out meet) || !HuntPlanner.StillOnTrack(meet, prey, now, tuning))
                            { lost = HuntLostMoved; replan = true; }
                        }
                    }
                    if (lost == null) continue;

                    if (replan && h.RetargetCount < 1)
                    {
                        PendingFleetAction prey = states[preyRef.si].PendingFleets[preyRef.fi];
                        HuntMeeting m = HuntPlanner.Plan(prey, null, h.CurrentPosKm(now, tuning), world, tuning, now);
                        if (m.Found && RetargetHunt(st, fi, m.PointKm, m.HoldUntilUtc, world, tuning, log))
                        {
                            var inv = CultureInfo.InvariantCulture;
                            log.Add("HUNT_REPLANNED " + h.ActorTag + " prey=fleet:" + h.HuntPreyFleetId
                                    + " owner=" + h.HuntPreyTag + " reason=" + lost
                                    + " meet=" + (m.AtDwell ? "dwell" : "ambush")
                                    + " etaS=" + Math.Max(0, (m.HunterAtUtc - now).TotalSeconds).ToString("0", inv)
                                    + " preyAtS=" + Math.Max(0, (m.PreyAtUtc - now).TotalSeconds).ToString("0", inv)
                                    + " hunter=" + h.LogId);
                            continue;
                        }
                    }
                    EndHunt(st, fi, lost, world, tuning, log);
                }
            }
        }

        /// <summary>The fleet <paramref name="fleetId"/> of faction <paramref name="tag"/>, or (-1, -1).</summary>
        private static (int si, int fi) FindFleet(IList<FactionState> states, string tag, string fleetId)
        {
            if (tag == null || fleetId == null) return (-1, -1);
            for (int si = 0; si < states.Count; si++)
            {
                FactionState s = states[si];
                if (s == null || !string.Equals(s.Tag, tag, StringComparison.Ordinal)) continue;
                for (int fi = 0; fi < s.PendingFleets.Count; fi++)
                    if (string.Equals(s.PendingFleets[fi].FleetId, fleetId, StringComparison.Ordinal)) return (si, fi);
            }
            return (-1, -1);
        }

        /// <summary><c>HUNT_LOST</c>, and the hunter turns home where it is (<see cref="BreakOffAttack"/>).</summary>
        private static void EndHunt(FactionState st, int fi, string reason, WorldModel world, FactionTuning tuning,
                                    IList<string> log)
        {
            PendingFleetAction h = st.PendingFleets[fi];
            log.Add("HUNT_LOST " + h.ActorTag + " prey=fleet:" + h.HuntPreyFleetId + " owner=" + h.HuntPreyTag
                    + " reason=" + reason + " hunter=" + h.LogId);
            BreakOffAttack(st, fi, world, tuning, reason, log);
        }

        /// <summary>
        /// The meeting. First the passage offer (<see cref="HuntToll"/>): paid, the toll moves treasury to
        /// treasury through the ledger (<see cref="MoneyCause.Toll"/>), the carrier flies on untouched,
        /// no incident is filed, the hunter files a won fight and goes home (<c>HUNT_TOLL_PAID</c>).
        /// Refused, the convoy encounter decides as for any raid (<c>HUNT_CAUGHT</c>): both are held at
        /// the point the carrier was caught for <see cref="FactionTuning.InterceptWindowSeconds"/>, off
        /// any node, the carrier's interrupted leg re-queued behind the hold, and the encounter is
        /// decided when the window ends; with no window, now.
        /// </summary>
        private static void MeetPrey((int si, int fi) hunterRef, (int si, int fi) preyRef, Vec3 at,
            IList<FactionState> states, WorldModel world, FactionTuning tuning, IRandom rng, IList<string> log,
            IItemPriceCatalogue prices, HashSet<(int si, int fi)> encountered)
        {
            FactionState hs = states[hunterRef.si];
            PendingFleetAction h = hs.PendingFleets[hunterRef.fi];
            PendingFleetAction prey = states[preyRef.si].PendingFleets[preyRef.fi];
            DateTime now = world.UtcNow;
            var inv = CultureInfo.InvariantCulture;
            if (encountered != null) encountered.Add(preyRef);

            long value = HuntToll.CargoValue(prey, world, prices);
            long toll = HuntToll.Toll(value, tuning);
            long expected = HuntToll.ExpectedRobbery(value, HuntToll.HullValue(prey, world.PrefabCatalogue), tuning);
            string refusal = HuntToll.Refusal(toll, expected, world.GetTreasury(prey.ActorTag));

            if (refusal == null)
            {
                world.Spend(prey.ActorTag, toll, MoneyCause.Toll, null, h.ActorTag);
                world.Earn(h.ActorTag, toll, MoneyCause.Toll, null, prey.ActorTag);
                // The hunter's copy only: a toll is a hunt won, and the payer has no grievance to answer.
                FightLedger.Append(hs, new FightRecord
                {
                    Utc = now,
                    Kind = h.Kind,
                    Attacking = true,
                    OpponentTag = prey.ActorTag,
                    NodeId = null,
                    RegionKey = HuntRegionKey(h.HuntPreyFleetId),
                    FocusId = h.HuntFocusId,
                    AttackerDps = (long)TotalDps(h.WeaponBands),
                    DefenderDps = (long)TotalDps(EffectiveBands(prey, world.PrefabCatalogue)),
                    AttackerRatio = 1.0,
                    AttackerHullsLost = 0,
                }, tuning.FightHistoryCap);
                log.Add("HUNT_TOLL_PAID " + h.ActorTag + " prey=fleet:" + prey.FleetId
                        + " payer=" + prey.ActorTag
                        + " amount=" + toll.ToString(inv)
                        + " value=" + value.ToString(inv)
                        + " robberyCost=" + expected.ToString(inv)
                        + " hunter=" + h.LogId);
                BreakOffAttack(hs, hunterRef.fi, world, tuning, HuntTollRetreat, log);
                return;
            }

            double windowS = Math.Max(0, tuning.InterceptWindowSeconds);
            log.Add("HUNT_CAUGHT " + h.ActorTag + " prey=fleet:" + prey.FleetId
                    + " owner=" + prey.ActorTag
                    + " kind=" + prey.Kind
                    + " value=" + value.ToString(inv)
                    + " toll=" + toll.ToString(inv)
                    + " refused=" + refusal
                    + " at=" + at
                    + " window=" + windowS.ToString("0", inv) + "s"
                    + " hunter=" + h.LogId);

            if (windowS > 0 && !string.IsNullOrEmpty(h.FleetId))
            {
                DateTime until = now.AddSeconds(windowS);
                PinAtNode(ref prey, null, null, now, until, at);
                prey.InterceptedByFleetId = h.FleetId;
                states[preyRef.si].PendingFleets[preyRef.fi] = prey;
                // The hunter is already on its ambush hold; it now holds for the window.
                h.EstimatedArrivalUtc = until;
                hs.PendingFleets[hunterRef.fi] = h;
                return;
            }
            double strength = h.ForcedRatio.HasValue ? Math.Max(0.0, Math.Min(1.0, h.ForcedRatio.Value)) : 1.0;
            ResolveConvoyEncounter(hunterRef, preyRef, null, strength, "", "", states, world, tuning, rng, log, prices);
            AfterHuntEncounter(hunterRef, preyRef, states, world, tuning, log);
            // No window: the hold ends now and the hunter flies home.
            PendingFleetAction after = hs.PendingFleets[hunterRef.fi];
            if (!after.Intercepted && after.CurrentStopKind == FleetStopKind.Intercept)
            {
                after.EstimatedArrivalUtc = now;
                hs.PendingFleets[hunterRef.fi] = after;
            }
        }

        /// <summary>After a hunt's convoy encounter: a hunter still standing robbed the carrier, so the
        /// fight is filed to both sides under the prey (<c>hunt:&lt;id&gt;</c>, the victim's copy feeding
        /// its <see cref="FightLedger.RecentAttackers"/>) and an incident against the prey's owner. A
        /// repelled hunter was filed by the repel itself. No war is declared either way. The robbery
        /// ends the hunt: the hunter leaves its hold for home, so no later pass reads the robbed
        /// cargo ship flying on, or gone, as a second ending.</summary>
        private static void AfterHuntEncounter((int si, int fi) hunterRef, (int si, int fi) preyRef,
            IList<FactionState> states, WorldModel world, FactionTuning tuning, IList<string> log)
        {
            PendingFleetAction h = states[hunterRef.si].PendingFleets[hunterRef.fi];
            if (h.Intercepted || !h.IsHunting) return;
            PendingFleetAction prey = states[preyRef.si].PendingFleets[preyRef.fi];
            int sailed;
            int lost = TakeHullsLost(ref h, 1.0, true, out sailed);   // a robbery writes nothing off
            states[hunterRef.si].PendingFleets[hunterRef.fi] = h;
            FightLedger.Record(states, h, h.HuntPreyTag, null, 1.0, false,
                (long)TotalDps(EffectiveBands(prey, world.PrefabCatalogue)), world.UtcNow, tuning.FightHistoryCap,
                lost, HuntRegionKey(h.HuntPreyFleetId), sailed);
            world.RecordHuntIncident(h.ActorTag, h.HuntPreyTag);
            BreakOffAttack(states[hunterRef.si], hunterRef.fi, world, tuning, HuntRobbedRetreat, log);
        }

        /// <summary>
        /// The position form of <see cref="Retarget"/>, for a hunt: the hunter re-origins where it is now
        /// and flies to <paramref name="meetKm"/>, where it holds an ambush until
        /// <paramref name="holdUntilUtc"/>, then goes home. Unlike <see cref="Retarget"/> it may move a
        /// fleet off its dwell (the ambush hold is the dwell a hunt re-plans). Refused, changing
        /// nothing, for a fleet that is resolved, intercepted, retreating or materialised.
        /// </summary>
        public static bool RetargetHunt(FactionState owner, int fi, Vec3 meetKm, DateTime holdUntilUtc,
                                        WorldModel world, FactionTuning tuning, IList<string> log)
        {
            if (owner == null || world == null || tuning == null || fi < 0 || fi >= owner.PendingFleets.Count) return false;
            PendingFleetAction f = owner.PendingFleets[fi];
            if (f.Resolved || f.Intercepted || f.RetreatReason != null || f.MaterialisedEntityId != 0) return false;
            DateTime now = world.UtcNow;
            Vec3 from = f.CurrentPosKm(now, tuning);

            var stops = new List<FleetStop>();
            if (f.RemainingStops != null)
                for (int i = 0; i < f.RemainingStops.Count; i++)
                    if (f.RemainingStops[i].Kind == FleetStopKind.Return) stops.Add(f.RemainingStops[i]);

            f.OriginPosKm = from;
            f.TargetPosKm = meetKm;
            f.TargetNodeId = null;
            f.TargetTag = null;
            f.CurrentStopKind = FleetStopKind.Service;
            f.PickupItemKey = null;
            f.PickupQuantity = 0;
            f.MineWeights = null;
            f.MineTargetLiters = 0;
            f.PathNodeIds = null;
            f.LastResolvedSegment = -1;
            f.RouteDistanceKm = 0;
            f.RouteCoveredKm = 0;
            f.RouteDepartedUtc = default(DateTime);
            f.LegZones = null;
            f.RemainingStops = stops;
            f.DepartedUtc = now;
            f.EstimatedArrivalUtc = tuning.FleetSpeedKmPerMin > 0
                ? now.AddMinutes(tuning.TransitTimeMins(from.DistanceTo(meetKm)))
                : now;
            f.RetargetCount = f.RetargetCount + 1;
            f.LastRetargetUtc = now;
            f = PlanFleetLeg(f, world, tuning, false, log);
            HuntPlanner.InstallAmbush(ref f, meetKm, holdUntilUtc, tuning);
            owner.PendingFleets[fi] = f;
            return true;
        }
    }
}
