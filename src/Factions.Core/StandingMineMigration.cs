using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Turns a player faction's Mine standing orders into Mine rosters at load. Mining is set up
    /// with a Mine roster (<see cref="RosterMine"/>); a player can no longer create a Mine standing order,
    /// and this retires the ones already saved.
    ///
    /// <para>One roster per hub, whatever the number of orders there:</para>
    /// <list type="bullet">
    /// <item><b>Design:</b> the drill design the faction has most of parked at the hub; otherwise the
    /// highest-<see cref="IPrefabCatalogue.DrillYieldScore"/> drill among the faction's design options.</item>
    /// <item><b>Size:</b> one squadron of one hull. A Mine roster's derived order draws any free drill,
    /// so the size strands nothing.</item>
    /// <item><b>Priority:</b> the highest of the hub's orders.</item>
    /// <item><b>Paused:</b> squadrons 0 when every order at the hub was paused.</item>
    /// <item><b>Ore mix:</b> dropped; a Mine roster mines what the faction is short of.</item>
    /// </list>
    ///
    /// <para>Dropped with no roster: an order at a hub the faction no longer owns, an order where no
    /// drill design exists, and an order at a hub that already has a Mine roster. Every order removed
    /// writes one <c>STANDING_MINE_MIGRATED</c> line. Idempotent: a second run finds no Mine order.</para></summary>
    public static class StandingMineMigration
    {
        /// <summary>Converts <paramref name="st"/>'s Mine standing orders; returns how many were removed.
        /// <paramref name="designOptions"/> is the faction's buildable designs (the host's doctrine hull
        /// options), read only when the hub has no drill parked.</summary>
        public static int Convert(FactionState st, SpatialGraph graph, IPrefabCatalogue catalogue,
            IList<string> designOptions, List<string> log)
        {
            if (st == null || !st.IsPlayerFaction || graph == null) return 0;
            List<StandingOrder> orders = st.StandingOrdersByRank(StandingOrderKind.Mine);
            if (orders.Count == 0) return 0;

            var hubs = new List<string>();
            var byHub = new Dictionary<string, List<StandingOrder>>(StringComparer.Ordinal);
            foreach (StandingOrder o in orders)
            {
                string hub = o.HubNodeId ?? "";
                List<StandingOrder> group;
                if (!byHub.TryGetValue(hub, out group)) { byHub[hub] = group = new List<StandingOrder>(); hubs.Add(hub); }
                group.Add(o);
            }

            foreach (string hubId in hubs)
            {
                List<StandingOrder> group = byHub[hubId];
                foreach (StandingOrder o in group) st.StandingOrders.Remove(o);

                SpatialNode hub;
                string design = null, reason;
                FleetRoster roster = null;
                if (!graph.Nodes.TryGetValue(hubId, out hub) || hub == null
                    || !string.Equals(hub.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase))
                    reason = "hub_not_owned";
                else if ((roster = ExistingMineRoster(st, hubId)) != null)
                    reason = "existing_roster";
                else if ((design = MostParkedDrill(hub, catalogue) ?? BestDrill(designOptions, catalogue)) == null)
                    reason = "no_drill_design";
                else
                {
                    bool allPaused = true;
                    foreach (StandingOrder o in group) if (!o.Paused) { allPaused = false; break; }
                    st.RosterSeq++;
                    roster = new FleetRoster
                    {
                        Id = "R-" + st.RosterSeq.ToString("000", CultureInfo.InvariantCulture),
                        Name = "Miners",
                        Duty = RosterDuty.Mine,
                        Squadrons = allPaused ? 0 : 1,
                        HomeNodeId = hubId,
                        Priority = group[0].Priority,
                        Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = design, Count = 1 } },
                    };
                    st.Rosters.Add(roster);
                    reason = "converted";
                }

                if (log != null)
                    foreach (StandingOrder o in group)
                        log.Add("STANDING_MINE_MIGRATED faction=" + st.Tag
                                + " order=" + o.Id
                                + " hub=" + (hubId.Length > 0 ? hubId : "(none)")
                                + " roster=" + (roster != null ? roster.Id : "none")
                                + " design=" + (design ?? "-")
                                + " reason=" + reason);
            }
            return orders.Count;
        }

        private static FleetRoster ExistingMineRoster(FactionState st, string hubId)
        {
            foreach (FleetRoster r in st.Rosters)
                if (r != null && string.Equals(r.Duty, RosterDuty.Mine, StringComparison.Ordinal)
                    && string.Equals(r.HomeNodeId, hubId, StringComparison.Ordinal)) return r;
            return null;
        }

        /// <summary>The drill design with the most hulls parked at <paramref name="hub"/>; ties to the
        /// higher drill score, then the id. Null when none is parked.</summary>
        private static string MostParkedDrill(SpatialNode hub, IPrefabCatalogue catalogue)
        {
            if (catalogue == null || hub.ShipStock == null) return null;
            string best = null;
            int bestCount = 0;
            foreach (KeyValuePair<string, int> kv in hub.ShipStock)
            {
                if (kv.Value <= 0 || !ShipPool.IsMineSuitable(catalogue, kv.Key)) continue;
                if (best == null || kv.Value > bestCount
                    || (kv.Value == bestCount && Outranks(catalogue, kv.Key, best)))
                {
                    best = kv.Key;
                    bestCount = kv.Value;
                }
            }
            return best;
        }

        private static string BestDrill(IList<string> designOptions, IPrefabCatalogue catalogue)
        {
            if (catalogue == null || designOptions == null) return null;
            string best = null;
            foreach (string prefab in designOptions)
            {
                if (string.IsNullOrEmpty(prefab) || !ShipPool.IsMineSuitable(catalogue, prefab)) continue;
                if (best == null || Outranks(catalogue, prefab, best)) best = prefab;
            }
            return best;
        }

        private static bool Outranks(IPrefabCatalogue catalogue, string a, string b)
        {
            int byScore = catalogue.DrillYieldScore(a).CompareTo(catalogue.DrillYieldScore(b));
            return byScore != 0 ? byScore > 0 : string.CompareOrdinal(a, b) < 0;
        }
    }
}
