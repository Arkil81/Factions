using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The loaded-lift cap on a pickup: one lift shared by everything aboard, and sized for every leg
    /// the load rides up to the stop that unloads it.
    /// </summary>
    public class LoadLiftTests
    {
        private const string Hull = "Hauler";

        /// <summary>One gravity band per stretch of the x axis: 1 g below x = 50, 2 g below 150, 3 g
        /// beyond. No planets, so nothing is in atmosphere.</summary>
        private sealed class BandedGravity : IPlanetCatalogue
        {
            public IEnumerable<PlanetRecord> Planets { get { yield break; } }
            public double GravityAt(Vec3 posKm) { return posKm.X < 50 ? 1.0 : posKm.X < 150 ? 2.0 : 3.0; }
            public Vec3 NearestSurfacePoint(Vec3 posKm) { return posKm; }
            public Vec3 SurfaceNormal(Vec3 posKm) { return new Vec3(0, 1, 0); }
        }

        private sealed class HydrogenHull : IPrefabCatalogue
        {
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                var band = new ThrustBand
                {
                    ThrusterType = "Hydrogen", ForceMagnitudeN = 30000f,
                    EffectivenessAtMinInfluence = 1, EffectivenessAtMaxInfluence = 1,
                };
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>
                {
                    { ThrustDirection.Down, new List<ThrustBand> { band } },
                };
            }
            public double DryMassKg(string prefabId) { return 1000; }
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) { return new WeaponBand[0]; }
            public string GridSize(string prefabId) { return "Large"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        private sealed class Masses : IItemMassCatalogue
        {
            public double MassKgPerUnit(string itemKey) { return itemKey == "Ingot:Nickel" ? 10.0 : 1.0; }
        }

        private static WorldModel World()
        {
            WorldModel w = TestSupport.World(1);
            w.PrefabCatalogue = new HydrogenHull();
            w.Planets = new BandedGravity();
            return w;
        }

        private static SpatialNode Node(WorldModel w, string id, double x)
        {
            SpatialNode n = w.Graph.Add(new Vec3(x, 0, 0), 0.5, id);
            n.OwnerFactionTag = "A";
            n.Inventory["Ingot:Iron"] = 100000;
            n.Inventory["Ingot:Nickel"] = 100000;
            return n;
        }

        private static PendingFleetAction StandingAt(SpatialNode pickup, params FleetStop[] after)
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Haul, ActorTag = "A", ShipPrefabId = Hull, ConvoySize = 1,
                TargetNodeId = pickup.Id, TargetPosKm = pickup.Position,
                CurrentStopKind = FleetStopKind.Pickup,
                RemainingStops = new List<FleetStop>(after),
            };
        }

        private static long Load(WorldModel w, SpatialNode pickup, ref PendingFleetAction fleet, string key,
                                 Vec3 nextLegDest, out bool trimmed)
        {
            return PendingFleetResolver.LoadCargo(pickup, ref fleet, key, 100000, w, w.Tuning,
                null, new Masses(), nextLegDest, out trimmed);
        }

        [Fact]
        public void TwoLoadsAtOneStop_ShareOneLift()
        {
            WorldModel w = World();
            SpatialNode pickup = Node(w, "P1", 0);
            SpatialNode dest = Node(w, "D1", 10);
            PendingFleetAction fleet = StandingAt(pickup, new FleetStop { NodeId = "D1", Kind = FleetStopKind.Service });
            double liftKg = PendingFleetResolver.LoadedLiftKg(w, w.Tuning, Hull, pickup.Position, dest.Position);
            Assert.True(liftKg > 100 && !double.IsInfinity(liftKg), "lift " + liftKg);

            bool trimmed;
            long nickel = Load(w, pickup, ref fleet, "Ingot:Nickel", dest.Position, out trimmed);
            Assert.True(trimmed);
            Assert.Equal((long)(liftKg / 10.0), nickel);

            long iron = Load(w, pickup, ref fleet, "Ingot:Iron", dest.Position, out trimmed);
            Assert.True(trimmed);
            Assert.Equal((long)(liftKg - nickel * 10.0), iron);
            Assert.True(nickel * 10.0 + iron <= liftKg, "aboard " + (nickel * 10.0 + iron) + " kg of a " + liftKg + " kg lift");
        }

        [Fact]
        public void ALoad_IsSizedForTheHardestLegItRides_UpToTheStopThatUnloadsIt()
        {
            WorldModel w = World();
            SpatialNode pickup = Node(w, "P1", 0);
            SpatialNode next = Node(w, "P2", 10);
            SpatialNode dest = Node(w, "D1", 60);
            Node(w, "H1", 200);
            PendingFleetAction fleet = StandingAt(pickup,
                new FleetStop { NodeId = "P2", Kind = FleetStopKind.Pickup, PickupItemKey = "Ingot:Iron", PickupQuantity = 1 },
                new FleetStop { NodeId = "D1", Kind = FleetStopKind.Service },
                new FleetStop { NodeId = "H1", Kind = FleetStopKind.Return });

            double firstLegKg = PendingFleetResolver.LoadedLiftKg(w, w.Tuning, Hull, pickup.Position, next.Position);
            double laterLegKg = PendingFleetResolver.LoadedLiftKg(w, w.Tuning, Hull, next.Position, dest.Position);
            double emptyLegKg = PendingFleetResolver.LoadedLiftKg(w, w.Tuning, Hull, dest.Position, new Vec3(200, 0, 0));
            Assert.True(laterLegKg > 0 && laterLegKg < firstLegKg,
                "later leg lifts " + laterLegKg + " kg against " + firstLegKg + " kg on the first");
            Assert.True(emptyLegKg < laterLegKg, "the leg home lifts " + emptyLegKg + " kg");

            bool trimmed;
            long iron = Load(w, pickup, ref fleet, "Ingot:Iron", next.Position, out trimmed);

            // The leg home after the delivery carries nothing, so it does not size the load.
            Assert.True(trimmed);
            Assert.Equal((long)laterLegKg, iron);
        }
    }
}
