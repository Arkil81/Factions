using System;
using System.Collections.Generic;

namespace Factions.Core
{
    public sealed partial class ShockEngine
    {
        /// <summary>Hours of farm output a blight's projection averages over.</summary>
        public const double FoodWindowHours = 6.0;

        /// <summary>
        /// One faction's production history (<see cref="ProductionManager.SnapshotProductionHistory"/>), for a
        /// blight's projected food loss. Null reads no output, and the projection's <c>food_per_h</c> is 0.
        /// </summary>
        public Func<string, IList<ProductionManager.ProductionHistoryEntry>> FarmOutput;

        /// <summary>The zone names the node-to-zone set was last built for, joined; null with none.</summary>
        private string _zoneKey;

        /// <summary>
        /// Builds the node-to-zone set the modifiers match zone factors with (<see cref="WorldModifiers.SetNodeZones"/>):
        /// every node whose zone a live entry names. Rebuilt on a beat and whenever the zones named change;
        /// cleared when none is named. One pass over the nodes, and none while no zone shock is live.
        /// </summary>
        private void RefreshZones(WorldModel world, bool beat)
        {
            if (world == null) return;
            List<string> zones = _modifiers.ZonesNamed();
            if (zones.Count == 0)
            {
                if (_modifiers.HasNodeZones) _modifiers.SetNodeZones(null);
                _zoneKey = null;
                return;
            }
            string key = string.Join("|", zones.ToArray());
            if (!beat && key == _zoneKey && _modifiers.HasNodeZones) return;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (world.Graph != null)
                foreach (KeyValuePair<string, SpatialNode> kv in world.Graph.Nodes)
                {
                    string z = ShockZones.Of(kv.Value);
                    if (z != null && zones.Contains(z)) map[kv.Key] = z;
                }
            _modifiers.SetNodeZones(map);
            _zoneKey = key;
        }

        // ---- projection ----

        private static bool IsNaturalChannel(ShockChannel c)
        {
            return c == ShockChannel.MineRate || c == ShockChannel.FarmYield || c == ShockChannel.TransitHazard;
        }

        /// <summary>True when <paramref name="p"/> lays a natural channel, so its report carries the
        /// natural projection keys.</summary>
        internal static bool TouchesNatural(ShockProjectionDoc p)
        {
            if (p == null || p.Modifiers == null) return false;
            for (int i = 0; i < p.Modifiers.Count; i++)
                if (IsNaturalChannel(p.Modifiers[i].Channel)) return true;
            return false;
        }

        private static void ResetNatural(ShockProjectionDoc p)
        {
            p.MinePerHour = 0;
            p.Convoys = 0;
            p.FoodPerHour = 0;
        }

        private static void RoundNatural(ShockProjectionDoc p)
        {
            p.MinePerHour = Math.Round(p.MinePerHour, 1);
            p.FoodPerHour = Math.Round(p.FoodPerHour, 1);
        }

        /// <summary>
        /// The first-order projection of a natural modifier. Every factor counts the nodes in its scope
        /// (<c>nodes=</c>; for a farm-yield factor, the farms). A mine-rate factor: the ore units per hour the
        /// Mine trips now working deposits in scope would gain or lose at the peak rate (<c>mine_per_h=</c>). A
        /// transit hazard: the convoys in flight whose current leg starts, ends or passes its midpoint in the
        /// zone (<c>convoys=</c>). A farm-yield factor: the crop units per hour its farms produced over the last
        /// <see cref="FoodWindowHours"/>, times the peak's distance from 1 (<c>food_per_h=</c>).
        /// </summary>
        private void ProjectNatural(ShockProjectedModifierDoc m, ShockFacts f, ShockProjectionDoc p, HashSet<string> counted)
        {
            WorldModel w = f.World;
            if (w == null || w.Graph == null || m.Scope == null) return;
            ShockScope scope = m.Scope.ToScope();
            var ids = new List<string>(w.Graph.Nodes.Keys);
            ids.Sort(StringComparer.Ordinal);

            if (m.Channel == ShockChannel.FarmYield)
            {
                var farms = new HashSet<string>(StringComparer.Ordinal);
                foreach (string id in ids)
                {
                    SpatialNode n = w.Graph.Nodes[id];
                    int level;
                    if (n == null || n.OwnerFactionTag == null || !f.InRoster(n.OwnerFactionTag)) continue;
                    if (!n.Capabilities.TryGetValue(NodeCapabilityKind.Farm, out level) || level < 1) continue;
                    if (!FarmInScope(scope, n, w, f)) continue;
                    farms.Add(n.Id);
                    if (counted.Add(n.Id)) p.Nodes++;
                }
                p.FoodPerHour += FarmOutputPerHour(scope, farms, f) * (m.Peak - 1.0);
                return;
            }

            foreach (string id in ids)
            {
                SpatialNode n = w.Graph.Nodes[id];
                if (ShockZones.Contains(scope, n) && counted.Add(n.Id)) p.Nodes++;
            }
            foreach (string tag in f.Roster)
            {
                FactionState st = f.State(tag);
                if (st == null || st.PendingFleets == null) continue;
                foreach (PendingFleetAction fl in st.PendingFleets)
                {
                    if (fl.Resolved || fl.Intercepted) continue;
                    if (m.Channel == ShockChannel.MineRate && fl.Kind == ActionKind.Mine)
                        p.MinePerHour += MineUnitsPerHour(fl, scope, w) * (m.Peak - 1.0);
                    else if (m.Channel == ShockChannel.TransitHazard && FleetTrespass.CatchOf(fl) == FleetTrespass.CatchKind.Convoy
                             && LegTouches(fl, scope, w))
                        p.Convoys++;
                }
            }
        }

        /// <summary>A farm is in a crop scope where it grows the crop, in a body scope on that body, in a world
        /// scope always.</summary>
        private static bool FarmInScope(ShockScope scope, SpatialNode n, WorldModel w, ShockFacts f)
        {
            switch (scope.Kind)
            {
                case ShockScopeKind.World: return true;
                case ShockScopeKind.Body: return string.Equals(n.PlanetId, scope.A, StringComparison.Ordinal);
                case ShockScopeKind.Item: return ShockFacts.CropsAt(n, w.Planets, f.IsPlayer(n.OwnerFactionTag)).Contains(scope.A);
                default: return false;
            }
        }

        /// <summary>Crop units per hour the farms in <paramref name="farms"/> produced over the last
        /// <see cref="FoodWindowHours"/>, read from <see cref="FarmOutput"/>; only the crop in a crop scope. A span
        /// straddling the window's start contributes the share of it inside.</summary>
        private double FarmOutputPerHour(ShockScope scope, HashSet<string> farms, ShockFacts f)
        {
            if (FarmOutput == null || farms.Count == 0) return 0;
            DateTime now = f.Now, from = now.AddHours(-FoodWindowHours);
            var owners = new SortedSet<string>(StringComparer.Ordinal);
            foreach (string id in farms) owners.Add(f.World.Graph.Nodes[id].OwnerFactionTag);
            double units = 0;
            foreach (string tag in owners)
            {
                IList<ProductionManager.ProductionHistoryEntry> spans = FarmOutput(tag);
                if (spans == null) continue;
                foreach (ProductionManager.ProductionHistoryEntry e in spans)
                {
                    if (e == null || !e.IsOutput || e.Quantity <= 0 || e.NodeId == null || !farms.Contains(e.NodeId)) continue;
                    if (e.RecipeId == null || !e.RecipeId.StartsWith(FarmCrops.RecipePrefix, StringComparison.Ordinal)) continue;
                    if (scope.Kind == ShockScopeKind.Item && !string.Equals(e.InvKey, scope.A, StringComparison.Ordinal)) continue;
                    DateTime start = e.StartUtc > from ? e.StartUtc : from;
                    DateTime end = e.EndUtc < now ? e.EndUtc : now;
                    if (end < start) continue;
                    double span = (e.EndUtc - e.StartUtc).TotalSeconds;
                    units += span > 0 ? e.Quantity * (end - start).TotalSeconds / span : e.Quantity;
                }
            }
            return units / FoodWindowHours;
        }

        /// <summary>Ore units per hour a Mine trip extracts at its deposit when the deposit lies in
        /// <paramref name="scope"/>: its target volume split by weight into units, over its dwell. 0 when the
        /// deposit is out of scope or its dwell is unknown.</summary>
        private static double MineUnitsPerHour(PendingFleetAction fl, ShockScope scope, WorldModel w)
        {
            Dictionary<string, double> weights = null;
            double liters = 0, seconds = 0;
            string deposit = null;
            if (fl.CurrentStopKind == FleetStopKind.Mine)
            {
                deposit = fl.TargetNodeId;
                weights = fl.MineWeights;
                liters = fl.MineTargetLiters;
                seconds = (fl.EstimatedArrivalUtc - fl.DepartedUtc).TotalSeconds;
            }
            else if (fl.RemainingStops != null)
                foreach (FleetStop stop in fl.RemainingStops)
                    if (stop.Kind == FleetStopKind.Mine)
                    {
                        deposit = stop.NodeId;
                        weights = stop.MineWeights;
                        liters = stop.MineTargetLiters;
                        seconds = stop.DurationSeconds;
                        break;
                    }
            SpatialNode n;
            if (deposit == null || weights == null || liters <= 0 || seconds <= 0) return 0;
            if (!w.Graph.Nodes.TryGetValue(deposit, out n) || !ShockZones.Contains(scope, n)) return 0;
            double units = 0;
            foreach (KeyValuePair<string, double> kv in weights)
            {
                double perUnit = w.ItemVolumes != null ? w.ItemVolumes.VolumeLitersPerUnit(kv.Key) : 0;
                if (perUnit > 0 && kv.Value > 0) units += liters * kv.Value / perUnit;
            }
            return units * 3600.0 / seconds;
        }

        /// <summary>True when a convoy's current leg starts or ends at a node in the zone, or its midpoint lies
        /// in it.</summary>
        private static bool LegTouches(PendingFleetAction fl, ShockScope scope, WorldModel w)
        {
            if (scope.Kind != ShockScopeKind.Zone || scope.A == null) return false;
            SpatialNode n;
            if (fl.OriginNodeId != null && w.Graph.Nodes.TryGetValue(fl.OriginNodeId, out n) && ShockZones.Contains(scope, n)) return true;
            if (fl.TargetNodeId != null && w.Graph.Nodes.TryGetValue(fl.TargetNodeId, out n) && ShockZones.Contains(scope, n)) return true;
            var mid = new Vec3((fl.OriginPosKm.X + fl.TargetPosKm.X) * 0.5, (fl.OriginPosKm.Y + fl.TargetPosKm.Y) * 0.5,
                               (fl.OriginPosKm.Z + fl.TargetPosKm.Z) * 0.5);
            return string.Equals(ShockZones.At(w, mid), scope.A, StringComparison.Ordinal);
        }
    }
}
