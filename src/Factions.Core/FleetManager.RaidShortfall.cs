using System;
using System.Collections.Generic;

namespace Factions.Core
{
    public sealed partial class FleetManager
    {
        /// <summary>The least squadron DPS, of the refused squadron's make, that the NPC commit gate admits at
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
        /// prey's DPS over <see cref="FactionTuning.RaidOverwhelmMargin"/>) is a shortfall at its prey; at it,
        /// the prey no longer sizes the raid roster.</summary>
        private static void NoteHuntFlown(FactionState st, string key, string ownerTag, double wantedDps, double gotDps,
                                          DateTime nowUtc, FactionTuning tuning)
        {
            if (!RaidShortfall.Tracks(st, tuning)) return;
            if (gotDps < wantedDps) RaidShortfall.Record(st, key, ownerTag, wantedDps, gotDps, nowUtc, tuning);
            else RaidShortfall.Clear(st, key);
        }
    }
}
