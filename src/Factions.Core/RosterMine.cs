using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>A Mine roster runs as a standing Mine order anchored at its home station
    /// (docs/fleet-doctrine-plan.md → Rosters window). The order is derived from the roster on each pass
    /// and never persisted. Only its scan cursor is kept between passes, on
    /// <see cref="FactionState.RosterMineOrders"/>, keyed by roster id.
    ///
    /// <para><b>What it mines</b> follows the faction's unmet ore demand (<see cref="OreWants"/>): the
    /// home station's gaps at full weight, the faction's other stations' at
    /// <see cref="FactionTuning.RosterMineOtherStationWeight"/>. With no ore wanted anywhere it mines
    /// each deposit's natural mix, and a deposit holding none of the wanted ores is mined for its
    /// natural mix too (<see cref="StandingOrder.NaturalMixWhereUnwanted"/>), so a roster's drills are
    /// never idled by demand.</para></summary>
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
            Dictionary<string, Dictionary<string, double>> wants = null;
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
                    if (wants == null) wants = OreWants(st, world, tuning);
                    o.OreWeights = MixFor(home, wants, tuning);
                    o.NaturalMixWhereUnwanted = true;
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
    
        /// <summary>Ore weights (by ore inventory key, relative) for a Mine roster at <paramref name="homeId"/>:
        /// the home station's gaps plus the other stations' scaled by
        /// <see cref="FactionTuning.RosterMineOtherStationWeight"/>. Null when nothing is wanted:
        /// each deposit's natural mix.</summary>
        public static Dictionary<string, double> MixFor(string homeId,
            Dictionary<string, Dictionary<string, double>> wants, FactionTuning tuning)
        {
            if (wants == null || wants.Count == 0) return null;
            double other = tuning != null ? tuning.RosterMineOtherStationWeight : 0.25;
            Dictionary<string, double> mix = null;
            foreach (KeyValuePair<string, Dictionary<string, double>> node in wants)
            {
                double scale = string.Equals(node.Key, homeId, StringComparison.Ordinal) ? 1.0 : other;
                if (scale <= 0) continue;
                foreach (KeyValuePair<string, double> ore in node.Value)
                {
                    if (ore.Value <= 0) continue;
                    if (mix == null) mix = new Dictionary<string, double>(StringComparer.Ordinal);
                    double cur;
                    mix.TryGetValue(ore.Key, out cur);
                    mix[ore.Key] = cur + ore.Value * scale;
                }
            }
            return mix;
        }

        /// <summary>The faction's unmet ore demand, in ore units, per owned node (by node id) and ore
        /// inventory key (<c>Ore:Iron</c>, the key a Mine dwell's weights use). Per (node, ore) the largest of three asks, less the stock there and the cargo
        /// already on its way (<see cref="ExtractionFleetIndex.InboundTo"/>):
        /// <list type="bullet">
        /// <item>an <c>Item:</c> ore row other than a Stock order's (a refinery's or bank's input
        /// shortfall), the largest per (node, ore) since several rows at one node describe one shelf;</item>
        /// <item>a Stock order's target for the ore (<see cref="StockOrders.Targets"/>), read from the
        /// order rather than its row, so a filled shelf stops asking at once.</item>
        /// </list>
        /// A metal order (<see cref="StockOrders.MetalTargets"/>) adds to every ore that refines to its
        /// metal there: the ore units the best-yielding ore would need to close the metal gap, scaled
        /// by each ore's yield against the best. Weighting by the metal order's own rows would rank
        /// the ores backwards, since each asks for the whole gap in its own units.
        ///
        /// <para>Cost: one pass over the faction's <c>Item:</c> rows, one over its Stock orders, one
        /// over its pending fleets.</para></summary>
        public static Dictionary<string, Dictionary<string, double>> OreWants(FactionState st, WorldModel world,
            FactionTuning tuning)
        {
            var wants = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
            if (st == null || world == null || tuning == null) return wants;
            var asks = new Dictionary<(string NodeId, string ItemKey), long>();

            if (world.Demand != null)
                foreach (DemandEntry d in world.Demand.SnapshotItemDemands(st.Tag))
                {
                    if (d.Quantity <= 0 || string.IsNullOrEmpty(d.NodeId) || d.Class == DemandClass.StoreStock) continue;
                    string item = d.Kind.Substring(DemandRegister.ItemPrefix.Length);
                    if (OreSubtype(item) == null) continue;
                    Raise(asks, (d.NodeId, item), d.Quantity);
                }
            Dictionary<(string NodeId, string ItemKey), long> targets = StockOrders.Targets(st, world.Graph);
            if (targets != null)
                foreach (KeyValuePair<(string NodeId, string ItemKey), long> t in targets)
                    if (OreSubtype(t.Key.ItemKey) != null) Raise(asks, t.Key, t.Value);

            Dictionary<(string NodeId, string ItemKey), long> metals = StockOrders.MetalTargets(st, world.Graph);
            if (asks.Count == 0 && (metals == null || metals.Count == 0)) return wants;

            ExtractionFleetIndex inbound = ExtractionFleetIndex.Build(st, null, null, tuning, world.ItemVolumes);
            foreach (KeyValuePair<(string NodeId, string ItemKey), long> a in asks)
            {
                SpatialNode node;
                if (!Owned(st, world, a.Key.NodeId, out node)) continue;
                long held;
                node.Inventory.TryGetValue(a.Key.ItemKey, out held);
                double gap = a.Value - held - inbound.InboundTo(node.Id, a.Key.ItemKey);
                if (gap > 0) Add(wants, node.Id, a.Key.ItemKey, gap);
            }

            if (metals != null && world.MetalYields != null)
                foreach (KeyValuePair<(string NodeId, string ItemKey), long> m in metals)
                {
                    SpatialNode node;
                    if (!Owned(st, world, m.Key.NodeId, out node)) continue;
                    Dictionary<string, double> sources = world.MetalYields.SourcesOf(node, MetalYieldTable.IngotOf(m.Key.ItemKey));
                    double heldEq = 0, best = 0;
                    foreach (KeyValuePair<string, double> src in sources)
                    {
                        long held;
                        node.Inventory.TryGetValue(src.Key, out held);
                        heldEq += (held + inbound.InboundTo(node.Id, src.Key)) * src.Value;
                        if (OreSubtype(src.Key) != null && src.Value > best) best = src.Value;
                    }
                    double gap = m.Value - heldEq;
                    if (gap <= 0 || best <= 0) continue;
                    foreach (KeyValuePair<string, double> src in sources)
                    {
                        if (OreSubtype(src.Key) == null || src.Value <= 0) continue;
                        Add(wants, node.Id, src.Key, gap / best * (src.Value / best));
                    }
                }
            return wants;
        }

        /// <summary>"Ore:Iron" or "RareOre:Platinum" to "Iron" or "Platinum"; null for any other item.</summary>
        internal static string OreSubtype(string itemKey)
        {
            if (itemKey == null) return null;
            if (itemKey.StartsWith("Ore:", StringComparison.Ordinal)) return itemKey.Substring(4);
            if (itemKey.StartsWith("RareOre:", StringComparison.Ordinal)) return itemKey.Substring(8);
            return null;
        }

        /// <summary>The weights as <c>Iron:80,Nickel:20</c> (ore names without their prefix), whole percent rounded to tens so the
        /// <c>MINE_AUTO_SCAN</c> line's change gate is not tripped by every small shift; "natural" for
        /// none.</summary>
        public static string MixText(Dictionary<string, double> weights)
        {
            if (weights == null || weights.Count == 0) return "natural";
            double sum = 0;
            foreach (double w in weights.Values) if (w > 0) sum += w;
            if (sum <= 0) return "natural";
            var keys = new List<string>(weights.Keys);
            keys.Sort((a, b) =>
            {
                int byWeight = weights[b].CompareTo(weights[a]);
                return byWeight != 0 ? byWeight : string.CompareOrdinal(a, b);
            });
            var sb = new System.Text.StringBuilder();
            foreach (string k in keys)
            {
                int pct = (int)Math.Round(weights[k] / sum * 10.0) * 10;
                if (pct <= 0) continue;
                if (sb.Length > 0) sb.Append(',');
                sb.Append(OreSubtype(k) ?? k).Append(':').Append(pct);
            }
            return sb.Length > 0 ? sb.ToString() : "natural";
        }

        private static bool Owned(FactionState st, WorldModel world, string nodeId, out SpatialNode node)
        {
            return world.Graph.Nodes.TryGetValue(nodeId, out node) && node != null
                   && string.Equals(node.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase);
        }

        private static void Raise(Dictionary<(string NodeId, string ItemKey), long> asks,
            (string NodeId, string ItemKey) key, long quantity)
        {
            long cur;
            if (!asks.TryGetValue(key, out cur) || quantity > cur) asks[key] = quantity;
        }

        private static void Add(Dictionary<string, Dictionary<string, double>> wants, string nodeId, string ore, double units)
        {
            Dictionary<string, double> atNode;
            if (!wants.TryGetValue(nodeId, out atNode))
                wants[nodeId] = atNode = new Dictionary<string, double>(StringComparer.Ordinal);
            double cur;
            atNode.TryGetValue(ore, out cur);
            atNode[ore] = cur + units;
        }
    }
}
