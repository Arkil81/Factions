using System;
using System.Collections.Generic;
using System.Diagnostics;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// A leg inside one atmosphere is flown over the lowest pass between its ends. Tellus and the
    /// <c>Spadi-Atmo</c> hull are as in <see cref="AtmosphericRouteTests"/>: 30 km to the average
    /// radius, a 4.86 km atmosphere, 576 kN of atmospheric lift on 16,534 kg, which holds 1.05 up to
    /// about 2.4 km. The ground is flat but for a smooth 3.5 km ridge along the great circle x = 0,
    /// cut by one gap around +z, so a leg from +x to -x has exactly one way across that hull can fly.
    /// </summary>
    public class TerrainPassTests
    {
        private static readonly PlanetRecord Tellus = new PlanetRecord
        {
            Id = "tellus", Name = "Tellus", Generator = "Tellus",
            Center = new Vec3(0, 0, 0), SurfaceRadius = 30, AtmosphereRadius = 34.86,
            GravityRadius = 48.785, HasAtmosphere = true,
        };

        private const double MinDryTwr = 1.05;
        private const double SpadiDryMassKg = 16534;
        private const double ClearanceKm = 0.3;
        private const double RidgeKm = 3.5;

        /// <summary>Ground radius along unit <paramref name="d"/>: a Gaussian ridge 1.5 km wide on
        /// the x = 0 great circle, notched to nothing within ~3 km of +z.</summary>
        private static double RidgeGround(Vec3 d, bool gap)
        {
            double offRidgeKm = Math.Asin(Math.Max(-1, Math.Min(1, d.X))) * Tellus.SurfaceRadius;
            double ridge = RidgeKm * Math.Exp(-(offRidgeKm / 1.5) * (offRidgeKm / 1.5));
            if (gap)
            {
                double fromGapKm = Math.Acos(Math.Max(-1, Math.Min(1, d.Z))) * Tellus.SurfaceRadius;
                ridge *= 1 - Math.Exp(-(fromGapKm / 3.0) * (fromGapKm / 3.0));
            }
            return Tellus.SurfaceRadius + ridge;
        }

        /// <summary>SE's gravity shape (as <see cref="AtmosphericRouteTests"/>), plus a ground map
        /// when one is given.</summary>
        private sealed class MappedCatalogue : IPlanetCatalogue, ITerrainCatalogue
        {
            private readonly PlanetRecord[] _planets;
            private readonly TerrainGrid _grid;
            public MappedCatalogue(TerrainGrid grid, params PlanetRecord[] planets) { _grid = grid; _planets = planets; }
            public IEnumerable<PlanetRecord> Planets { get { return _planets; } }

            public double GravityAt(Vec3 posKm)
            {
                double strongest = 0;
                foreach (PlanetRecord p in _planets)
                {
                    double r = posKm.DistanceTo(p.Center);
                    if (r >= p.GravityRadius) continue;
                    double hill = p.SurfaceRadius * 1.0413;
                    strongest = Math.Max(strongest, r <= hill ? 1.0 : Math.Pow(hill / r, 7));
                }
                return strongest;
            }

            public Vec3 NearestSurfacePoint(Vec3 posKm) { return posKm; }
            public Vec3 SurfaceNormal(Vec3 posKm) { return new Vec3(0, 1, 0); }
            public TerrainGrid TerrainFor(PlanetRecord body) { return body != null && body.Id == "tellus" ? _grid : null; }
        }

        private static TerrainGrid Ridge(bool gap, int perEdge = 96)
        {
            return TerrainGrid.Build(Tellus.Center, perEdge, 4, ClearanceKm, d => RidgeGround(d, gap));
        }

        private static ThrustBand Atmospheric(float forceN)
        {
            return new ThrustBand
            {
                ThrusterType = "Atmospheric", ForceMagnitudeN = forceN,
                MinPlanetaryInfluence = 0.3f, MaxPlanetaryInfluence = 1f,
                EffectivenessAtMinInfluence = 0f, EffectivenessAtMaxInfluence = 1f,
                NeedsAtmosphereForInfluence = true,
            };
        }

        private static Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>> Bands()
        {
            return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>
            {
                { ThrustDirection.Down, new List<ThrustBand> { Atmospheric(576000f) } },
                { ThrustDirection.Backward, new List<ThrustBand> { Atmospheric(192000f) } },
            };
        }

        private static RouteHullProfile Spadi(double cargoKg = 0)
        {
            return new RouteHullProfile { ThrustBands = Bands(), DryMassKg = SpadiDryMassKg, CargoMassKg = cargoKg, MinDryTwr = MinDryTwr };
        }

        private sealed class OnePrefab : IPrefabCatalogue
        {
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId) { return Bands(); }
            public double DryMassKg(string prefabId) { return SpadiDryMassKg; }
            public long CargoLiters(string prefabId) { return 10000; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) { return new List<WeaponBand>(); }
            public string GridSize(string prefabId) { return "Large"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new List<string>(); }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        private static Vec3 At(double x, double y, double z, double altitudeKm = 0)
        {
            double len = Math.Sqrt(x * x + y * y + z * z);
            double r = Tellus.SurfaceRadius + altitudeKm;
            return new Vec3(x / len * r, y / len * r, z / len * r);
        }

        private static Vec3 Unit(Vec3 v)
        {
            double len = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            return new Vec3(v.X / len, v.Y / len, v.Z / len);
        }

        // A leg from one side of the ridge to the other, the straight way across it far from the gap.
        private static readonly Vec3 West = At(1, -0.3, -0.2);
        private static readonly Vec3 East = At(-1, -0.3, -0.2);

        /// <summary>The deepest any point of the flown polyline sits under the real ground, km;
        /// negative is clearance. <paramref name="ends"/> picks the climb off the origin and the
        /// descent onto the destination, which stand on their stations' own ground; otherwise
        /// everything between them.</summary>
        private static double DeepestUnderGround(Vec3 from, PlanetRoutePlan plan, Vec3 to, bool gap, bool ends = false)
        {
            var points = new List<Vec3> { from };
            points.AddRange(plan.Waypoints);
            points.Add(to);
            double deepest = double.MinValue;
            for (int i = 0; i < points.Count - 1; i++)
            {
                bool end = i == 0 || i == points.Count - 2;
                if (end != ends) continue;
                for (int s = 1; s < 200; s++)
                {
                    double t = s / 200.0;
                    Vec3 p = new Vec3(points[i].X + (points[i + 1].X - points[i].X) * t,
                                      points[i].Y + (points[i + 1].Y - points[i].Y) * t,
                                      points[i].Z + (points[i + 1].Z - points[i].Z) * t);
                    double under = RidgeGround(Unit(p), gap) - p.DistanceTo(Tellus.Center);
                    deepest = Math.Max(deepest, under);
                }
            }
            return deepest;
        }

        // ---- the grid ------------------------------------------------------------------------

        [Fact]
        public void EveryCell_IsFoundAtItsOwnCentre()
        {
            TerrainGrid grid = TerrainGrid.Build(Tellus.Center, 12, 1, 0, d => 30);
            for (int c = 0; c < grid.CellCount; c++)
                Assert.Equal(c, grid.CellOf(new Vec3(grid.Direction(c).X * 30, grid.Direction(c).Y * 30, grid.Direction(c).Z * 30)));
        }

        [Fact]
        public void Neighbours_AreMutual_AndEveryCellHasAtLeastSeven()
        {
            TerrainGrid grid = TerrainGrid.Build(Tellus.Center, 10, 1, 0, d => 30);
            for (int c = 0; c < grid.CellCount; c++)
            {
                int count = 0;
                for (int k = 0; k < 8; k++)
                {
                    int m = grid.Neighbour(c, k);
                    if (m < 0) continue;
                    count++;
                    bool back = false;
                    for (int j = 0; j < 8; j++) back |= grid.Neighbour(m, j) == c;
                    Assert.True(back, "cell " + c + " lists " + m + " but not the other way round");
                }
                Assert.True(count >= 7, "cell " + c + " has " + count + " neighbours");
            }
        }

        [Fact]
        public void PassGround_IsTheMinimaxOverEveryPath()
        {
            var random = new Random(7);
            TerrainGrid grid = TerrainGrid.Build(Tellus.Center, 6, 1, 0, d => 30 + Hash(d) * 3);

            for (int trial = 0; trial < 300; trial++)
            {
                int a = random.Next(grid.CellCount), b = random.Next(grid.CellCount);
                Vec3 pa = Scale(grid.Direction(a), 30), pb = Scale(grid.Direction(b), 30);
                Assert.Equal(BruteMinimax(grid, a, b), grid.PassGroundKm(pa, pb), 5);
            }
        }

        private static double Hash(Vec3 d)
        {
            double v = Math.Sin(d.X * 12.9898 + d.Y * 78.233 + d.Z * 37.719) * 43758.5453;
            return v - Math.Floor(v);
        }

        private static Vec3 Scale(Vec3 v, double s) { return new Vec3(v.X * s, v.Y * s, v.Z * s); }

        private static double BruteMinimax(TerrainGrid grid, int a, int b)
        {
            var best = new double[grid.CellCount];
            for (int i = 0; i < best.Length; i++) best[i] = double.PositiveInfinity;
            best[a] = grid.GroundKm(a);
            var open = new List<int> { a };
            while (open.Count > 0)
            {
                int pick = 0;
                for (int i = 1; i < open.Count; i++) if (best[open[i]] < best[open[pick]]) pick = i;
                int c = open[pick];
                open.RemoveAt(pick);
                for (int k = 0; k < 8; k++)
                {
                    int m = grid.Neighbour(c, k);
                    if (m < 0) continue;
                    double via = Math.Max(best[c], grid.GroundKm(m));
                    if (via < best[m]) { best[m] = via; open.Add(m); }
                }
            }
            return best[b];
        }

        [Fact]
        public void Pass_FindsTheGap_NotTheRidge()
        {
            TerrainGrid withGap = Ridge(gap: true);
            TerrainGrid walled = Ridge(gap: false);

            double gapPass = withGap.PassGroundKm(West, East) - Tellus.SurfaceRadius;
            double wallPass = walled.PassGroundKm(West, East) - Tellus.SurfaceRadius;

            Assert.True(gapPass < 0.5, "pass through the gap at +" + gapPass.ToString("F3") + " km");
            Assert.True(wallPass > RidgeKm - 0.1, "pass over the wall at +" + wallPass.ToString("F3") + " km");
        }

        [Fact]
        public void Pass_TurnsThroughTheGap_AndCrossesNothingHigher()
        {
            TerrainGrid grid = Ridge(gap: true);
            TerrainPass pass = grid.Pass(West, East);

            Assert.Equal(Unit(West).X, pass.Directions[0].X, 9);
            Assert.Equal(Unit(East).X, pass.Directions[pass.Directions.Count - 1].X, 9);
            bool viaGap = false;
            foreach (Vec3 d in pass.Directions) viaGap |= d.Z > 0.8;
            Assert.True(viaGap, "no turn near +z, the gap");
            for (int i = 0; i < pass.Directions.Count - 1; i++)
            {
                Vec3 u = pass.Directions[i], v = pass.Directions[i + 1];
                double angle = Math.Acos(Math.Max(-1, Math.Min(1, u.X * v.X + u.Y * v.Y + u.Z * v.Z)));
                for (int s = 1; s < 100; s++)
                {
                    Vec3 w = TerrainGrid.Slerp(u, v, angle, s / 100.0);
                    Assert.True(RidgeGround(w, true) <= pass.GroundKm + ClearanceKm,
                        "arc " + i + " crosses ground at +" + (RidgeGround(w, true) - 30).ToString("F3") + " km");
                }
            }
        }

        [Fact]
        public void APathWithMoreTurnsThanAllowed_IsStraightened_OverHigherGround()
        {
            TerrainGrid grid = Ridge(gap: true);
            TerrainPass lowest = grid.Pass(West, East);
            Assert.True(lowest.Directions.Count >= 3, "the fixture's pass turns " + lowest.Directions.Count + " times");

            TerrainPass same = grid.Pass(West, East, lowest.Directions.Count);
            Assert.Equal(lowest.GroundKm, same.GroundKm, 9);
            Assert.Equal(lowest.Directions.Count, same.Directions.Count);

            TerrainPass straight = grid.Pass(West, East, 2);
            Assert.Equal(2, straight.Directions.Count);
            Assert.True(straight.GroundKm - Tellus.SurfaceRadius > RidgeKm - 0.2,
                "straight across at +" + (straight.GroundKm - Tellus.SurfaceRadius).ToString("F3") + " km, under the ridge");
            Assert.Equal(Unit(West).X, straight.Directions[0].X, 9);
            Assert.Equal(Unit(East).X, straight.Directions[1].X, 9);
        }

        [Fact]
        public void RandomGround_FitsEveryBudget_AndLeavesAFittingPathAlone()
        {
            var random = new Random(11);
            TerrainGrid grid = TerrainGrid.Build(Tellus.Center, 16, 1, 0, d => 30 + Hash(d) * 3);

            for (int trial = 0; trial < 120; trial++)
            {
                int a = random.Next(grid.CellCount), b = random.Next(grid.CellCount);
                if (Angle(grid.Direction(a), grid.Direction(b)) > 2.0) continue;
                Vec3 pa = Scale(grid.Direction(a), 30), pb = Scale(grid.Direction(b), 30);
                TerrainPass lowest = grid.Pass(pa, pb);
                for (int max = 2; max <= 5; max++)
                {
                    TerrainPass fitted = grid.Pass(pa, pb, max);
                    Assert.True(fitted.Directions.Count <= Math.Max(max, 2),
                        "pair " + a + "-" + b + ": " + fitted.Directions.Count + " turns allowed " + max);
                    Assert.True(fitted.GroundKm >= lowest.GroundKm - 1e-9);
                    Assert.True(fitted.GroundKm <= grid.MaxGroundKm + TerrainGrid.FitToleranceKm + 1e-9);
                    if (lowest.Directions.Count <= max)
                    {
                        Assert.Equal(lowest.GroundKm, fitted.GroundKm, 9);
                        Assert.Equal(lowest.Directions.Count, fitted.Directions.Count);
                    }
                }
            }
        }

        private static double Angle(Vec3 u, Vec3 v)
        {
            return Math.Acos(Math.Max(-1, Math.Min(1, u.X * v.X + u.Y * v.Y + u.Z * v.Z)));
        }

        // ---- the planner ---------------------------------------------------------------------

        [Fact]
        public void AnAtmosphericHull_FliesThroughTheGap_ClearOfTheGround()
        {
            var planets = new MappedCatalogue(Ridge(gap: true), Tellus);
            PlanetRoutePlan plan = PlanetRoutePlanner.BuildPlan(West, East, planets, Spadi(),
                PlanetRouteOptions.Defaults, "fleet-1");

            Assert.True(plan.IsClear, plan.FailureReason);
            Assert.StartsWith("Tellus:pass@", plan.ProfileSummary);
            Assert.True(plan.Waypoints.Count <= 2 * PlanetRouteOptions.Defaults.MaxWaypoints);
            Assert.True(DeepestUnderGround(West, plan, East, gap: true) < -0.1,
                "the route comes within " + (-DeepestUnderGround(West, plan, East, true)).ToString("F3") + " km of the ground");
            Assert.True(DeepestUnderGround(West, plan, East, gap: true, ends: true) <= 1e-9);
            foreach (Vec3 w in plan.Waypoints)
            {
                double twr = PlanetRoutePlanner.LiftTwrAt(planets, Spadi(), w);
                Assert.True(twr >= MinDryTwr, "waypoint at +" + (w.DistanceTo(Tellus.Center) - 30).ToString("F3") + " km holds " + twr.ToString("F2"));
            }
        }

        [Fact]
        public void WithoutAMap_TheSameHull_CutsThroughTheRidge()
        {
            var planets = new MappedCatalogue(null, Tellus);
            PlanetRoutePlan plan = PlanetRoutePlanner.BuildPlan(West, East, planets, Spadi(),
                PlanetRouteOptions.Defaults, "fleet-1");

            Assert.True(plan.IsClear, plan.FailureReason);
            Assert.Contains("Tellus:band", plan.ProfileSummary);
            Assert.True(DeepestUnderGround(West, plan, East, gap: true) > 0.5);
        }

        [Fact]
        public void AHullThatCannotClearThePass_IsNeverGivenALowArc()
        {
            var planets = new MappedCatalogue(Ridge(gap: false), Tellus);
            PlanetRoutePlan plan = PlanetRoutePlanner.BuildPlan(West, East, planets, Spadi(),
                PlanetRouteOptions.Defaults, "fleet-1");

            Assert.True(plan.IsClear, plan.FailureReason);
            Assert.DoesNotContain(":band", plan.ProfileSummary);
            Assert.DoesNotContain(":low", plan.ProfileSummary);
            Assert.DoesNotContain(":pass", plan.ProfileSummary);
            Assert.Equal("Tellus:lift", plan.PassRefused);
        }

        [Fact]
        public void APassWithMoreTurnsThanTheBudget_IsFlownHigher_NotRefused()
        {
            // 60° apart, either side of the ridge 36 km from the gap: low through the gap is a
            // turn at it, straight is over the ridge.
            Vec3 from = At(0.5, 0.8, 0.3), to = At(-0.5, 0.8, 0.3);
            var planets = new MappedCatalogue(Ridge(gap: true), Tellus);
            PlanetRouteOptions roomy = PlanetRouteOptions.Defaults;
            PlanetRoutePlan low = PlanetRoutePlanner.BuildPlan(from, to, planets, Hydrogen(), roomy, "fleet-1");
            Assert.True(low.IsClear, low.FailureReason);
            Assert.Null(low.PassRefused);
            Assert.True(PassHeightKm(low) < 1.0, "the gap is flown at " + low.ProfileSummary);

            PlanetRouteOptions tight = PlanetRouteOptions.Defaults;
            tight.MaxWaypoints = 1;
            PlanetRoutePlan high = PlanetRoutePlanner.BuildPlan(from, to, planets, Hydrogen(), tight, "fleet-1");

            Assert.True(high.IsClear, high.FailureReason);
            Assert.Null(high.PassRefused);
            Assert.StartsWith("Tellus:pass@", high.ProfileSummary);
            Assert.True(PassHeightKm(high) > PassHeightKm(low),
                high.ProfileSummary + " is no higher than " + low.ProfileSummary);
            Assert.True(high.Waypoints.Count <= 2 * tight.MaxWaypoints);
            Assert.True(PassHeightKm(high) > RidgeKm - 0.2, high.ProfileSummary);
            Assert.True(DeepestUnderGround(from, high, to, gap: true) < -0.1,
                "the route comes within " + (-DeepestUnderGround(from, high, to, true)).ToString("F3") + " km of the ground");
        }

        private static double PassHeightKm(PlanetRoutePlan plan)
        {
            string label = plan.ProfileSummary.Substring(plan.ProfileSummary.IndexOf("pass@", StringComparison.Ordinal) + 5);
            return double.Parse(label.Substring(0, label.IndexOf("km", StringComparison.Ordinal)),
                                System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>A hull whose lift does not fade with the air, so only the turn budget decides.</summary>
        private static RouteHullProfile Hydrogen()
        {
            var band = new ThrustBand
            {
                ThrusterType = "Hydrogen", ForceMagnitudeN = 2000000f,
                MinPlanetaryInfluence = 0f, MaxPlanetaryInfluence = 1f,
                EffectivenessAtMinInfluence = 1f, EffectivenessAtMaxInfluence = 1f,
            };
            return new RouteHullProfile
            {
                ThrustBands = new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>
                {
                    { ThrustDirection.Down, new List<ThrustBand> { band } },
                    { ThrustDirection.Backward, new List<ThrustBand> { band } },
                },
                DryMassKg = SpadiDryMassKg, MinDryTwr = MinDryTwr,
            };
        }

        [Fact]
        public void AFixedShell_IsHonoured_OverThePass()
        {
            var planets = new MappedCatalogue(Ridge(gap: true), Tellus);
            var overrides = new Dictionary<string, double> { { "tellus", 45.0 } };
            PlanetRoutePlan plan = PlanetRoutePlanner.BuildPlan(West, East, planets, Spadi(),
                PlanetRouteOptions.Defaults, "fleet-1", overrides);

            Assert.True(plan.IsClear, plan.FailureReason);
            Assert.Contains("Tellus:forced", plan.ProfileSummary);
        }

        // ---- the dispatch gate and the cargo cap ---------------------------------------------

        [Fact]
        public void TheGate_ReadsLiftAtThePass()
        {
            var cat = new OnePrefab();
            var gap = ShipPool.RouteEnvironment.From(new MappedCatalogue(Ridge(gap: true), Tellus), West, East, MinDryTwr);
            var wall = ShipPool.RouteEnvironment.From(new MappedCatalogue(Ridge(gap: false), Tellus), West, East, MinDryTwr);
            var unmapped = ShipPool.RouteEnvironment.From(new MappedCatalogue(null, Tellus), West, East, MinDryTwr);

            Assert.True(gap.HasPass);
            Assert.True(wall.HasPass);
            Assert.False(unmapped.HasPass);
            Assert.True(ShipPool.IsRouteFeasible(cat, "Spadi-Atmo", gap));
            Assert.False(ShipPool.IsRouteFeasible(cat, "Spadi-Atmo", wall));
            Assert.True(ShipPool.IsRouteFeasible(cat, "Spadi-Atmo", unmapped));

            double atGap = gap.MaxCargoMassKg(cat, "Spadi-Atmo");
            double atEnds = unmapped.MaxCargoMassKg(cat, "Spadi-Atmo");
            Assert.True(atGap > 0 && atGap < atEnds,
                "cargo cap " + atGap.ToString("F0") + " kg at the pass against " + atEnds.ToString("F0") + " kg at the ends");

            // The planner agrees with the cap: loaded just under it the hull flies the pass, just
            // over it the hull has no way across low down.
            var mapped = new MappedCatalogue(Ridge(gap: true), Tellus);
            PlanetRoutePlan under = PlanetRoutePlanner.BuildPlan(West, East, mapped, Spadi(atGap * 0.98),
                PlanetRouteOptions.Defaults, "fleet-1");
            PlanetRoutePlan over = PlanetRoutePlanner.BuildPlan(West, East, mapped, Spadi(atGap * 1.05),
                PlanetRouteOptions.Defaults, "fleet-1");
            Assert.StartsWith("Tellus:pass@", under.ProfileSummary);
            Assert.DoesNotContain(":pass", over.ProfileSummary);
        }

        [Fact]
        public void TheGate_AgreesWithThePlanner_WhenTheWaypointBudgetRaisesThePass()
        {
            var cat = new OnePrefab();
            var mapped = new MappedCatalogue(Ridge(gap: true), Tellus);
            Vec3 from = At(0.5, 0.8, 0.3), to = At(-0.5, 0.8, 0.3);
            double unbudgeted = ShipPool.RouteEnvironment.From(mapped, from, to, MinDryTwr)
                .MaxCargoMassKg(cat, "Spadi-Atmo");

            int checkedBudgets = 0;
            for (int maxWaypoints = 1; maxWaypoints <= 12; maxWaypoints++)
            {
                double capKg = ShipPool.RouteEnvironment.From(mapped, from, to, MinDryTwr, 0, maxWaypoints)
                    .MaxCargoMassKg(cat, "Spadi-Atmo");
                if (capKg <= 100 || capKg >= unbudgeted * 0.98) continue;
                checkedBudgets++;

                PlanetRouteOptions options = PlanetRouteOptions.Defaults;
                options.MaxWaypoints = maxWaypoints;
                PlanetRoutePlan under = PlanetRoutePlanner.BuildPlan(from, to, mapped, Spadi(capKg * 0.98), options, "fleet-1");
                PlanetRoutePlan over = PlanetRoutePlanner.BuildPlan(from, to, mapped, Spadi(capKg * 1.05), options, "fleet-1");
                Assert.True(under.ProfileSummary != null && under.ProfileSummary.StartsWith("Tellus:pass@"),
                    maxWaypoints + " waypoints, " + capKg.ToString("F0") + " kg cap: " + under.ProfileSummary
                    + " refused=" + under.PassRefused);
                Assert.Equal("Tellus:lift", over.PassRefused);
            }
            // The budget has to bind somewhere in the range, or this test proves nothing.
            Assert.True(checkedBudgets > 0, "no budget lowered the " + unbudgeted.ToString("F0") + " kg cap");
        }

        [Fact]
        public void APassAboveTheAtmosphere_HasNoAir()
        {
            var agni = new PlanetRecord
            {
                Id = "tellus", Name = "Agni", Center = new Vec3(0, 0, 0), SurfaceRadius = 30, AtmosphereRadius = 30.76,
                GravityRadius = 48.785, HasAtmosphere = true,
            };
            TerrainGrid grid = TerrainGrid.Build(agni.Center, 48, 2, ClearanceKm, d => RidgeGround(d, false));
            var env = ShipPool.RouteEnvironment.From(new MappedCatalogue(grid, agni), West, East, MinDryTwr);

            Assert.True(env.HasPass);
            Assert.False(env.PassInAtmosphere);
            Assert.Equal(0.0, env.PassAirDensity);
            Assert.False(ShipPool.IsRouteFeasible(new OnePrefab(), "Spadi-Atmo", env));
        }

        // ---- cost ----------------------------------------------------------------------------

        [Fact]
        public void ATellusSizedMap_AnswersPassesQuickly()
        {
            var random = new Random(11);
            var watch = Stopwatch.StartNew();
            TerrainGrid grid = TerrainGrid.Build(Tellus.Center, 96, 2, ClearanceKm, d => 30 + 1.8 * Hash(new Vec3(
                Math.Round(d.X * 40) / 40, Math.Round(d.Y * 40) / 40, Math.Round(d.Z * 40) / 40)));
            long buildMs = watch.ElapsedMilliseconds;

            watch.Restart();
            for (int i = 0; i < 2000; i++)
                grid.PassGroundKm(Scale(RandomUnit(random), 30), Scale(RandomUnit(random), 30));
            long gateMs = watch.ElapsedMilliseconds;

            watch.Restart();
            for (int i = 0; i < 20; i++)
                grid.Pass(Scale(RandomUnit(random), 30), Scale(RandomUnit(random), 30));
            long pathMs = watch.ElapsedMilliseconds;

            Assert.True(gateMs < 2000 && pathMs < 10000,
                "build " + buildMs + " ms, 2000 pass heights " + gateMs + " ms, 20 paths " + pathMs + " ms");
        }

        private static Vec3 RandomUnit(Random random)
        {
            Vec3 v = new Vec3(random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1, random.NextDouble() * 2 - 1);
            return Unit(v);
        }
    }
}
