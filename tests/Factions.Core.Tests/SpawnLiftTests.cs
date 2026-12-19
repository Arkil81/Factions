using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// A grid materialises clear of the ground under it, and is weighed there: a hull loaded to the
    /// gate at its station cannot hold itself up over hills its route runs into. Tellus and Agni as in
    /// <see cref="AtmosphericRouteTests"/>; the hull is <c>Spadi-Atmo</c>'s 576 kN of atmospheric lift
    /// on 16,534 kg dry.
    /// </summary>
    public class SpawnLiftTests
    {
        private static readonly PlanetRecord Tellus = new PlanetRecord
        {
            Id = "tellus", Name = "Tellus", Generator = "Tellus",
            Center = new Vec3(0, 0, 0), SurfaceRadius = 30, AtmosphereRadius = 34.86,
            GravityRadius = 48.785, HasAtmosphere = true,
        };

        private static readonly PlanetRecord Agni = new PlanetRecord
        {
            Id = "agni", Name = "Agni", Generator = "Agni",
            Center = new Vec3(1500, 0, 0), SurfaceRadius = 15, AtmosphereRadius = 15.759,
            GravityRadius = 24.335, HasAtmosphere = true,
        };

        /// <summary>Full gravity everywhere inside the well, so lift changes only with the air; the
        /// ground stands <see cref="_groundKm"/> above the average radius, or is not known at all.</summary>
        private sealed class HillCatalogue : IPlanetCatalogue
        {
            private readonly PlanetRecord[] _planets;
            private readonly double? _groundKm;
            public HillCatalogue(double? groundKm, params PlanetRecord[] planets) { _groundKm = groundKm; _planets = planets; }
            public IEnumerable<PlanetRecord> Planets { get { return _planets; } }

            public double GravityAt(Vec3 posKm)
            {
                foreach (PlanetRecord p in _planets)
                    if (posKm.DistanceTo(p.Center) < p.GravityRadius) return 1.0;
                return 0;
            }

            public Vec3 NearestSurfacePoint(Vec3 posKm)
            {
                if (!_groundKm.HasValue) return posKm;
                foreach (PlanetRecord p in _planets)
                {
                    double r = posKm.DistanceTo(p.Center);
                    if (r >= p.GravityRadius || r <= 0) continue;
                    double s = (p.SurfaceRadius + _groundKm.Value) / r;
                    return new Vec3(p.Center.X + (posKm.X - p.Center.X) * s,
                                    p.Center.Y + (posKm.Y - p.Center.Y) * s,
                                    p.Center.Z + (posKm.Z - p.Center.Z) * s);
                }
                return posKm;
            }

            public Vec3 SurfaceNormal(Vec3 posKm) { return new Vec3(0, 1, 0); }
        }

        private const double MinDryTwr = 1.05;
        private const double SpadiDryMassKg = 16534;
        private const double ClearanceKm = 0.06;

        private static Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>> AtmosphericBands()
        {
            return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>
            {
                { ThrustDirection.Down, new List<ThrustBand> { new ThrustBand
                    {
                        ThrusterType = "Atmospheric", ForceMagnitudeN = 576000f,
                        MinPlanetaryInfluence = 0.3f, MaxPlanetaryInfluence = 1f,
                        EffectivenessAtMinInfluence = 0f, EffectivenessAtMaxInfluence = 1f,
                        NeedsAtmosphereForInfluence = true,
                    } } },
            };
        }

        /// <summary>The hull with the hold the cargo trim gives it at <paramref name="stationKm"/> above
        /// the average radius: exactly <see cref="MinDryTwr"/> there.</summary>
        private static RouteHullProfile TrimmedAt(PlanetRecord body, double stationKm)
        {
            double air = ThrustPhysics.AirDensity(body, body.SurfaceRadius + stationKm);
            double cargoKg = ThrustPhysics.MaxCargoMassKg(AtmosphericBands(), SpadiDryMassKg, 1.0, air, true, MinDryTwr, 0);
            return new RouteHullProfile
            {
                ThrustBands = AtmosphericBands(), DryMassKg = SpadiDryMassKg, CargoMassKg = cargoKg, MinDryTwr = MinDryTwr,
            };
        }

        private static Vec3 Up(PlanetRecord body, double altitudeKm)
        {
            return new Vec3(body.Center.X + body.SurfaceRadius + altitudeKm, body.Center.Y, body.Center.Z);
        }

        private static double Altitude(PlanetRecord body, Vec3 posKm) { return posKm.DistanceTo(body.Center) - body.SurfaceRadius; }

        // ---- clearing the ground ---------------------------------------------------------------

        [Fact]
        public void AboveGround_LiftsAPointInsideAHill_ToTheClearanceOverIt()
        {
            var planets = new HillCatalogue(1.8, Tellus);
            double raisedKm;
            Vec3 at = PlanetGeometry.AboveGround(planets, Up(Tellus, 0.5), ClearanceKm, out raisedKm);
            Assert.Equal(1.86, Altitude(Tellus, at), 6);
            Assert.Equal(1.36, raisedKm, 6);
        }

        [Fact]
        public void AboveGround_LeavesAPointAlreadyClear_AndOutsideEveryWell()
        {
            double raisedKm;
            Vec3 high = Up(Tellus, 2.5);
            Assert.Equal(high, PlanetGeometry.AboveGround(new HillCatalogue(1.8, Tellus), high, ClearanceKm, out raisedKm));
            Assert.Equal(0, raisedKm);

            Vec3 deep = new Vec3(500, 0, 0);
            Assert.Equal(deep, PlanetGeometry.AboveGround(new HillCatalogue(1.8, Tellus), deep, ClearanceKm, out raisedKm));
            Assert.Equal(0, raisedKm);
        }

        [Fact]
        public void AboveGround_LiftsAPointLyingOnTheGround_AndOneWithNoGroundReading()
        {
            double raisedKm;
            Vec3 onGround = PlanetGeometry.AboveGround(new HillCatalogue(0.5, Tellus), Up(Tellus, 0.5), ClearanceKm, out raisedKm);
            Assert.Equal(0.56, Altitude(Tellus, onGround), 6);

            Vec3 unread = PlanetGeometry.AboveGround(new HillCatalogue(null, Tellus), Up(Tellus, 0.5), ClearanceKm, out raisedKm);
            Assert.Equal(0.56, Altitude(Tellus, unread), 6);
            Assert.Equal(ClearanceKm, raisedKm, 6);
        }

        // ---- weighing the hull there -----------------------------------------------------------

        [Fact]
        public void AHullTrimmedAtItsStation_HoldsThere_ButNotOverTheHillsItsBandRunsInto()
        {
            var planets = new HillCatalogue(1.8, Tellus);
            RouteHullProfile hull = TrimmedAt(Tellus, 0.5);

            Assert.True(PlanetRoutePlanner.LiftTwrAt(planets, hull, Up(Tellus, 0.5)) >= MinDryTwr - 1e-6);

            double raisedKm;
            Vec3 spawn = PlanetGeometry.AboveGround(planets, Up(Tellus, 0.5), ClearanceKm, out raisedKm);
            Assert.True(PlanetRoutePlanner.LiftTwrAt(planets, hull, spawn) < 1.0);
        }

        [Fact]
        public void AnEmptyHull_HoldsOverTheSameHills()
        {
            var planets = new HillCatalogue(1.8, Tellus);
            RouteHullProfile hull = TrimmedAt(Tellus, 0.5);
            hull.CargoMassKg = 0;
            double raisedKm;
            Vec3 spawn = PlanetGeometry.AboveGround(planets, Up(Tellus, 0.5), ClearanceKm, out raisedKm);
            Assert.True(PlanetRoutePlanner.LiftTwrAt(planets, hull, spawn) >= 1.0);
        }

        [Fact]
        public void OnAgni_AHullTrimmedAtGroundLevel_CannotHoldAtTheClearance()
        {
            var planets = new HillCatalogue(0.0, Agni);
            RouteHullProfile hull = TrimmedAt(Agni, 0.0);
            double raisedKm;
            Vec3 spawn = PlanetGeometry.AboveGround(planets, Up(Agni, 0.0), ClearanceKm, out raisedKm);
            Assert.Equal(ClearanceKm, Altitude(Agni, spawn), 6);
            // 60 m of Agni's 759 m of air is 7.9% of the density and, between the thruster's 0.3 and 1.0,
            // 11.3% of its thrust; the 5% margin the gate leaves does not cover it.
            Assert.Equal(0.931, PlanetRoutePlanner.LiftTwrAt(planets, hull, spawn), 3);
        }

        [Fact]
        public void LiftTwrAt_IsUnbounded_ForAnUnscannedHull_OrOutOfGravity()
        {
            var planets = new HillCatalogue(1.8, Tellus);
            Assert.True(double.IsPositiveInfinity(PlanetRoutePlanner.LiftTwrAt(planets, RouteHullProfile.Unknown, Up(Tellus, 0.5))));
            Assert.True(double.IsPositiveInfinity(PlanetRoutePlanner.LiftTwrAt(planets, TrimmedAt(Tellus, 0.5), new Vec3(500, 0, 0))));
        }
    }
}
