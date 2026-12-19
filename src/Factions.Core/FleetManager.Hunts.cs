using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Fleet hunts, the choosing half (FAC-617 slice 4a, docs/fleet-doctrine-plan.md): a
    /// hunter (<see cref="HuntPolicy.IsHunter"/>) picks a detected NPC carrier it can rob, plans where
    /// to meet it (<see cref="HuntPlanner"/>), and sends a squadron sized to it. A terror campaign hunts
    /// through the same choice and dispatch, scoped to its region and allowed duel parity (slice 4c,
    /// <see cref="TryTerrorHunt"/>). The meeting itself is <see cref="PendingFleetResolver"/>'s
    /// (<c>ResolveHunts</c>).</summary>
    public sealed partial class FleetManager
    {
        /// <summary>Last hunt decision per faction tag: one per <see cref="FactionTuning.OffensiveTempo"/>.
        /// Not persisted; a restart costs at most one early decision.</summary>
        private readonly Dictionary<string, DateTime> _huntTempo = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        /// <summary>What every hunter in one manager pass shares: the carriers in flight and the prey
        /// already claimed. Built on first use, so a pass with no hunter due builds nothing.</summary>
        private sealed class HuntPass
        {
            public List<HuntPrey> Carriers;
            public HashSet<string> Claims;

            public void Ensure(IList<FactionState> states, DateTime nowUtc, FactionTuning t)
            {
                if (Carriers != null) return;
                Carriers = HuntSensing.Carriers(states, nowUtc, t);
                Claims = HuntSensing.Claims(states);
            }
        }

        private void ManageHunts(FactionState st, IList<FactionState> states, WorldModel world, FactionTuning tuning,
                                 List<string> log, HuntPass pass)
        {
            if (!HuntPolicy.IsHunter(st)) return;
            DateTime now = world.UtcNow;

            if (!BelowHuntCap(st, tuning)) return;

            DateTime last;
            if (_huntTempo.TryGetValue(st.Tag, out last) && now - last < tuning.OffensiveTempo) return;
            // The offensive block's gates: the launch cost and the offensive spend budget.
            if (!CanAffordSiteRaid(st, world, tuning, now)) return;
            _huntTempo[st.Tag] = now;

            pass.Ensure(states, now, tuning);
            List<HuntPrey> seen = HuntSensing.Detected(st, states, pass.Carriers, pass.Claims, world, tuning);
            HuntChoice choice;
            bool carrier = ChooseHunt(st, states, seen, world, tuning, false, out choice);
            PlayerHuntChoice player;
            bool ship = ChoosePlayerHunt(st, states, world, tuning, false, NodeRegion.None, null, log, out player);
            if (ship && (!carrier || player.Score > choice.Score))
            {
                DispatchPlayerHunt(st, states, player, world, tuning, log, pass, false, null);
                return;
            }
            if (!carrier) return;

            DispatchHunt(st, states[choice.Prey.Si], states[choice.Prey.Si].PendingFleets[choice.Prey.Fi], choice.Meeting,
                         choice.Value, choice.PreyDps, world, tuning, log, pass, false, null);
        }

        /// <summary>
        /// A terror campaign hunts before it raids nodes (FAC-617 slice 4c, docs/fleet-doctrine-plan.md):
        /// prey <see cref="HuntSensing.InRegion"/> of the objective, detected by the faction, taken at duel
        /// parity as well as weaker (<see cref="HuntPolicy.Commits"/>), through the opportunist's own
        /// choice, dispatch, toll and resolution. The hunt carries the campaign's focus id onto the fights
        /// it files (<see cref="FightRecord.FocusId"/>), which is how <see cref="OffensiveCampaigns"/>
        /// scores it at close.
        ///
        /// <para>The opportunist's limits hold: <see cref="FactionTuning.HuntMaxConcurrent"/>, the prey
        /// claim, the per-owner cooldown, the launch cost and the offensive budget. The objective's own
        /// tempo stands in for the faction's hunt tempo, and a commit stamps the faction's too, so the
        /// opportunist pass later in the same manager pass does not send a second hunt.</para>
        ///
        /// <para>False when nothing was committed: no catchable prey in the region, a limit reached, or
        /// the drawn squadron refused at commit. The caller then falls back to the campaign's node raid.
        /// </para>
        /// </summary>
        private bool TryTerrorHunt(FactionState st, IList<FactionState> states, CampaignFocus focus,
                                   CampaignObjective objective, WorldModel world, FactionTuning tuning, List<string> log,
                                   HuntPass pass)
        {
            NodeRegion region = NodeRegion.FromObjective(objective);
            if (region.IsNone) return false;
            DateTime now = world.UtcNow;
            if (!BelowHuntCap(st, tuning)) return false;
            if (!CanAffordSiteRaid(st, world, tuning, now)) return false;

            pass.Ensure(states, now, tuning);
            List<HuntPrey> seen = HuntSensing.Detected(st, states, pass.Carriers, pass.Claims, world, tuning, region);
            HuntChoice choice;
            bool carrier = ChooseHunt(st, states, seen, world, tuning, true, out choice);
            PlayerHuntChoice player;
            bool ship = ChoosePlayerHunt(st, states, world, tuning, true, region, focus.Id, log, out player);
            bool sent;
            if (ship && (!carrier || player.Score > choice.Score))
                sent = DispatchPlayerHunt(st, states, player, world, tuning, log, pass, true, focus.Id);
            else if (carrier)
                sent = DispatchHunt(st, states[choice.Prey.Si], states[choice.Prey.Si].PendingFleets[choice.Prey.Fi],
                                    choice.Meeting, choice.Value, choice.PreyDps, world, tuning, log, pass, true, focus.Id);
            else
                sent = false;
            if (!sent) return false;
            _huntTempo[st.Tag] = now;
            return true;
        }

        /// <summary>Whether <paramref name="st"/> has fewer live hunts than
        /// <see cref="FactionTuning.HuntMaxConcurrent"/>.</summary>
        private static bool BelowHuntCap(FactionState st, FactionTuning tuning)
        {
            int live = 0;
            for (int i = 0; i < st.PendingFleets.Count; i++)
                if (HuntPolicy.IsLiveHunt(st.PendingFleets[i])) live++;
            return live < Math.Max(0, tuning.HuntMaxConcurrent);
        }

        /// <summary>The prey a hunt picked, where it meets it, and what it is worth.</summary>
        private struct HuntChoice
        {
            public HuntPrey Prey;
            public HuntMeeting Meeting;
            public long Value;
            public double PreyDps;
            public double Score;
        }

        /// <summary>
        /// The best of <paramref name="seen"/> to hunt: not in the per-owner cooldown, carrying cargo,
        /// one the hunter commits on against the most it can field (<see cref="HuntPolicy.Commits"/>,
        /// with <paramref name="atParity"/> for a terror campaign), with a feasible meeting. Score =
        /// cargo value × strength margin ÷ distance falloff; ties break on the prey's fleet id.
        /// </summary>
        private static bool ChooseHunt(FactionState st, IList<FactionState> states, List<HuntPrey> seen, WorldModel world,
                                       FactionTuning tuning, bool atParity, out HuntChoice choice)
        {
            choice = default(HuntChoice);
            if (seen == null || seen.Count == 0) return false;
            DateTime now = world.UtcNow;

            IPrefabCatalogue cat = world.PrefabCatalogue;
            var owned = new List<SpatialNode>(world.Graph.OwnedBy(st.Tag));
            var origins = new List<SpatialNode>();
            for (int i = 0; i < owned.Count; i++)
                if (ShipPool.HasSuitableForRole(owned[i], "Raid", cat)) origins.Add(owned[i]);
            AddRaidRosterOrigins(st, origins, world, tuning);
            if (origins.Count == 0) return false;
            double ceilingDps = RaidReach.CeilingDps(owned, cat, tuning);

            double bestScore = 0;
            bool found = false;
            for (int i = 0; i < seen.Count; i++)
            {
                FactionState owner = states[seen[i].Si];
                PendingFleetAction prey = owner.PendingFleets[seen[i].Fi];
                if (HuntPolicy.InOwnerCooldown(st, owner.Tag, now, tuning)) continue;
                long value = HuntToll.CargoValue(prey, world, null);
                if (value <= 0) continue;
                double preyDps = ShipPool.TotalDps(PendingFleetResolver.EffectiveBands(prey, cat));
                // Only prey the hunter would take on with the most it can field.
                if (!HuntPolicy.Commits(PendingFleetResolver.ClassifyConvoy(preyDps, ceilingDps, tuning), atParity)) continue;
                HuntMeeting m = HuntPlanner.Plan(prey, origins, null, world, tuning, now);
                if (!m.Found) continue;

                double margin = Math.Min(4.0, ceilingDps / Math.Max(1.0, preyDps));
                double falloff = tuning.RaidDistanceHalfValueKm > 0 ? 1.0 + m.DistanceKm / tuning.RaidDistanceHalfValueKm : 1.0;
                double score = value * margin / falloff;
                if (found && (score < bestScore || (score == bestScore
                        && string.CompareOrdinal(prey.FleetId,
                               states[choice.Prey.Si].PendingFleets[choice.Prey.Fi].FleetId) >= 0)))
                    continue;
                found = true;
                bestScore = score;
                choice = new HuntChoice { Prey = seen[i], Meeting = m, Value = value, PreyDps = preyDps, Score = score };
            }
            return found;
        }

        /// <summary>Sends the hunt: a squadron sized to the prey, committed only if what was drawn still
        /// commits on it (<see cref="HuntPolicy.Commits"/>) and reaches the point first. A terror
        /// campaign's hunt passes <paramref name="atParity"/> and its <paramref name="focusId"/>, which
        /// the hunter carries as <see cref="PendingFleetAction.HuntFocusId"/>. True when it flew.</summary>
        private bool DispatchHunt(FactionState st, FactionState owner, PendingFleetAction prey, HuntMeeting meet,
                                  long value, double preyDps, WorldModel world, FactionTuning tuning, List<string> log,
                                  HuntPass pass, bool atParity, string focusId)
        {
            DateTime now = world.UtcNow;
            long cost = tuning.RaidCost;
            // Sized to take the prey without a fight when the hulls are free; what flies must still commit.
            double leastLossDps = HuntPolicy.LeastLossDps(preyDps, tuning);
            double wanted = Math.Max(1.0, preyDps * Math.Max(1.0, tuning.RaidOverwhelmMargin));
            if (!double.IsInfinity(leastLossDps) && leastLossDps > wanted) wanted = leastLossDps;
            double marginS = Math.Max(0, tuning.HuntArrivalMarginSeconds);
            DateTime deadline = meet.AtDwell ? meet.HoldUntilUtc : meet.PreyAtUtc;

            var intent = new FactionIntent
            {
                Kind = ActionKind.Raid,
                TargetPosKm = meet.PointKm,
                TargetFactionTag = owner.Tag,
                TargetFleetId = prey.FleetId,
                Cost = cost,
            };
            string refused = null;
            double refusedHave = 0;
            PendingFleetAction fleet;
            bool sent = OffensiveDispatch.Dispatch(st, intent, world, tuning,
                immediate: false, prefabCatalogue: world.PrefabCatalogue,
                itemVolumes: null, itemMasses: null,
                blockedReports: _offensiveBlockedReports,
                log: line => log.Add(line), eventWriter: null,
                fleet: out fleet, objectiveId: null,
                targetDps: wanted, sizeToTarget: true,
                roster: RosterDispatch.ForRaid(st, tuning, null), poolRoster: true,
                commit: candidate =>
                {
                    double have = ShipPool.TotalDps(candidate.WeaponBands);
                    if (!HuntPolicy.Commits(PendingFleetResolver.ClassifyConvoy(preyDps, have, tuning), atParity))
                    {
                        refused = "outgunned"; refusedHave = have; return false;
                    }
                    // The squadron that was actually drawn sails from its own origin: it must still
                    // reach the point first.
                    if (HuntPlanner.ArrivalAtMeet(candidate, tuning).AddSeconds(marginS) > deadline)
                    {
                        refused = "late"; refusedHave = have; return false;
                    }
                    return true;
                });

            var inv = CultureInfo.InvariantCulture;
            string campaign = focusId != null ? " campaign=" + focusId : "";
            string shortfallKey = RaidShortfall.FleetPrefix + prey.FleetId;
            if (!sent)
            {
                if (refused == null) return false;   // no eligible stock: Dispatch wrote FLEET_BLOCKED
                string shortTokens = "";
                if (refused == "outgunned" && RaidShortfall.Tracks(st, tuning))
                {
                    double needDps = HuntPolicy.CommitDps(preyDps, atParity, tuning);
                    shortTokens = RaidShortfall.Tokens(st, needDps, leastLossDps, refusedHave);
                    RaidShortfall.Record(st, shortfallKey, owner.Tag, needDps, leastLossDps, refusedHave, now, tuning);
                }
                log.Add("HUNT_REFUSED " + st.Tag + " reason=" + refused
                        + " prey=fleet:" + prey.FleetId
                        + " owner=" + owner.Tag
                        + " kind=" + prey.Kind
                        + " haveDps=" + refusedHave.ToString("0", inv)
                        + " preyDps=" + preyDps.ToString("0", inv)
                        + campaign
                        + shortTokens);
                return false;
            }
            NoteHuntFlown(st, shortfallKey, owner.Tag, HuntPolicy.CommitDps(preyDps, atParity, tuning), wanted,
                          ShipPool.TotalDps(fleet.WeaponBands), now, tuning);

            DateTime arrival = now;
            for (int i = st.PendingFleets.Count - 1; i >= 0; i--)
            {
                PendingFleetAction pf = st.PendingFleets[i];
                if (pf.FleetId != fleet.FleetId || !string.Equals(pf.HuntPreyFleetId, prey.FleetId, StringComparison.Ordinal))
                    continue;
                pf.HuntPreyTag = owner.Tag;
                pf.HuntFocusId = focusId;
                HuntPlanner.InstallAmbush(ref pf, meet.PointKm, meet.HoldUntilUtc, tuning);
                arrival = HuntPlanner.ArrivalAtMeet(pf, tuning);
                st.PendingFleets[i] = pf;
                fleet = pf;
                break;
            }
            world.Spend(st.Tag, cost, MoneyCause.Offensive, null, owner.Tag);
            _offensiveBudget.Record(st.Tag, now, cost, tuning.SpendBudgetWindowSeconds);
            HuntPolicy.StampOwner(st, owner.Tag, now, tuning);
            if (pass != null && pass.Claims != null) pass.Claims.Add(HuntPolicy.PreyKey(owner.Tag, prey.FleetId));

            log.Add("HUNT_COMMITTED " + st.Tag
                    + " prey=fleet:" + prey.FleetId
                    + " owner=" + owner.Tag
                    + " kind=" + prey.Kind
                    + " value=" + value.ToString(inv)
                    + " haveDps=" + ShipPool.TotalDps(fleet.WeaponBands).ToString("0", inv)
                    + " preyDps=" + preyDps.ToString("0", inv)
                    + " meet=" + (meet.AtDwell ? "dwell" : "ambush")
                    + " etaS=" + Math.Max(0, (arrival - now).TotalSeconds).ToString("0", inv)
                    + " preyAtS=" + Math.Max(0, (meet.PreyAtUtc - now).TotalSeconds).ToString("0", inv)
                    + " hunter=" + fleet.LogId
                    + " origin=" + (fleet.OriginNodeId ?? "unknown")
                    + campaign);
            return true;
        }

        /// <summary>The node a hunter holding an ambush off any node is filed under in the dwelling-hostile
        /// index: the nearest node in the graph, so the owner's patrols covering it can come for it.</summary>
        private static string AmbushAnchorNode(WorldModel world, Vec3 posKm)
        {
            if (world == null) return null;
            string best = null;
            double bestSq = double.MaxValue;
            foreach (SpatialNode n in world.Graph.Nodes.Values)
            {
                double d = n.Position.DistanceSquaredTo(posKm);
                if (d < bestSq) { bestSq = d; best = n.Id; }
            }
            return best;
        }
    }
}
