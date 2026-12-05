using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Work waiting on hulls: a <c>Ship:{role}</c> demand group at a node that no roster answers,
    /// by a design that fits the role in a roster whose duty does that work
    /// (<see cref="ShipyardManager.HighestRankedLineFor"/>).</summary>
    public sealed class DoctrinePressureRow
    {
        public string Role;
        public string NodeId;
        public int Demands;
    }

    /// <summary>One hull the faction owns, across every node it holds.</summary>
    public sealed class FleetCensusRow
    {
        public string PrefabId;
        /// <summary>Parked, less the store-listed slice
        /// (<see cref="ShipyardManager.UnlistedStockAt"/>) -- the rule a planned line's have counts by.</summary>
        public long Parked;
        public long Flying;
        /// <summary>In repair across the faction's nodes: still short of parts, and with their
        /// parts in (<see cref="HullDamage.CountRepairs"/>).</summary>
        public int RepairWaiting;
        public int Repairing;
    }

    /// <summary>
    /// What the Fleet window shows beside the rosters, assembled from the model: the demand pressure no
    /// roster answers, and a census of the hulls the faction actually owns.
    ///
    /// <para>In Core rather than in the host so it is unit-testable and so the sim can print the
    /// same picture the client draws. The host maps these plain objects onto wire structs and adds
    /// nothing but display names.</para>
    ///
    /// <para><b>Nothing here is a second computation.</b> Pressure is attributed with
    /// <see cref="ShipyardManager.HighestRankedLineFor"/>, the same function that names the line in the
    /// <c>DOCTRINE_PRESSURE</c> log line, so the window and the log agree on what waits.</para>
    /// </summary>
    public sealed class FleetDoctrineReport
    {
        /// <summary>Pressure no roster answers, ordered by role then node so two snapshots of
        /// an unchanged world read identically.</summary>
        public readonly List<DoctrinePressureRow> Unlined = new List<DoctrinePressureRow>();

        /// <summary>Every hull the faction holds, ordered by prefab id.</summary>
        public readonly List<FleetCensusRow> Census = new List<FleetCensusRow>();

        /// <summary>Assembles the report for one faction. A faction with no roster gets every pressure row
        /// and its census, which is the state a new player opens the window in.</summary>
        public static FleetDoctrineReport Build(WorldModel world, FactionState st)
        {
            var report = new FleetDoctrineReport();
            if (world == null || st == null) return report;
            AttributePressure(world, st, report);
            BuildCensus(world, st, report);
            return report;
        }

        /// <summary>Groups this faction's live <c>Ship:*</c> demands by (role, node) and hands each
        /// group no planned line answers to the unlined list.
        ///
        /// <para>The grouping matches <c>ShipyardManager</c>'s own: one group per (node, role), and
        /// the whole group counts, because a node carries a destination-keyed demand per blocked
        /// material vector and the number of routes waiting is the size of the pressure. Shelf
        /// demands (<see cref="DemandEntry.DestinedForSale"/>) are excluded for the reason the
        /// evaluator excludes them -- the store's hulls are a different purpose the doctrine says
        /// nothing about -- and so is the station-refit pseudo-role, which names no fleet.</para></summary>
        private static void AttributePressure(WorldModel world, FactionState st, FleetDoctrineReport report)
        {
            if (world.Demand == null) return;

            // (role, node) -> demands in that group. Ordered, so the unlined list is stable.
            var groupKeys = new List<string>();
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var roles = new Dictionary<string, string>(StringComparer.Ordinal);
            var nodes = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (DemandEntry d in world.Demand.SnapshotShipDemands(st.Tag))
            {
                if (d.NodeId == null || d.DestinedForSale) continue;
                string role = d.Kind.Substring(5);   // "Ship:Trade" -> "Trade"
                if (string.Equals(role, ShipyardManager.StationRefitRole, StringComparison.Ordinal)) continue;

                // Only a node this faction still owns: a demand outliving the loss of the node it
                // sits at is not pressure on a doctrine that can no longer build there.
                SpatialNode node;
                if (!world.Graph.Nodes.TryGetValue(d.NodeId, out node) || node == null) continue;
                if (!string.Equals(node.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase)) continue;

                string key = d.NodeId + "|" + role;
                int existing;
                if (counts.TryGetValue(key, out existing))
                {
                    counts[key] = existing + 1;
                    continue;
                }
                counts[key] = 1;
                roles[key] = role;
                nodes[key] = d.NodeId;
                groupKeys.Add(key);
            }

            groupKeys.Sort(StringComparer.Ordinal);
            foreach (string key in groupKeys)
            {
                string role = roles[key];
                string nodeId = nodes[key];
                if (ShipyardManager.HighestRankedLineFor(st, role, nodeId, world.PrefabCatalogue) != null) continue;
                report.Unlined.Add(new DoctrinePressureRow
                {
                    Role = role,
                    NodeId = nodeId,
                    Demands = counts[key],
                });
            }

            report.Unlined.Sort(CompareUnlined);
        }

        private static int CompareUnlined(DoctrinePressureRow a, DoctrinePressureRow b)
        {
            int byRole = string.CompareOrdinal(a.Role, b.Role);
            return byRole != 0 ? byRole : string.CompareOrdinal(a.NodeId, b.NodeId);
        }

        /// <summary>Every hull the faction holds: parked across its nodes, in repair at them, and
        /// flying on its pending fleets.
        ///
        /// <para>One pass over the fleets accumulating per prefab, rather than
        /// <see cref="ShipyardManager.CountDoctrineHullsInFlight"/> once per prefab, which would be
        /// a pass per hull the faction owns. The two shapes it credits are deliberately the same --
        /// a plain convoy by <see cref="PendingFleetAction.ConvoySize"/>, a mixed squadron member by
        /// member, a resolved or intercepted fleet not at all -- and a test asserts the census and
        /// that helper agree, which is what keeps them from drifting.</para></summary>
        private static void BuildCensus(WorldModel world, FactionState st, FleetDoctrineReport report)
        {
            var parked = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var flying = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var waiting = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var repairing = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            foreach (SpatialNode node in world.Graph.OwnedBy(st.Tag))
            {
                for (int h = 0; h < node.DamagedHulls.Count; h++)
                {
                    DamagedHull hull = node.DamagedHulls[h];
                    if (hull == null || string.IsNullOrEmpty(hull.PrefabId)) continue;
                    Add(hull.PartsComplete ? repairing : waiting, hull.PrefabId, 1);
                }
                foreach (KeyValuePair<string, int> kv in node.ShipStock)
                {
                    long held = ShipyardManager.UnlistedStockAt(node, kv.Key);
                    if (held <= 0) continue;
                    Add(parked, kv.Key, held);
                }
            }

            for (int i = 0; i < st.PendingFleets.Count; i++)
            {
                PendingFleetAction fleet = st.PendingFleets[i];
                if (fleet.Resolved || fleet.Intercepted) continue;

                if (fleet.Squadron != null && fleet.Squadron.Count > 0)
                {
                    for (int m = 0; m < fleet.Squadron.Count; m++)
                    {
                        string member = fleet.Squadron[m];
                        if (!string.IsNullOrEmpty(member)) Add(flying, member, 1);
                    }
                    continue;
                }

                if (!string.IsNullOrEmpty(fleet.ShipPrefabId))
                    Add(flying, fleet.ShipPrefabId, Math.Max(1, fleet.ConvoySize));
            }

            var ids = new List<string>();
            foreach (KeyValuePair<string, long> kv in parked) ids.Add(kv.Key);
            var seen = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, long> more in new[] { flying, waiting, repairing })
                foreach (KeyValuePair<string, long> kv in more)
                    if (seen.Add(kv.Key)) ids.Add(kv.Key);
            ids.Sort(StringComparer.Ordinal);

            foreach (string id in ids)
            {
                long held, airborne, stillShort, worked;
                parked.TryGetValue(id, out held);
                flying.TryGetValue(id, out airborne);
                waiting.TryGetValue(id, out stillShort);
                repairing.TryGetValue(id, out worked);
                if (held <= 0 && airborne <= 0 && stillShort <= 0 && worked <= 0) continue;
                report.Census.Add(new FleetCensusRow
                {
                    PrefabId = id, Parked = held, Flying = airborne,
                    RepairWaiting = (int)stillShort, Repairing = (int)worked,
                });
            }
        }

        private static void Add(Dictionary<string, long> into, string key, long amount)
        {
            long existing;
            into.TryGetValue(key, out existing);
            into[key] = existing + amount;
        }
    }
}
