using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The ownerless transit hazard (docs/world-shocks.md, Natural): a <see cref="ShockChannel.TransitHazard"/>
    /// factor on a <see cref="ShockScopeKind.Zone"/> raises what a convoy crossing that zone expects to lose,
    /// whoever owns the space or none.
    ///
    /// <para><b>Two effects.</b> An owned stay caught at a node inside a hazard zone has its catch odds
    /// multiplied by the zone's factor (<see cref="Crossing.Hazard"/>), at most to certainty. The route's
    /// kilometres inside hazard zones become one ownerless stay (<see cref="Crossing.OwnerTag"/> null), priced
    /// by <see cref="HazardLossCredits"/>: <see cref="FactionTuning.TransitCatchOdds"/> times the factor's
    /// distance above 1, times the share of the route inside the zone, of the loss a convoy weaker than its
    /// catcher takes. A convoy's guns do not answer a storm, so the convoy verdict is not read.</para>
    ///
    /// <para><b>What it moves.</b> The route price only: the leg's expected loss, the lane's recorded cost
    /// and the source re-pick that reads it (<see cref="TransitPlanner"/>). Nothing is caught and no cargo or
    /// hull is lost to the hazard itself.</para>
    ///
    /// <para><b>Identity.</b> With no live <see cref="ShockChannel.TransitHazard"/> entry the hazard pass is
    /// skipped, so <see cref="Assess"/> returns exactly the hostile stays and every price is the price
    /// without the engine.</para>
    /// </summary>
    public static partial class TransitRisk
    {
        /// <summary>Every stay along <paramref name="polylineKm"/> for <paramref name="fleet"/>, flown in
        /// <paramref name="legMinutes"/>: the hostile stays, then, while a transit hazard is live, the
        /// ownerless hazard stay. Empty for a fleet the catch never takes as a convoy
        /// (<see cref="FleetTrespass.CatchOf"/>), a player faction's fleet, and a route through no hostile
        /// space and no hazard zone.</summary>
        public static List<Crossing> Assess(WorldModel world, FactionTuning t, PendingFleetAction fleet,
                                            IList<Vec3> polylineKm, double legMinutes)
        {
            List<Crossing> result = AssessHostile(world, t, fleet, polylineKm, legMinutes);
            if (world == null || !world.Modifiers.Has(ShockChannel.TransitHazard)) return result;
            if (!Applies(world) || t == null || polylineKm == null || polylineKm.Count < 2) return result;
            if (FleetTrespass.CatchOf(fleet) != FleetTrespass.CatchKind.Convoy) return result;
            FactionState actor = StateOf(world.TransitStates, fleet.ActorTag);
            if (actor == null || actor.IsPlayerFaction) return result;
            AddHazard(world, polylineKm, legMinutes, result);
            return result;
        }

        /// <summary>Expected credits lost to an ownerless hazard stay: <see cref="FactionTuning.TransitCatchOdds"/>
        /// × (factor − 1), at most 1, × the share of the route inside the zone, × the loss of a convoy weaker
        /// than its catcher (<see cref="FactionTuning.RaidLootFraction"/> of the cargo, the hulls at
        /// <see cref="FactionTuning.ConvoyWeakHullLossChance"/>). 0 for an owned stay.</summary>
        public static double HazardLossCredits(Crossing c, double cargoCredits, double hullCredits, FactionTuning t)
        {
            if (!c.IsHazardStay || !c.Caught || c.Hazard <= 1 || c.Exposure <= 0 || t == null) return 0;
            double odds = Math.Min(1.0, Math.Max(0, t.TransitCatchOdds) * (c.Hazard - 1.0));
            double loss = t.RaidLootFraction * Math.Max(0, cargoCredits) + t.ConvoyWeakHullLossChance * Math.Max(0, hullCredits);
            return odds * Math.Min(1.0, c.Exposure) * loss;
        }

        /// <summary>The catch odds an owned stay is priced at: <see cref="FactionTuning.TransitCatchOdds"/>,
        /// times <see cref="Crossing.Hazard"/> when the stay is caught inside a hazard zone, at most 1 (or the
        /// tuned odds, when those are higher).</summary>
        private static double CatchOdds(Crossing c, FactionTuning t)
        {
            double odds = Math.Max(0, t.TransitCatchOdds);
            if (c.Hazard > 1) odds = Math.Max(odds, Math.Min(1.0, odds * c.Hazard));
            return odds;
        }

        /// <summary>Marks each owned stay whose catch node lies in a hazard zone with that zone's factor, and
        /// appends the ownerless stay over the route's kilometres inside hazard zones, when there are any.
        /// The catch node's zone is the one matched on the last beat (<see cref="WorldModifiers.ZoneOfNode"/>);
        /// each route sample's is read off the world (<see cref="ShockZones.At"/>).</summary>
        private static void AddHazard(WorldModel world, IList<Vec3> polylineKm, double legMinutes, List<Crossing> result)
        {
            WorldModifiers modifiers = world.Modifiers;
            for (int i = 0; i < result.Count; i++)
            {
                Crossing c = result[i];
                string zone = c.NodeId != null ? modifiers.ZoneOfNode(c.NodeId) : null;
                if (zone == null) continue;
                double h = modifiers.Factor(ShockChannel.TransitHazard, ShockScope.Zone(zone));
                if (h <= 1) continue;
                c.Hazard = h;
                result[i] = c;
            }

            double totalKm = FuelMeter.PolylineLengthKm(polylineKm);
            if (totalKm <= 0) return;
            double secondsPerKm = Math.Max(0, legMinutes) * 60.0 / totalKm;
            double stepKm = Math.Max(SampleStepKm, totalKm / MaxSamples);
            double hazardKm = 0, weighted = 0;
            var factorOf = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int seg = 0; seg < polylineKm.Count - 1; seg++)
            {
                Vec3 a = polylineKm[seg], b = polylineKm[seg + 1];
                double segKm = a.DistanceTo(b);
                if (segKm <= 0) continue;
                int steps = Math.Max(1, (int)Math.Ceiling(segKm / stepKm));
                double sampleKm = segKm / steps;
                for (int step = 0; step < steps; step++)
                {
                    double f = (step + 0.5) / steps;
                    var pos = new Vec3(a.X + (b.X - a.X) * f, a.Y + (b.Y - a.Y) * f, a.Z + (b.Z - a.Z) * f);
                    string zone = ShockZones.At(world, pos);
                    double h;
                    if (!factorOf.TryGetValue(zone, out h))
                    {
                        h = modifiers.Factor(ShockChannel.TransitHazard, ShockScope.Zone(zone));
                        factorOf[zone] = h;
                    }
                    if (h <= 1) continue;
                    hazardKm += sampleKm;
                    weighted += (h - 1.0) * sampleKm;
                }
            }
            if (hazardKm <= 0) return;
            result.Add(new Crossing
            {
                OwnerTag = null,
                Km = hazardKm,
                Seconds = hazardKm * secondsPerKm,
                Caught = true,
                Hazard = 1.0 + weighted / hazardKm,
                Exposure = Math.Min(1.0, hazardKm / totalKm),
            });
        }
    }
}
