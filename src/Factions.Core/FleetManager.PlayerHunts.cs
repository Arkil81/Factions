using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Player hunts, the choosing half (FAC-617 slice 4b, docs/fleet-doctrine-plan.md "4b
    /// Player ships"): a hunter picks a player ship from <see cref="FactionState.SensedPlayers"/> that
    /// passes the seven guardrails (<see cref="PlayerHuntGuard"/>), sizes the squadron to the owner's
    /// armed ships near it, and sends it after the ship. The pursuit, the hail and the fight are
    /// <see cref="PlayerHunts"/>'s, stepped by the host's pilot pass.</summary>
    public sealed partial class FleetManager
    {
        /// <summary>The last selection refusal logged per hunter and ship (<c>TAG:grid</c>), so a ship
        /// that stays refused for the same reason writes one <c>HUNT_REFUSED</c> line, not one per
        /// tempo. Not persisted.</summary>
        private readonly Dictionary<string, string> _playerRefusals = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The ship a player hunt picked, and what it is worth and sized against.</summary>
        private struct PlayerHuntChoice
        {
            public PlayerContact Contact;
            public long Value;
            /// <summary>The owner's armed ships near the prey, summed (<see cref="ForceNear"/>).</summary>
            public double ForceDps;
            public double Score;
            /// <summary>The pilot's registered player faction, when there is one; null otherwise.</summary>
            public string OwnerTag;
        }

        /// <summary>
        /// The best player ship for <paramref name="st"/> to hunt: a ship (not a static grid) within
        /// <see cref="FactionTuning.HuntRangeKm"/> of a node it owns (or, for a terror campaign, in
        /// <paramref name="region"/>), whose pilot no live hunt is already after, that passes every
        /// guardrail, and that the hunter would take on with the most it can field against the owner's
        /// armed ships near it (<see cref="HuntPolicy.Commits"/>). Score = cargo value × strength margin
        /// ÷ distance falloff, as for a carrier; ties break on the grid id.
        /// </summary>
        private bool ChoosePlayerHunt(FactionState st, IList<FactionState> states, WorldModel world, FactionTuning tuning,
                                      bool atParity, NodeRegion region, string focusId, List<string> log,
                                      out PlayerHuntChoice choice)
        {
            choice = default(PlayerHuntChoice);
            if (!FeatureSwitch.IsOn(FeatureSwitch.PlayerHunts)) return false;
            if (st == null || st.SensedPlayers.Count == 0) return false;
            DateTime now = world.UtcNow;
            IPrefabCatalogue cat = world.PrefabCatalogue;
            var owned = new List<SpatialNode>(world.Graph.OwnedBy(st.Tag));
            var origins = new List<SpatialNode>();
            for (int i = 0; i < owned.Count; i++)
                if (ShipPool.HasSuitableForRole(owned[i], "Raid", cat)) origins.Add(owned[i]);
            AddRaidRosterOrigins(st, origins, world, tuning);
            if (origins.Count == 0) return false;
            double ceilingDps = RaidReach.CeilingDps(owned, cat, tuning);
            double rangeSq = tuning.HuntRangeKm > 0 ? tuning.HuntRangeKm * tuning.HuntRangeKm : double.MaxValue;
            bool regional = !region.IsNone;

            bool found = false;
            for (int i = 0; i < st.SensedPlayers.Count; i++)
            {
                PlayerContact c = st.SensedPlayers[i];
                if (c.IsStatic || c.GridEntityId == 0) continue;
                long pilot = c.Pilot;
                if (pilot == 0) continue;

                bool inRange = false;
                if (regional) inRange = HuntSensing.InRegion(world.Graph, c.PositionKm, region, rangeSq);
                else
                    for (int k = 0; k < owned.Count && !inRange; k++)
                        if (owned[k].Position.DistanceSquaredTo(c.PositionKm) <= rangeSq) inRange = true;
                if (!inRange) continue;
                if (PlayerHunts.Claimed(states, pilot)) continue;

                PlayerPreyFacts facts = PlayerPreyFacts.Of(c, world);
                string reason = PlayerHuntGuard.Refusal(facts, states, pilot, now, tuning, true);
                double force = ForceNear(st, c, tuning);
                if (reason == null
                    && !HuntPolicy.Commits(PendingFleetResolver.ClassifyConvoy(force, ceilingDps, tuning), atParity))
                    reason = "outgunned";
                if (reason != null)
                {
                    NoteRefusal(st, c, reason, facts, force, ceilingDps, focusId, log, atParity, tuning, now);
                    continue;
                }
                _playerRefusals.Remove(RefusalKey(st, c));

                double nearestKm = double.MaxValue;
                for (int k = 0; k < origins.Count; k++)
                    nearestKm = Math.Min(nearestKm, origins[k].Position.DistanceTo(c.PositionKm));
                double margin = Math.Min(4.0, ceilingDps / Math.Max(1.0, force));
                double falloff = tuning.RaidDistanceHalfValueKm > 0 ? 1.0 + nearestKm / tuning.RaidDistanceHalfValueKm : 1.0;
                double score = facts.CargoValue * margin / falloff;
                if (found && (score < choice.Score
                              || (score == choice.Score && c.GridEntityId >= choice.Contact.GridEntityId)))
                    continue;
                found = true;
                choice = new PlayerHuntChoice
                {
                    Contact = c, Value = facts.CargoValue, ForceDps = force, Score = score,
                    OwnerTag = RegisteredTag(states, c.OwnerFactionId),
                };
            }
            return found;
        }

        /// <summary>The armed force a player hunt is sized against: every ship of the prey's owner this
        /// faction senses within <see cref="FactionTuning.HuntPlayerForceKm"/> of it, the prey included
        /// -- so an unarmed bait ship with armed friends is not a cheap kill. The same contacts
        /// <see cref="PlayerForceBook"/> folds into <see cref="FactionState.PlayerForces"/>, read with
        /// their positions, which the remembered force does not keep.</summary>
        private static double ForceNear(FactionState st, PlayerContact prey, FactionTuning tuning)
        {
            string owner = prey.OwnerKey;
            double radiusSq = Math.Max(0, tuning.HuntPlayerForceKm) * Math.Max(0, tuning.HuntPlayerForceKm);
            double dps = 0;
            for (int i = 0; i < st.SensedPlayers.Count; i++)
            {
                PlayerContact c = st.SensedPlayers[i];
                if (c.IsStatic || c.Dps <= 0) continue;
                bool same = c.GridEntityId == prey.GridEntityId
                            || (owner != null && string.Equals(c.OwnerKey, owner, StringComparison.Ordinal));
                if (!same) continue;
                if (c.GridEntityId != prey.GridEntityId && c.PositionKm.DistanceSquaredTo(prey.PositionKm) > radiusSq) continue;
                dps += c.Dps;
            }
            return dps;
        }

        private static string RegisteredTag(IList<FactionState> states, long factionId)
        {
            if (factionId == 0 || states == null) return null;
            for (int i = 0; i < states.Count; i++)
                if (states[i] != null && states[i].IsPlayerFaction && states[i].FactionId == factionId) return states[i].Tag;
            return null;
        }

        private static string RefusalKey(FactionState st, PlayerContact c)
        {
            return st.Tag + ":" + c.GridEntityId.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary><c>HUNT_REFUSED &lt;TAG&gt; reason=&lt;guardrail|outgunned&gt; … stage=select</c>, once per
        /// ship and reason. A ship refused as <c>absent</c> is a parked hull, never a candidate: not
        /// logged at selection.</summary>
        private void NoteRefusal(FactionState st, PlayerContact c, string reason, PlayerPreyFacts facts, double force,
                                 double ceilingDps, string focusId, List<string> log, bool atParity, FactionTuning tuning,
                                 DateTime now)
        {
            if (reason == PlayerHuntGuard.Absent || log == null) return;
            // Outgunned with everything it could field: a cargo raid the raid roster is too small for.
            double needDps = 0, leastLossDps = 0;
            bool shortfall = reason == "outgunned" && RaidShortfall.Tracks(st, tuning);
            if (shortfall)
            {
                needDps = HuntPolicy.CommitDps(force, atParity, tuning);
                leastLossDps = HuntPolicy.LeastLossDps(force, tuning);
                RaidShortfall.Record(st, PlayerHunts.PreyId(c.Pilot), c.OwnerKey, needDps, leastLossDps, ceilingDps, now, tuning);
            }
            string key = RefusalKey(st, c);
            string last;
            if (_playerRefusals.TryGetValue(key, out last) && last == reason) return;
            if (_playerRefusals.Count > 1024) _playerRefusals.Clear();
            _playerRefusals[key] = reason;
            var inv = CultureInfo.InvariantCulture;
            log.Add("HUNT_REFUSED " + st.Tag + " reason=" + reason
                    + " prey=" + PlayerHunts.PreyId(c.Pilot)
                    + " grid=" + c.GridEntityId.ToString(inv)
                    + " stage=select"
                    + " value=" + facts.CargoValue.ToString(inv)
                    + " haveDps=" + ceilingDps.ToString("0", inv)
                    + " preyDps=" + force.ToString("0", inv)
                    + (focusId != null ? " campaign=" + focusId : "")
                    + (shortfall ? RaidShortfall.Tokens(st, needDps, leastLossDps, ceilingDps) : ""));
        }

        /// <summary>Sends a player hunt: a squadron sized to the owner's force near the ship, committed
        /// only if what was drawn still commits on it, flying to where the ship is now with an
        /// <see cref="FleetStopKind.Intercept"/> hold there. The host's pilot pass re-aims it as the ship
        /// moves (<see cref="PlayerHunts.Step"/>). The per-pilot cooldown is stamped at the hail, not
        /// here. True when it flew.</summary>
        private bool DispatchPlayerHunt(FactionState st, IList<FactionState> states, PlayerHuntChoice choice,
                                        WorldModel world, FactionTuning tuning, List<string> log, HuntPass pass,
                                        bool atParity, string focusId)
        {
            DateTime now = world.UtcNow;
            PlayerContact c = choice.Contact;
            long pilot = c.Pilot;
            string preyId = PlayerHunts.PreyId(pilot);
            long cost = tuning.RaidCost;
            double force = choice.ForceDps;
            // Sized to take the ship without a fight when the hulls are free; what flies must still commit.
            double leastLossDps = HuntPolicy.LeastLossDps(force, tuning);
            double wanted = Math.Max(1.0, force * Math.Max(1.0, tuning.RaidOverwhelmMargin));
            if (!double.IsInfinity(leastLossDps) && leastLossDps > wanted) wanted = leastLossDps;

            var intent = new FactionIntent
            {
                Kind = ActionKind.Raid,
                TargetPosKm = c.PositionKm,
                TargetFactionTag = choice.OwnerTag,
                TargetFleetId = preyId,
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
                    if (HuntPolicy.Commits(PendingFleetResolver.ClassifyConvoy(force, have, tuning), atParity)) return true;
                    refused = "outgunned"; refusedHave = have;
                    return false;
                });

            var inv = CultureInfo.InvariantCulture;
            string campaign = focusId != null ? " campaign=" + focusId : "";
            if (!sent)
            {
                if (refused == null) return false;   // no eligible stock: Dispatch wrote FLEET_BLOCKED
                string shortTokens = "";
                if (RaidShortfall.Tracks(st, tuning))
                {
                    double needDps = HuntPolicy.CommitDps(force, atParity, tuning);
                    shortTokens = RaidShortfall.Tokens(st, needDps, leastLossDps, refusedHave);
                    RaidShortfall.Record(st, preyId, choice.OwnerTag, needDps, leastLossDps, refusedHave, now, tuning);
                }
                log.Add("HUNT_REFUSED " + st.Tag + " reason=" + refused
                        + " prey=" + preyId
                        + " grid=" + c.GridEntityId.ToString(inv)
                        + " stage=commit"
                        + " haveDps=" + refusedHave.ToString("0", inv)
                        + " preyDps=" + force.ToString("0", inv)
                        + campaign
                        + shortTokens);
                return false;
            }
            NoteHuntFlown(st, preyId, choice.OwnerTag, HuntPolicy.CommitDps(force, atParity, tuning), wanted,
                          ShipPool.TotalDps(fleet.WeaponBands), now, tuning);

            DateTime arrival = now;
            for (int i = st.PendingFleets.Count - 1; i >= 0; i--)
            {
                PendingFleetAction pf = st.PendingFleets[i];
                if (pf.FleetId != fleet.FleetId || !string.Equals(pf.HuntPreyFleetId, preyId, StringComparison.Ordinal))
                    continue;
                pf.HuntPreyTag = choice.OwnerTag;
                pf.HuntPreyIdentityId = pilot;
                pf.HuntPreyGridId = c.GridEntityId;
                pf.HuntPreyLastPosKm = c.PositionKm;
                pf.HuntFocusId = focusId;
                HuntPlanner.InstallAmbush(ref pf, c.PositionKm, default(DateTime), tuning);
                arrival = HuntPlanner.ArrivalAtMeet(pf, tuning);
                st.PendingFleets[i] = pf;
                fleet = pf;
                break;
            }
            world.Spend(st.Tag, cost, MoneyCause.Offensive, null, choice.OwnerTag);
            _offensiveBudget.Record(st.Tag, now, cost, tuning.SpendBudgetWindowSeconds);
            if (pass != null && pass.Claims != null) pass.Claims.Add(HuntPolicy.PreyKey(choice.OwnerTag, preyId));

            log.Add("HUNT_COMMITTED " + st.Tag
                    + " prey=" + preyId
                    + " owner=" + (c.OwnerKey ?? "-")
                    + " kind=ship"
                    + " value=" + choice.Value.ToString(inv)
                    + " haveDps=" + ShipPool.TotalDps(fleet.WeaponBands).ToString("0", inv)
                    + " preyDps=" + force.ToString("0", inv)
                    + " meet=track"
                    + " etaS=" + Math.Max(0, (arrival - now).TotalSeconds).ToString("0", inv)
                    + " preyAtS=0"
                    + " hunter=" + fleet.LogId
                    + " origin=" + (fleet.OriginNodeId ?? "unknown")
                    + " grid=" + c.GridEntityId.ToString(inv)
                    + campaign);
            return true;
        }
    }
}
