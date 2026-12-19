using System;
using System.Collections.Generic;

namespace Factions.Core
{
    public sealed partial class FleetManager
    {
        /// <summary>The least squadron DPS, of <paramref name="matchup"/>'s make, that the NPC commit gate admits at
        /// <paramref name="target"/>: the defence it expects at each size (<paramref name="bandsAt"/>, its own
        /// intel), survived and beaten, and out-shot when <paramref name="outShoot"/>. Searched up from what was
        /// refused, then from the defence when that is 1,024 times larger. Infinity when no size admits.
        /// Provenance: FAC-702.</summary>
        private static double RaidNeedDps(Func<double, List<WeaponBand>> bandsAt, SpatialNode target, FactionTuning tuning,
                                          double haveDps, double defenceDps, DuelMatchup matchup, bool outShoot)
        {
            Func<double, bool> admits = h =>
            {
                List<WeaponBand> b = bandsAt(h);
                return CombatStrength.RaidCommits(b, target, tuning, h, tuning.RaidSurvivalMargin, matchup)
                       && (!outShoot || h > ShipPool.TotalDps(b));
            };
            double from = Math.Max(1.0, haveDps);
            double need = CombatStrength.LeastAdmittedDps(admits, from);
            if (double.IsInfinity(need) && defenceDps > from) need = CombatStrength.LeastAdmittedDps(admits, defenceDps);
            return need;
        }

        /// <summary><paramref name="matchup"/> with the attacker's make replaced by one squadron of
        /// <paramref name="st"/>'s raid template, and the template's DPS a hull: the force a shortfall sizes the raid
        /// roster toward is the roster's own make, not whatever was free when the raid was refused. Stances and
        /// shield shares are kept. <paramref name="matchup"/> itself, and the refused squadron's hull size, when
        /// there is no template or catalogue.</summary>
        private static DuelMatchup TemplateMatchup(FactionState st, WorldModel world, FactionTuning tuning,
                                                   DuelMatchup matchup, double refusedHullDps, out double hullDps)
        {
            hullDps = refusedHullDps;
            if (matchup == null || world == null) return matchup;
            FleetRoster t = FleetPlanner.RaidTemplate(FleetPlanner.RostersFor(tuning, st.PersonalityId));
            List<WeaponBand> bands = FleetPlanner.SquadronBands(t, world.PrefabCatalogue);
            int hulls = FleetPlanner.SquadronHulls(t);
            double dps = ShipPool.TotalDps(bands);
            if (dps <= 0 || hulls <= 0) return matchup;
            hullDps = dps / hulls;
            return new DuelMatchup
            {
                AttackerBands = bands,
                Attacker = matchup.Attacker,
                Defender = matchup.Defender,
                AttackerShieldFraction = matchup.AttackerShieldFraction,
                DefenderShieldFraction = matchup.DefenderShieldFraction,
            };
        }

        /// <summary><c> expLost=&lt;hulls&gt;/&lt;of&gt; leastLossDps=&lt;n|inf&gt;</c> for a raid's <c>FLEET_DISPATCH</c>: the
        /// hulls its own intel expects it to lose on the mean roll, and the size that expects to lose none.</summary>
        private static string LossTokens(List<WeaponBand> defenceBands, SpatialNode target, FactionTuning tuning,
                                         double haveDps, int hulls, double leastLossDps, DuelMatchup matchup)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            int lost = CombatStrength.ExpectedHullsLost(defenceBands, target, tuning, haveDps,
                                                        haveDps / Math.Max(1, hulls), matchup);
            int floor = CombatStrength.LossFloor(b => defenceBands, target, tuning, haveDps, haveDps / Math.Max(1, hulls),
                                                 tuning.RaidSurvivalMargin, matchup, false);
            return " expLost=" + (lost < 0 ? "unknown" : lost.ToString(inv)) + "/" + hulls.ToString(inv)
                   + " lossFloor=" + floor.ToString(inv)
                   + " leastLossDps=" + (double.IsInfinity(leastLossDps) || double.IsNaN(leastLossDps) ? "inf" : leastLossDps.ToString("0", inv));
        }

        /// <summary>Adds to <paramref name="origins"/> each node of <paramref name="st"/>'s where a hull of its raid
        /// roster is parked and could raid: a hunt or a site raid pools that roster's hulls with the free ones
        /// (<c>poolRoster</c>), so a node holding only roster hulls is an origin too. An NPC only.</summary>
        private static void AddRaidRosterOrigins(FactionState st, List<SpatialNode> origins, WorldModel world,
                                                 FactionTuning tuning)
        {
            if (st == null || st.IsPlayerFaction || origins == null || world == null) return;
            FleetRoster raid = RosterDispatch.ForRaid(st, tuning, null);
            if (raid == null) return;
            var have = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpatialNode n in origins) if (n != null) have.Add(n.Id);
            foreach (Hull h in st.Hulls)
            {
                if (h.State != HullState.Parked || h.Where == null || have.Contains(h.Where)
                    || !string.Equals(h.RosterId, raid.Id, StringComparison.Ordinal)
                    || !ShipPool.IsSuitableForRole("Raid", world.PrefabCatalogue, h.PrefabId)) continue;
                SpatialNode node;
                if (!world.Graph.Nodes.TryGetValue(h.Where, out node)
                    || !string.Equals(node.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase)) continue;
                have.Add(node.Id);
                origins.Add(node);
            }
        }

        /// <summary>A hunt that flew: short of the squadron it was sized to (<paramref name="wantedDps"/>, the
        /// size that takes the prey without a fight) is a shortfall at its prey, at the commit bar it flew past
        /// (<paramref name="needDps"/>); at it, the prey no longer sizes the raid roster.</summary>
        private static void NoteHuntFlown(FactionState st, string key, string ownerTag, double needDps, double wantedDps,
                                          double gotDps, DateTime nowUtc, FactionTuning tuning)
        {
            if (!RaidShortfall.Tracks(st, tuning)) return;
            if (gotDps < wantedDps)
                RaidShortfall.Record(st, key, ownerTag, Math.Min(needDps, gotDps), wantedDps, gotDps, nowUtc, tuning);
            else RaidShortfall.Clear(st, key);
        }
    }
}
