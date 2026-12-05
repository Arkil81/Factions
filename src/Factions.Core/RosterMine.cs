using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>A Mine roster runs as a standing Mine order anchored at its home station
    /// (docs/fleet-doctrine-plan.md → Rosters window). The order is derived from the roster on each pass
    /// and never persisted. Only its scan cursor is kept between passes, on
    /// <see cref="FactionState.RosterMineOrders"/>, keyed by roster id.</summary>
    public static class RosterMine
    {
        /// <summary>The faction's standing Mine orders and one per Mine roster that has squadrons, slots and
        /// a home the faction owns. Higher priority first; a standing order before a roster at equal
        /// priority.</summary>
        public static List<StandingOrder> MineOrdersByRank(FactionState st, WorldModel world, FactionTuning tuning)
        {
            List<StandingOrder> standing = st.StandingOrdersByRank(StandingOrderKind.Mine);
            List<StandingOrder> derived = Derive(st, world, tuning);
            if (derived.Count == 0) return standing;
            var all = new List<StandingOrder>(standing.Count + derived.Count);
            int si = 0, di = 0;
            while (si < standing.Count || di < derived.Count)
            {
                if (di >= derived.Count || (si < standing.Count && standing[si].Priority >= derived[di].Priority))
                    all.Add(standing[si++]);
                else all.Add(derived[di++]);
            }
            return all;
        }

        /// <summary>True when <paramref name="st"/> has a Mine roster, so an operations pass with no
        /// demand and no standing order still has mining to scan.</summary>
        public static bool HasAny(FactionState st, FactionTuning tuning)
        {
            IList<FleetRoster> rosters = FleetPlanner.ActiveRosters(st, tuning);
            if (rosters == null) return false;
            for (int i = 0; i < rosters.Count; i++)
                if (rosters[i] != null && string.Equals(rosters[i].Duty, RosterDuty.Mine, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>The derived order of roster <paramref name="rosterId"/>, as the last
        /// <see cref="MineOrdersByRank"/> left it, or null.</summary>
        public static StandingOrder Find(FactionState st, string rosterId)
        {
            if (st == null || rosterId == null) return null;
            StandingOrder o;
            return st.RosterMineOrders.TryGetValue(rosterId, out o) ? o : null;
        }

        private static List<StandingOrder> Derive(FactionState st, WorldModel world, FactionTuning tuning)
        {
            var result = new List<StandingOrder>();
            IList<FleetRoster> rosters = FleetPlanner.ActiveRosters(st, tuning);
            var live = new HashSet<string>(StringComparer.Ordinal);
            if (rosters != null)
                foreach (FleetRoster r in rosters)
                {
                    if (r == null || r.Id == null || !string.Equals(r.Duty, RosterDuty.Mine, StringComparison.Ordinal)) continue;
                    if (r.Squadrons <= 0 || r.Slots == null || r.Slots.Count == 0) continue;
                    string home = RosterDispatch.HomeOf(r);
                    SpatialNode hub;
                    if (home == null || world == null || !world.Graph.Nodes.TryGetValue(home, out hub)
                        || !string.Equals(hub.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase)) continue;

                    StandingOrder o;
                    if (!st.RosterMineOrders.TryGetValue(r.Id, out o) || !string.Equals(o.HubNodeId, home, StringComparison.Ordinal))
                    {
                        o = new StandingOrder
                        {
                            Id = r.Id, Kind = StandingOrderKind.Mine, HubNodeId = home,
                            NextScanUtc = world.UtcNow, CreatedUtc = DateTime.MinValue,
                        };
                        st.RosterMineOrders[r.Id] = o;
                    }
                    o.Priority = r.Priority;
                    o.PeriodSeconds = tuning != null && tuning.RosterMinePeriodSeconds > 0 ? tuning.RosterMinePeriodSeconds : 60.0;
                    live.Add(r.Id);
                    result.Add(o);
                }
            if (st.RosterMineOrders.Count > live.Count)
            {
                var stale = new List<string>();
                foreach (string id in st.RosterMineOrders.Keys) if (!live.Contains(id)) stale.Add(id);
                foreach (string id in stale) st.RosterMineOrders.Remove(id);
            }
            result.Sort((a, b) =>
            {
                int byRank = b.Priority.CompareTo(a.Priority);
                return byRank != 0 ? byRank : string.CompareOrdinal(a.Id, b.Id);
            });
            return result;
        }
    }
}
