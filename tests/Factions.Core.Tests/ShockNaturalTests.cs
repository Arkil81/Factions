using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks, slice 9: the natural set. The zone scope and its per-beat node set, the
    /// <see cref="ShockChannel.MineRate"/> seam at a Mine trip's drill rate, the
    /// <see cref="ShockChannel.FarmYield"/> seam at a Farm's crop output, the ownerless
    /// <see cref="ShockChannel.TransitHazard"/> in route pricing, and the solar storm, meteor shower and
    /// blight rows: identity when dry or idle, movement only when armed, zone matching, preconditions,
    /// projections and dry purity (docs/world-shocks.md, Natural).</summary>
    public class ShockNaturalTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);

        // ---- engines ----

        private static FactionTuning Tuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ShockWarmupDays = 0;
            return t;
        }

        private static ShockEngine Dry(FactionTuning t)
        {
            var e = new ShockEngine();
            e.Load(null, t, 4242);
            return e;
        }

        private static ShockEngine Armed(FactionTuning t)
        {
            var e = new ShockEngine();
            e.Load(new ShocksDoc { Mode = ShockMode.Armed }, t, 4242);
            return e;
        }

        private static void Drive(ShockEngine e, WorldModel world, List<FactionState> states, FactionTuning t, double hours)
        {
            var inputs = new ShockInputs();
            int ticks = (int)Math.Round(hours * 12);
            for (int i = 0; i < ticks; i++)
            {
                world.UtcNow = world.UtcNow + Tick;
                e.Step(states, world, t, inputs);
            }
        }

        private static ShockActiveDoc Force(ShockEngine e, ShockKind kind, List<FactionState> states, WorldModel world, FactionTuning t,
                                            double magnitude = 1.0, double? hours = null)
        {
            ShockActiveDoc a;
            string refusal = e.Force(kind, null, magnitude, hours, states, world, t, out a);
            Assert.True(refusal == null, refusal);
            return a;
        }

        /// <summary>A table armed with one factor per entry, matched to nodes by <paramref name="nodeZones"/>.</summary>
        private static WorldModifiers Table(Dictionary<string, string> nodeZones, params ShockModifierValue[] values)
        {
            var m = new WorldModifiers();
            m.Rebuild(values);
            m.SetArmed(true);
            m.SetNodeZones(nodeZones);
            return m;
        }

        private static SpatialNode Owned(WorldModel w, string id, string owner, Vec3 pos, string planet = null)
        {
            SpatialNode n = w.Graph.Add(pos, 0.5, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 0.8;
            if (planet != null) { n.PlanetId = planet; n.Zone = NodeZone.Surface; }
            return n;
        }

        // ---- zones ----

        [Fact]
        public void Zones_ANodeIsInItsBodysZoneOrInOpenSpace()
        {
            Assert.Equal(ShockZones.Open, ShockZones.Of(new SpatialNode { Id = "a", Zone = NodeZone.DeepSpace }));
            Assert.Equal(ShockZones.Open, ShockZones.Of(new SpatialNode { Id = "b", Zone = NodeZone.DeepSpace, PlanetId = "P1" }));
            Assert.Equal(ShockZones.Open, ShockZones.Of(new SpatialNode { Id = "c", Zone = NodeZone.Surface }));
            Assert.Equal("P1", ShockZones.Of(new SpatialNode { Id = "d", Zone = NodeZone.Surface, PlanetId = "P1" }));
            Assert.Equal("P1", ShockZones.Of(new SpatialNode { Id = "e", Zone = NodeZone.Orbit, PlanetId = "P1" }));
            Assert.Null(ShockZones.Of(null));

            var n = new SpatialNode { Id = "N1", OwnerFactionTag = "ALFA", PlanetId = "P1", Zone = NodeZone.Orbit };
            Assert.True(ShockZones.Contains(ShockScope.Zone("P1"), n));
            Assert.False(ShockZones.Contains(ShockScope.Zone(ShockZones.Open), n));
            Assert.True(ShockZones.Contains(ShockScope.Body("P1"), n));
            Assert.True(ShockZones.Contains(ShockScope.Faction("ALFA"), n));
            Assert.True(ShockZones.Contains(ShockScope.Node("N1"), n));
            Assert.False(ShockZones.Contains(ShockScope.World, n));
            Assert.False(ShockZones.Contains(ShockScope.Item("P1"), n));
        }

        [Fact]
        public void Zones_APointIsInTheZoneTheWorldWouldPlaceANodeIn()
        {
            WorldModel w = TestSupport.World();
            Assert.Equal(ShockZones.Open, ShockZones.At(w, new Vec3(0, 0, 0)));
            w.Planets = new StaticPlanetCatalogue(new[]
            {
                new PlanetRecord { Id = "P1", Center = new Vec3(1000, 0, 0), SurfaceRadius = 60, GravityRadius = 120 },
            });
            Assert.Equal("P1", ShockZones.At(w, new Vec3(1000, 0, 0)));
            Assert.Equal("P1", ShockZones.At(w, new Vec3(1100, 0, 0)));
            Assert.Equal(ShockZones.Open, ShockZones.At(w, new Vec3(1300, 0, 0)));
            Assert.Equal(ShockZones.Open, ShockZones.At(null, new Vec3(1000, 0, 0)));
        }

        [Fact]
        public void Zones_TheNodeSetIsBuiltPerBeat_OnlyWhileAZoneShockIsLive()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = StormWorld(out states, t);

            // Dry: a storm runs and no node set exists.
            ShockEngine dry = Dry(t);
            dry.Attach(world);
            ShockActiveDoc d = Force(dry, ShockKind.SolarStorm, states, world, t, 1.0, 24);
            Assert.Equal("zone:open", d.Scope.ToScope().ToString());
            Drive(dry, world, states, t, 3);
            Assert.False(dry.Modifiers.HasNodeZones);
            Assert.Null(dry.Modifiers.ZoneOfNode("O1"));

            // Armed: the open nodes are matched, the body's are not.
            ShockEngine armed = Armed(t);
            armed.Attach(world);
            Force(armed, ShockKind.SolarStorm, states, world, t, 1.0, 24);
            Drive(armed, world, states, t, 3);
            Assert.True(armed.Modifiers.HasNodeZones);
            Assert.Equal(ShockZones.Open, armed.Modifiers.ZoneOfNode("O1"));
            Assert.Null(armed.Modifiers.ZoneOfNode("P1-A"));
            Assert.Equal(0.4, armed.Modifiers.AtNode(ShockChannel.MineRate, world.Graph.Nodes["O1"]), 9);
            Assert.Equal(1.0, armed.Modifiers.AtNode(ShockChannel.MineRate, world.Graph.Nodes["P1-A"]));

            // A node added between beats is matched on the next beat.
            Owned(world, "O9", "ALFA", new Vec3(5000, 0, 0));
            Assert.Null(armed.Modifiers.ZoneOfNode("O9"));
            Drive(armed, world, states, t, 0.5);
            Assert.Equal(ShockZones.Open, armed.Modifiers.ZoneOfNode("O9"));

            // Cancelled to identity: the set is cleared with the table.
            ShockCancelResult cancelled;
            Assert.Null(armed.Cancel("all", true, world.UtcNow, t, out cancelled));
            Drive(armed, world, states, t, 0.1);
            Assert.False(armed.Modifiers.HasNodeZones);
            Assert.Equal(1.0, armed.Modifiers.AtNode(ShockChannel.MineRate, world.Graph.Nodes["O1"]));
        }

        [Fact]
        public void AtNode_StacksOwnerBodyAndZone_AndClampsToTheBand()
        {
            var n = new SpatialNode { Id = "N1", OwnerFactionTag = "ALFA", PlanetId = "P1", Zone = NodeZone.Surface };
            WorldModifiers m = Table(new Dictionary<string, string> { { "N1", "P1" } },
                new ShockModifierValue(ShockChannel.MineRate, ShockScope.Zone("P1"), 0.5),
                new ShockModifierValue(ShockChannel.MineRate, ShockScope.Body("P1"), 0.8),
                new ShockModifierValue(ShockChannel.MineRate, ShockScope.Faction("ALFA"), 0.5));
            Assert.Equal(0.25, m.AtNode(ShockChannel.MineRate, n), 12);          // 0.2 clamped to 0.25
            Assert.Equal(1.0, m.AtNode(ShockChannel.FarmYield, n));
            Assert.Equal(1.0, m.AtNode(ShockChannel.MineRate, new SpatialNode { Id = "N2", OwnerFactionTag = "BRAV" }));
            m.SetArmed(false);
            Assert.Equal(1.0, m.AtNode(ShockChannel.MineRate, n));
            Assert.False(m.Has(ShockChannel.MineRate));
        }

        // ---- the mine seam ----

        private sealed class DrillCat : IPrefabCatalogue
        {
            public bool HasPrefab(string prefabId) => true;
            public long CargoLiters(string prefabId) => 500_000;
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public double Dps(string prefabId) => 0;
            public double DryMassKg(string prefabId) => 0;
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId) => null;
            public string GridSize(string prefabId) => "Small";
            public long Cost(string prefabId) => 0;
            public string FactionHint(string prefabId) => "All";
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) => new WeaponBand[0];
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) => new string[0];
            public IEnumerable<string> AllPrefabIds => new[] { "Drill" };
            public double DrillYieldScore(string prefabId) => 1000;
            public IReadOnlyList<string> RolesFor(string prefabId) => new[] { "Mine", "Haul" };
        }

        private sealed class UnitVolumes : IItemVolumeCatalogue
        {
            public double VolumeLitersPerUnit(string subTypeId) => 1.0;
        }

        /// <summary>One Mine dispatch from a deep-space deposit; returns the dwell it was priced at.
        /// <paramref name="engine"/>, when given, is attached and stepped for <paramref name="hours"/> after
        /// <paramref name="kind"/> is forced, before the dispatch.</summary>
        private static double MineDwell(ShockEngine engine, ShockKind kind, double hours)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            world.PrefabCatalogue = new DrillCat();
            var st = new FactionState { Tag = "F" };
            var states = new List<FactionState> { st };
            SpatialNode ore = Owned(world, "Ore", "F", new Vec3(0, 0, 0));
            ore.HoldStrength = 1.0;
            ore.Deposit = new NodeDeposit();
            ore.Deposit.Entries.Add(new DepositEntry("Iron", 1.0, 100.0));
            ore.Richness = 1.0;
            ore.ShipStock["Drill"] = 1;
            SpatialNode smelter = Owned(world, "Smelter", "F", new Vec3(1, 0, 0));
            smelter.HoldStrength = 1.0;
            smelter.DemandHistory["Ore:Iron"] = 1e9;
            FactionTuning t = TestSupport.Tuning();
            t.ShockWarmupDays = 0;
            if (engine != null)
            {
                engine.Attach(world);
                if (kind != ShockKind.None) Force(engine, kind, states, world, t, 1.0, 24);
                Drive(engine, world, states, t, hours);
            }
            new OperationsManager(itemVolumes: new UnitVolumes()).Tick(states, world, t, new List<string>());
            for (int i = 0; i < st.PendingFleets.Count; i++)
            {
                PendingFleetAction f = st.PendingFleets[i];
                if (f.Kind == ActionKind.Mine) return (f.EstimatedArrivalUtc - f.DepartedUtc).TotalSeconds;
            }
            return 0;
        }

        [Fact]
        public void MineSeam_IsIdentityDryAndIdle_AndSlowsTheDrillWhenArmed()
        {
            double baseline = MineDwell(null, ShockKind.None, 0);
            Assert.True(baseline > 0, "the fixture must dispatch a Mine");
            Assert.Equal(baseline, MineDwell(Dry(Tuning()), ShockKind.SolarStorm, 3));
            Assert.Equal(baseline, MineDwell(Armed(Tuning()), ShockKind.None, 3));

            // A storm on the plateau: the rate falls to 0.4 of itself, so the same hold takes 2.5 times as long.
            double stormed = MineDwell(Armed(Tuning()), ShockKind.SolarStorm, 3);
            Assert.Equal(2.5, stormed / baseline, 6);
            // Meteor showers lay the same levers.
            Assert.Equal(stormed, MineDwell(Armed(Tuning()), ShockKind.MeteorShower, 3));
        }

        // ---- the farm seam ----

        private sealed class OneBody : IPlanetCatalogue
        {
            private readonly PlanetRecord _body;
            internal OneBody(PlanetRecord body) { _body = body; }
            public IEnumerable<PlanetRecord> Planets { get { yield return _body; } }
            public double GravityAt(Vec3 posKm) { return 0; }
            public Vec3 NearestSurfacePoint(Vec3 posKm) { return posKm; }
            public Vec3 SurfaceNormal(Vec3 posKm) { return new Vec3(0, 1, 0); }
        }

        private sealed class ScarceOracle : IPriceOracle
        {
            public bool TryGetMeasuredTargetStock(string nodeId, string inventoryKey, out long target) { target = 0; return false; }
            public double ScarcityMultiplier(string nodeId, string inventoryKey) { return 2.0; }
            public bool TryGetReferenceStock(string nodeId, ItemKind kind, out long reference) { reference = 100; return true; }
            public bool TryGetReferenceStock(string nodeId, string inventoryKey, out long reference) { reference = 100; return true; }
        }

        private static ConversionRecipe FarmRecipe(string seed)
        {
            return new ConversionRecipe
            {
                BlueprintId = FarmCrops.RecipePrefix + "LargeBlockFarmPlot/" + seed,
                TimeSecs = 1f,
                Inputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Ore", SubTypeId = "Ice", Amount = 10 } },
                Outputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_ConsumableItem", SubTypeId = seed, Amount = 1.5 } },
            };
        }

        /// <summary>Two Farms on P1 where Fruit grows wild, run for two production ticks; returns the Fruit
        /// held at N1 and the ice drawn there. <paramref name="engine"/>, when given, is attached and stepped
        /// for <paramref name="hours"/> after <paramref name="kind"/> is forced.</summary>
        private static long FarmFruit(ShockEngine engine, ShockKind kind, double hours, out long iceDrawn)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 10, 14, 0, 0, 0, DateTimeKind.Utc);
            world.Planets = new OneBody(new PlanetRecord { Id = "P1", Generator = "Test", NativeCrops = new[] { "Fruit" } });
            var states = new List<FactionState> { new FactionState { Tag = "F" } };
            SpatialNode node = null;
            foreach (string id in new[] { "N1", "N2", "N3" })
            {
                SpatialNode n = Owned(world, id, "F", new Vec3(id == "N1" ? 0 : id == "N2" ? 10 : 20, 0, 0), "P1");
                n.HoldStrength = 1.0;
                n.StableStationId = 1;
                if (id == "N3") continue;
                n.Capabilities[NodeCapabilityKind.Farm] = 1;
                n.Inventory["Ore:Ice"] = 1000;
                if (node == null) node = n;
            }
            FactionTuning t = world.Tuning;
            t.ShockWarmupDays = 0;
            if (engine != null)
            {
                engine.Attach(world);
                if (kind != ShockKind.None) Force(engine, kind, states, world, t, 1.0, 48);
                Drive(engine, world, states, t, hours);
            }
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F", Kind = "Item:Fruit", NodeId = "N1",
                Quantity = 100000, ExpiresUtc = world.UtcNow.AddHours(1),
            });
            var recipes = new Dictionary<NodeCapabilityKind, List<ConversionRecipe>>
            {
                { NodeCapabilityKind.Farm, new List<ConversionRecipe> { FarmRecipe("Fruit") } },
            };
            var manager = new ProductionManager(recipes, null, new ScarceOracle());
            var log = new List<string>();
            manager.Tick(states, world, t, log);
            world.UtcNow = world.UtcNow.AddSeconds(30);
            manager.Tick(states, world, t, log);
            long fruit, ice, reserved;
            node.Inventory.TryGetValue("Fruit", out fruit);
            node.Inventory.TryGetValue("Ore:Ice", out ice);
            node.ReservedInventory.TryGetValue("Ore:Ice", out reserved);
            iceDrawn = 1000 - ice - reserved;
            return fruit;
        }

        [Fact]
        public void FarmSeam_IsIdentityDryAndIdle_AndCutsTheHarvestWhenArmed()
        {
            long ice0, ice;
            long baseline = FarmFruit(null, ShockKind.None, 0, out ice0);
            Assert.True(baseline >= 20, "the fixture must harvest enough to show a cut: " + baseline);
            Assert.Equal(baseline, FarmFruit(Dry(Tuning()), ShockKind.Blight, 13, out ice));
            Assert.Equal(ice0, ice);
            Assert.Equal(baseline, FarmFruit(Armed(Tuning()), ShockKind.None, 13, out ice));
            // A storm is armed and live and lays nothing on a farm.
            Assert.Equal(baseline, FarmFruit(Armed(Tuning()), ShockKind.SolarStorm, 3, out ice));

            // A blight on the plateau: 0.3 of the harvest, from the same ice.
            long blighted = FarmFruit(Armed(Tuning()), ShockKind.Blight, 13, out ice);
            Assert.Equal(ice0, ice);
            Assert.InRange(blighted, (long)Math.Floor(baseline * 0.3) - 1, (long)Math.Ceiling(baseline * 0.3) + 1);
            Assert.True(blighted < baseline);
        }

        // ---- the transit hazard ----

        private const string Hydrogen = "Gas:Hydrogen";

        private sealed class HaulCat : IPrefabCatalogue, IFuelPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return prefabId == "Hauler" ? 1000000 : 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return prefabId == "Hauler" ? 50000 : 80000; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                if (prefabId == "Picket") return new[] { new WeaponBand { Dps = 500f, RangeM = 800 } };
                return new WeaponBand[0];
            }
            public string GridSize(string prefabId) { return "Large"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public double DrillYieldScore(string prefabId) { return 0; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                var bands = new List<ThrustBand>
                {
                    new ThrustBand
                    {
                        ThrusterType = "Hydrogen", ForceMagnitudeN = 7.2e6f,
                        EffectivenessAtMinInfluence = 1, EffectivenessAtMaxInfluence = 1,
                        MaxPowerMw = 7.5f, FuelId = Hydrogen, FuelEfficiency = 1f,
                        FuelEnergyDensityMwhPerL = 0.001556f,
                    }
                };
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>
                {
                    { ThrustDirection.Forward, bands }, { ThrustDirection.Backward, bands }, { ThrustDirection.Down, bands },
                };
            }
            public double DryMassKg(string prefabId) { return prefabId == "Hauler" ? 1.0e6 : 5.0e5; }
            public FuelManifest FuelManifest(string prefabId)
            {
                return new FuelManifest { HasFuelData = true, ReactorFuelKey = "Ingot:Uranium", ReactorFuelCapacityKg = 100 };
            }
        }

        private sealed class FlatPrices : IItemPriceCatalogue
        {
            public long BasePrice(string subTypeId) { return 3; }
        }

        /// <summary>ENM holds S (0,0,0) and D (300,0,0); DEF holds X (150,0,0) between them with a 500 DPS
        /// picket, at <paramref name="relation"/>. All three stand in open space unless
        /// <paramref name="planets"/> puts a body on the route.</summary>
        private static WorldModel TransitWorld(out List<FactionState> states, double relation = -0.6, PlanetRecord[] planets = null)
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            w.FleetTrespassOn = true;
            w.Tuning.FleetSpeedKmPerMin = 10;
            w.Tuning.FleetSpeedMinKmPerMin = 10;
            w.Tuning.ShockWarmupDays = 0;
            w.Planets = new StaticPlanetCatalogue(planets ?? new PlanetRecord[0]);
            w.PrefabCatalogue = new HaulCat();
            w.PriceCatalogue = new FlatPrices();
            Owned(w, "S", "ENM", new Vec3(0, 0, 0)).Radius = 20;
            Owned(w, "D", "ENM", new Vec3(300, 0, 0)).Radius = 20;
            SpatialNode x = Owned(w, "X", "DEF", new Vec3(150, 0, 0));
            x.Radius = 20;
            x.HoldStrength = 0.9;
            x.ShipStock["Picket"] = 1;
            var def = new FactionState { Tag = "DEF", RngSeed = 1 };
            var enm = new FactionState { Tag = "ENM", RngSeed = 1 };
            def.Relations["ENM"] = relation;
            enm.Relations["DEF"] = relation;
            states = new List<FactionState> { def, enm };
            w.TransitStates = states;
            return w;
        }

        private static PendingFleetAction Convoy(WorldModel w)
        {
            SpatialNode a = w.Graph.Nodes["S"], b = w.Graph.Nodes["D"];
            return new PendingFleetAction
            {
                Kind = ActionKind.Trade, ActorTag = "ENM", TargetTag = "OTH", FleetId = "T1",
                OriginNodeId = a.Id, TargetNodeId = b.Id, OriginPosKm = a.Position, TargetPosKm = b.Position,
                DepartedUtc = w.UtcNow, EstimatedArrivalUtc = w.UtcNow.AddMinutes(30),
                ShipPrefabId = "Hauler", ConvoySize = 1, LastResolvedSegment = -1,
                Cargo = new Dictionary<string, long> { { "Ingot:Iron", 1000 } },
                CargoValue = 100000,
            };
        }

        private static List<TransitRisk.Crossing> Assess(WorldModel w)
        {
            var line = new List<Vec3> { w.Graph.Nodes["S"].Position, w.Graph.Nodes["D"].Position };
            return TransitRisk.Assess(w, w.Tuning, Convoy(w), line, w.Tuning.TransitTimeMins(w.ZonesFor(line)));
        }

        private static TransitPlanner.LegPlan PlanLeg(WorldModel w)
        {
            PendingFleetAction c = Convoy(w);
            PlanetRoutePlan direct = PlanetRoutePlanner.BuildPlan(c.OriginPosKm, c.TargetPosKm, w.Planets,
                RouteHullProfile.Unknown, PlanetRouteOptions.FromTuning(w.Tuning), "k");
            return TransitPlanner.PlanLeg(w, w.Tuning, c, RouteHullProfile.Unknown, c.OriginPosKm, c.TargetPosKm, direct, "k");
        }

        /// <summary>Every field of every stay, and the price, as one string: equal strings are the same
        /// assessment.</summary>
        private static string Read(WorldModel w, List<TransitRisk.Crossing> cs)
        {
            var parts = cs.Select(c => string.Join(",", c.OwnerTag ?? "-", c.NodeId ?? "-", c.RegionKey ?? "-",
                c.Km.ToString("R"), c.Seconds.ToString("R"), c.ShadowSeconds.ToString("R"), c.Caught.ToString(),
                c.CatcherDps.ToString("R"), c.Hazard.ToString("R"), c.Exposure.ToString("R"))).ToList();
            parts.Add(TransitRisk.RiskCredits(cs, 100000, 50000, 0, w.Tuning).ToString("R"));
            return string.Join("|", parts);
        }

        private static string ReadPlan(TransitPlanner.LegPlan p)
        {
            return string.Join(",", p.Pick.ToString(), p.Cost.ToString("R"), p.RiskCredits.ToString("R"),
                p.DetourCredits.ToString("R"), p.DetourLabel ?? "-", p.Route.Waypoints.Count.ToString());
        }

        [Fact]
        public void TransitHazard_IsExactIdentity_WhenDry_Idle_OrLiveOnlyElsewhere()
        {
            List<FactionState> states;
            WorldModel w = TransitWorld(out states);
            string baseline = Read(w, Assess(w));
            string plan = ReadPlan(PlanLeg(w));
            Assert.Contains("DEF,X", baseline);

            // A dry engine with a storm on its plateau over the whole route.
            ShockEngine dry = Dry(w.Tuning);
            dry.Attach(w);
            Assert.Equal("zone:open", Force(dry, ShockKind.SolarStorm, states, w, w.Tuning, 1.0, 24).Scope.ToScope().ToString());
            Drive(dry, w, states, w.Tuning, 3);
            Assert.Equal(baseline, Read(w, Assess(w)));
            Assert.Equal(plan, ReadPlan(PlanLeg(w)));

            // An armed engine with nothing running.
            ShockEngine armed = Armed(w.Tuning);
            armed.Attach(w);
            Drive(armed, w, states, w.Tuning, 1);
            Assert.Equal(baseline, Read(w, Assess(w)));
            Assert.Equal(plan, ReadPlan(PlanLeg(w)));

            // A live hazard on a zone the route never enters: the hazard pass runs and changes nothing.
            w.Modifiers = Table(new Dictionary<string, string> { { "FAR", "P9" } },
                new ShockModifierValue(ShockChannel.TransitHazard, ShockScope.Zone("P9"), 2.5));
            Assert.True(w.Modifiers.Has(ShockChannel.TransitHazard));
            Assert.Equal(baseline, Read(w, Assess(w)));
            Assert.Equal(plan, ReadPlan(PlanLeg(w)));
        }

        [Fact]
        public void TransitHazard_RaisesTheCatchOddsAndAddsAnOwnerlessStay_WhenArmed()
        {
            List<FactionState> states;
            WorldModel w = TransitWorld(out states);
            FactionTuning t = w.Tuning;
            double baseRisk = TransitRisk.RiskCredits(Assess(w), 100000, 50000, 0, t);

            ShockEngine armed = Armed(t);
            armed.Attach(w);
            ShockActiveDoc a = Force(armed, ShockKind.SolarStorm, states, w, t, 1.0, 24);
            Drive(armed, w, states, t, 3);
            double h = a.Projection.Modifiers.Single(m => m.Channel == ShockChannel.TransitHazard).Peak;
            Assert.Equal(2.5, h, 9);

            List<TransitRisk.Crossing> cs = Assess(w);
            Assert.Equal(2, cs.Count);
            TransitRisk.Crossing owned = cs.Single(c => c.OwnerTag == "DEF");
            TransitRisk.Crossing storm = cs.Single(c => c.OwnerTag == null);
            Assert.Equal(h, owned.Hazard, 9);
            Assert.Equal(0.0, owned.Exposure);
            Assert.True(storm.Caught);
            Assert.Equal(h, storm.Hazard, 9);
            Assert.Equal(1.0, storm.Exposure, 9);
            Assert.Equal(300.0, storm.Km, 6);
            Assert.Null(storm.NodeId);

            double weak = t.RaidLootFraction * 100000 + t.ConvoyWeakHullLossChance * 50000;
            double ownedLoss = Math.Min(1.0, t.TransitCatchOdds * h) * weak;
            double stormLoss = Math.Min(1.0, t.TransitCatchOdds * (h - 1)) * weak;
            Assert.Equal(ownedLoss, TransitRisk.LossCredits(owned, 100000, 50000, 0, t), 6);
            Assert.Equal(stormLoss, TransitRisk.LossCredits(storm, 100000, 50000, 0, t), 6);
            // A convoy's guns do not answer a storm.
            Assert.Equal(stormLoss, TransitRisk.LossCredits(storm, 100000, 50000, 1e9, t), 6);
            double risk = TransitRisk.RiskCredits(cs, 100000, 50000, 0, t);
            Assert.Equal(Math.Min(150000, ownedLoss + stormLoss), risk, 6);
            Assert.True(risk > baseRisk);
        }

        [Fact]
        public void TransitHazard_PricesARouteNobodyOwns_AndExposureIsTheShareInsideTheZone()
        {
            // A neutral owner: the route costs nothing today.
            List<FactionState> states;
            WorldModel w = TransitWorld(out states, relation: 0.0,
                planets: new[] { new PlanetRecord { Id = "P1", Center = new Vec3(150, 0, 0), SurfaceRadius = 20, GravityRadius = 50 } });
            FactionTuning t = w.Tuning;
            Assert.Empty(Assess(w));
            Assert.Equal(TransitPlanner.Pick.None, PlanLeg(w).Pick);

            // A hazard near P1: the 100 km of the route inside its well become one ownerless stay.
            w.Modifiers = Table(null, new ShockModifierValue(ShockChannel.TransitHazard, ShockScope.Zone("P1"), 2.0));
            TransitRisk.Crossing storm = Assert.Single(Assess(w));
            Assert.Null(storm.OwnerTag);
            Assert.Equal(2.0, storm.Hazard, 9);
            Assert.InRange(storm.Km, 95.0, 105.0);
            Assert.InRange(storm.Exposure, 0.31, 0.35);
            double expected = Math.Min(1.0, t.TransitCatchOdds) * storm.Exposure
                              * (t.RaidLootFraction * 100000 + t.ConvoyWeakHullLossChance * 50000);
            Assert.Equal(expected, TransitRisk.RiskCredits(new[] { storm }, 100000, 50000, 0, t), 6);

            // A hazard on open space instead covers the rest of the route.
            w.Modifiers = Table(null, new ShockModifierValue(ShockChannel.TransitHazard, ShockScope.Zone(ShockZones.Open), 2.0));
            Assert.InRange(Assert.Single(Assess(w)).Exposure, 0.65, 0.69);

            // The planner accepts the route at that price: there is no node to detour around.
            TransitPlanner.LegPlan plan = PlanLeg(w);
            Assert.Equal(TransitPlanner.Pick.Accept, plan.Pick);
            Assert.True(plan.Cost > 0);
            Assert.Equal(plan.RiskCredits, plan.Cost);
            Assert.Contains(" enemy=- ", TransitPlanner.FormatLeg(Convoy(w), plan, 0, t, w.PrefabCatalogue));
        }

        // ---- preconditions ----

        /// <summary>ALFA holds O1..O4 in open space; BRAV holds P1-A and P1-B on body P1.</summary>
        private static WorldModel StormWorld(out List<FactionState> states, FactionTuning t)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.UtcNow = T0;
            w.Planets = new StaticPlanetCatalogue(new[]
            {
                new PlanetRecord { Id = "P1", Center = new Vec3(0, 5000, 0), SurfaceRadius = 60, GravityRadius = 120 },
            });
            for (int i = 1; i <= 4; i++) Owned(w, "O" + i, "ALFA", new Vec3(i * 100.0, 0, 0));
            Owned(w, "P1-A", "BRAV", new Vec3(0, 5000, 0), "P1");
            Owned(w, "P1-B", "BRAV", new Vec3(10, 5000, 0), "P1");
            states = new List<FactionState>
            {
                new FactionState { Tag = "ALFA", PersonalityId = "settler" },
                new FactionState { Tag = "BRAV", PersonalityId = "settler" },
            };
            return w;
        }

        private static ShockKindEvaluation Eval(ShockKind kind, List<FactionState> states, WorldModel world, FactionTuning t)
        {
            return Dry(t).Evaluate(states, world, t).Kinds.Single(k => k.Definition.Kind == kind);
        }

        [Fact]
        public void Storm_FallsOnTheBusiestZone_AndNeedsThreeOwnedNodesThere()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel w = StormWorld(out states, t);
            foreach (ShockKind k in new[] { ShockKind.SolarStorm, ShockKind.MeteorShower })
            {
                ShockKindEvaluation ke = Eval(k, states, w, t);
                Assert.Null(ke.Refusal);
                Assert.StartsWith("zone=open,owned=4", ke.Best.Cause);
                Assert.Equal("zone:open", ke.Best.Plan.Scope.Value.ToString());
                Assert.Null(ke.Best.Target);
            }

            // Busier near P1: three more BRAV nodes and a convoy out of P1-A.
            for (int i = 0; i < 3; i++) Owned(w, "P1-" + i, "BRAV", new Vec3(20 + i, 5000, 0), "P1");
            states[1].PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Trade, ActorTag = "BRAV", OriginNodeId = "P1-A", TargetNodeId = "O1", ShipPrefabId = "Hauler", ConvoySize = 1 });
            ShockKindEvaluation busy = Eval(ShockKind.SolarStorm, states, w, t);
            Assert.Equal("zone:P1", busy.Best.Plan.Scope.Value.ToString());
            Assert.Contains("convoys=1", busy.Best.Cause);

            // Two owned nodes anywhere: refused.
            WorldModel thin = TestSupport.World();
            thin.Tuning = t;
            thin.UtcNow = T0;
            Owned(thin, "O1", "ALFA", new Vec3(0, 0, 0));
            Owned(thin, "O2", "ALFA", new Vec3(100, 0, 0));
            ShockKindEvaluation refused = Eval(ShockKind.SolarStorm, states.Take(1).ToList(), thin, t);
            Assert.Equal("precondition", refused.Refusal);
            Assert.Contains("owned=2", refused.RefusalDetail);
        }

        /// <summary>Farms owned by ALFA: on P1 (Fruit wild), on P2 (Grain wild), and in deep space holding
        /// Grain seed, each as <paramref name="farms"/> says.</summary>
        private static WorldModel FarmWorld(out List<FactionState> states, FactionTuning t, params string[] farms)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.UtcNow = T0;
            w.Planets = new StaticPlanetCatalogue(new[]
            {
                new PlanetRecord { Id = "P1", NativeCrops = new[] { "Fruit" } },
                new PlanetRecord { Id = "P2", NativeCrops = new[] { "Grain" } },
            });
            int i = 0;
            foreach (string where in farms)
            {
                SpatialNode n = Owned(w, "F" + (i++), "ALFA", new Vec3(i * 100.0, 0, 0), where == "space" ? null : where);
                n.Capabilities[NodeCapabilityKind.Farm] = 1;
                if (where == "space") n.Inventory["Seed:Grain"] = 1;
            }
            Owned(w, "Plain", "ALFA", new Vec3(0, 900, 0));
            states = new List<FactionState> { new FactionState { Tag = "ALFA", PersonalityId = "settler" } };
            return w;
        }

        [Fact]
        public void Blight_FallsOnTheLargestFarmScope_AndNeedsTwoFarms()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;

            ShockKindEvaluation none = Eval(ShockKind.Blight, states = new List<FactionState> { new FactionState { Tag = "ALFA" } },
                                            FarmWorld(out states, t), t);
            Assert.Equal("precondition", none.Refusal);
            Assert.Equal("no_farms", none.RefusalDetail);

            ShockKindEvaluation one = Eval(ShockKind.Blight, states, FarmWorld(out states, t, "P1"), t);
            Assert.Equal("precondition", one.Refusal);
            Assert.Contains("farms=1", one.RefusalDetail);

            // Two farms on P1, both growing only Fruit: the body and the crop tie, and the body is taken.
            ShockKindEvaluation body = Eval(ShockKind.Blight, states, FarmWorld(out states, t, "P1", "P1"), t);
            Assert.Null(body.Refusal);
            Assert.Equal("body:P1", body.Best.Plan.Scope.Value.ToString());
            Assert.Equal(ShockScopeKind.Body, body.Best.Plan.Scope.Value.Kind);

            // Grain on P2 and from seed in deep space: the crop covers both, each body only one.
            ShockKindEvaluation crop = Eval(ShockKind.Blight, states, FarmWorld(out states, t, "P2", "space", "P1"), t);
            Assert.Null(crop.Refusal);
            Assert.Equal("item:Grain", crop.Best.Plan.Scope.Value.ToString());
            Assert.StartsWith("crop=Grain,farms=2", crop.Best.Cause);

            // A player's farm grows only what it holds seed for.
            var player = new List<FactionState> { new FactionState { Tag = "ALFA", IsPlayerFaction = true } };
            ShockKindEvaluation seedless = Eval(ShockKind.Blight, player, FarmWorld(out states, t, "P1", "P1"), t);
            Assert.Equal("precondition", seedless.Refusal);
        }

        // ---- projections ----

        [Fact]
        public void Projection_AStormCountsZoneNodes_ConvoysAtRisk_AndMineUnitsLost()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel w = StormWorld(out states, t);
            w.ItemVolumes = new UnitVolumes();
            // A Mine trip dwelling at O1: 3600 units an hour.
            states[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Mine, ActorTag = "ALFA", OriginNodeId = "O2", TargetNodeId = "O1",
                OriginPosKm = new Vec3(200, 0, 0), TargetPosKm = new Vec3(100, 0, 0),
                CurrentStopKind = FleetStopKind.Mine, DepartedUtc = T0, EstimatedArrivalUtc = T0.AddHours(1),
                MineWeights = new Dictionary<string, double> { { "Ore:Iron", 1.0 } }, MineTargetLiters = 3600,
            });
            // A Mine trip at P1-A, out of the zone.
            states[1].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Mine, ActorTag = "BRAV", OriginNodeId = "P1-B", TargetNodeId = "P1-A",
                OriginPosKm = new Vec3(10, 5000, 0), TargetPosKm = new Vec3(0, 5000, 0),
                CurrentStopKind = FleetStopKind.Mine, DepartedUtc = T0, EstimatedArrivalUtc = T0.AddHours(1),
                MineWeights = new Dictionary<string, double> { { "Ore:Iron", 1.0 } }, MineTargetLiters = 3600,
            });
            // A convoy from P1 to O3 touches open space; one between P1's nodes does not. The Mine trip at O1
            // is an unarmed carrier in open space too; the one at P1-A is not in it.
            states[1].PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Trade, ActorTag = "BRAV", OriginNodeId = "P1-A", TargetNodeId = "O3", ShipPrefabId = "Hauler", ConvoySize = 1,
                                                                 OriginPosKm = new Vec3(0, 5000, 0), TargetPosKm = new Vec3(300, 0, 0) });
            states[1].PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Trade, ActorTag = "BRAV", OriginNodeId = "P1-A", TargetNodeId = "P1-B", ShipPrefabId = "Hauler", ConvoySize = 1,
                                                                 OriginPosKm = new Vec3(0, 5000, 0), TargetPosKm = new Vec3(10, 5000, 0) });

            ShockEngine e = Dry(t);
            ShockActiveDoc a = Force(e, ShockKind.SolarStorm, states, w, t, 1.0);
            ShockProjectionDoc p = a.Projection;
            Assert.Equal(4, p.Nodes);
            Assert.Equal(2, p.Convoys);
            Assert.Equal(3600 * (0.4 - 1.0), p.MinePerHour, 6);
            Assert.Equal(0.0, p.FoodPerHour);
            string line = e.LastLines.Single(l => l.StartsWith("SHOCK_PROJECTED", StringComparison.Ordinal));
            Assert.Contains("TransitHazard:zone:open@2.500", line);
            Assert.Contains("MineRate:zone:open@0.400", line);
            Assert.Contains(" nodes=4 ", line);
            Assert.Contains(" mine_per_h=-2160.0 convoys=2 food_per_h=0.0", line);
        }

        [Fact]
        public void Projection_ABlightCountsFarms_AndTheFoodLostAgainstObservedOutput()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel w = FarmWorld(out states, t, "P1", "P1", "P2");
            DateTime now = T0.AddDays(1);
            w.UtcNow = now;
            var spans = new List<ProductionManager.ProductionHistoryEntry>
            {
                // 600 Fruit at F0 inside the window: 100 an hour.
                new ProductionManager.ProductionHistoryEntry { StartUtc = now.AddHours(-5), EndUtc = now.AddHours(-1), FactionTag = "ALFA",
                    NodeId = "F0", RecipeId = "Farm/LargeBlockFarmPlot/Fruit", InvKey = "Fruit", IsOutput = true, Quantity = 600 },
                // 1200 at F1 over 12 h, half inside the window: another 100 an hour.
                new ProductionManager.ProductionHistoryEntry { StartUtc = now.AddHours(-12), EndUtc = now, FactionTag = "ALFA",
                    NodeId = "F1", RecipeId = "Farm/LargeBlockFarmPlot/Fruit", InvKey = "Fruit", IsOutput = true, Quantity = 1200 },
                // Off P1, an input, and a non-farm recipe: none counts.
                new ProductionManager.ProductionHistoryEntry { StartUtc = now.AddHours(-2), EndUtc = now, FactionTag = "ALFA",
                    NodeId = "F2", RecipeId = "Farm/LargeBlockFarmPlot/Grain", InvKey = "Grain", IsOutput = true, Quantity = 999 },
                new ProductionManager.ProductionHistoryEntry { StartUtc = now.AddHours(-2), EndUtc = now, FactionTag = "ALFA",
                    NodeId = "F0", RecipeId = "Farm/LargeBlockFarmPlot/Fruit", InvKey = "Ore:Ice", IsOutput = false, Quantity = 999 },
                new ProductionManager.ProductionHistoryEntry { StartUtc = now.AddHours(-2), EndUtc = now, FactionTag = "ALFA",
                    NodeId = "F0", RecipeId = "FruitBar", InvKey = "Fruit", IsOutput = true, Quantity = 999 },
            };

            ShockEngine e = Dry(t);
            e.FarmOutput = tag => tag == "ALFA" ? spans : null;
            ShockActiveDoc a = Force(e, ShockKind.Blight, states, w, t, 1.0);
            Assert.Equal("body:P1", a.Scope.ToScope().ToString());
            Assert.Equal(2, a.Projection.Nodes);
            Assert.Equal(200 * (0.3 - 1.0), a.Projection.FoodPerHour, 6);
            Assert.Contains(" food_per_h=-140.0", e.LastLines.Single(l => l.StartsWith("SHOCK_PROJECTED", StringComparison.Ordinal)));

            // Unwired: the farms are counted and no output is read.
            ShockEngine unwired = Dry(t);
            ShockActiveDoc b = Force(unwired, ShockKind.Blight, states, w, t, 1.0);
            Assert.Equal(2, b.Projection.Nodes);
            Assert.Equal(0.0, b.Projection.FoodPerHour);
        }

        // ---- dry purity ----

        [Fact]
        public void DryPurity_NaturalShocksFiringLeaveTheScenarioUnchanged()
        {
            var lines = new List<string>();
            Action<int, ShockEngine, WorldModel, List<FactionState>> onTick = (tick, engine, world, states) =>
            {
                if (tick == 1)
                {
                    world.Tuning.ShockWarmupDays = 0;
                    world.Tuning.ShockMinGapHours = 1;
                    // Two farms both runs carry, growing Grain from seed.
                    foreach (SpatialNode n in world.Graph.Nodes.Values.Where(n => states.Any(st => st.Tag == n.OwnerFactionTag))
                                                                   .OrderBy(n => n.Id, StringComparer.Ordinal).Take(2))
                    {
                        n.Capabilities[NodeCapabilityKind.Farm] = 1;
                        n.Inventory["Seed:Grain"] = 1;
                    }
                }
                if (engine == null) return;
                ShockActiveDoc a;
                if (tick == 50) Assert.Null(engine.Force(ShockKind.SolarStorm, null, 1.0, 6, states, world, world.Tuning, out a));
                if (tick == 100) Assert.Null(engine.Force(ShockKind.MeteorShower, null, 1.0, 6, states, world, world.Tuning, out a));
                if (tick == 6) Assert.Null(engine.Force(ShockKind.Blight, null, 1.0, 6, states, world, world.Tuning, out a));
                if (tick == 6 || tick == 50 || tick == 100)
                {
                    lines.AddRange(engine.LastLines);
                    Assert.Empty(engine.LastNotices);
                }
                Assert.True(world.Modifiers.IsIdentity);
                Assert.False(world.Modifiers.HasNodeZones);
            };
            string without = ShockPurityHarness.Run(null, 288, 7, onTick);
            ShockEngine e = Dry(TestSupport.Tuning());
            string with = ShockPurityHarness.Run(e, 288, 7, onTick);
            foreach (string kind in new[] { "SolarStorm", "MeteorShower", "Blight" })
                Assert.Contains(lines, l => l.StartsWith("SHOCK_WOULD_FIRE", StringComparison.Ordinal) && l.Contains(" kind=" + kind + " "));
            Assert.Contains(lines, l => l.StartsWith("SHOCK_PROJECTED", StringComparison.Ordinal) && l.Contains("FarmYield:item:Grain"));
            Assert.All(e.History, h => Assert.True(h.Dry));
            Assert.Equal(without, with);
        }

        // ---- the rows ----

        [Fact]
        public void Definitions_TheNaturalRowsAreWorldWideAndInsideTheirBands()
        {
            foreach (ShockKind k in new[] { ShockKind.SolarStorm, ShockKind.MeteorShower, ShockKind.Blight })
            {
                ShockDefinition d = ShockDefinitions.Get(k);
                Assert.NotNull(d);
                Assert.Equal(ShockDomain.Natural, d.Domain);
                Assert.Equal(ShockRole.World, d.Role);
                Assert.Equal(ShockAxis.None, d.Axis);
                Assert.Equal(ShockEffectClass.Modifiers, d.EffectClass);
                Assert.True(d.Foreshadowed);
                foreach (ShockModifierSpec m in d.Modifiers)
                {
                    Assert.Equal(ShockChannels.Clamp(m.Channel, m.PeakMin), m.PeakMin);
                    Assert.Equal(ShockChannels.Clamp(m.Channel, m.PeakMax), m.PeakMax);
                }
            }
            ShockDefinition storm = ShockDefinitions.Get(ShockKind.SolarStorm), shower = ShockDefinitions.Get(ShockKind.MeteorShower);
            Assert.Equal(new[] { ShockChannel.TransitHazard, ShockChannel.MineRate }, storm.Modifiers.Select(m => m.Channel).ToArray());
            Assert.Equal(storm.Modifiers, shower.Modifiers);
            Assert.All(storm.Modifiers, m => Assert.Equal(ShockScopeKind.Zone, m.ScopeKind));
            Assert.Equal(36.0, storm.Envelope.MaxHours);
            Assert.True(storm.Envelope.RampHours + storm.Envelope.PlateauMinHours + storm.Envelope.DecayHours >= 6.0);
            ShockDefinition blight = ShockDefinitions.Get(ShockKind.Blight);
            Assert.All(blight.Modifiers, m => Assert.Equal(ShockChannel.FarmYield, m.Channel));
            Assert.Equal(96.0, blight.Envelope.MaxHours);
            Assert.Equal(48.0, blight.Envelope.RampHours + blight.Envelope.PlateauMinHours + blight.Envelope.DecayHours);
        }

        [Fact]
        public void LeanJson_AStormProjectionOmitsTheFieldsItDoesNotSet()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel w = StormWorld(out states, t);
            ShockEngine e = Dry(t);
            Force(e, ShockKind.SolarStorm, states, w, t);
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(e.ToDoc());
            Assert.Contains("\"Nodes\"", json);
            Assert.DoesNotContain("\"MinePerHour\"", json);
            Assert.DoesNotContain("\"Convoys\"", json);
            Assert.DoesNotContain("\"FoodPerHour\"", json);
            Assert.DoesNotContain("\"Subjects\"", json);
        }
    }
}
