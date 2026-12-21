using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A demand row has to outlive the sweep that reads it as the host actually schedules
    /// that sweep, not as tuning configures it (FAC-707). Every scenario here runs the managers at
    /// 420-430 s against a 180 s setting -- production's measured cadence -- and with the flush's
    /// prune between passes, the step that removed the rows live.</summary>
    public class DemandLifetimeTests
    {
        private const double ProductionCadenceSeconds = 420.0;
        private const double StoreCadenceSeconds = 430.0;

        // ---- the tracker ------------------------------------------------------------------------

        [Fact]
        public void Cadence_FallsBackToConfigured_UntilAnActorHasStartedTwice()
        {
            var tuning = new FactionTuning { ProductionIntervalSeconds = 180 };
            var cadence = new ManagerCadence();
            DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            cadence.MarkSweepStart(CadenceActor.Production, t0);
            Assert.Equal(0.0, cadence.ObservedSeconds(CadenceActor.Production));
            Assert.Equal(TimeSpan.FromSeconds(360), cadence.Lifetime(tuning, CadenceActor.Production, 60.0));

            cadence.MarkSweepStart(CadenceActor.Production, t0.AddSeconds(420));
            Assert.Equal(420.0, cadence.ObservedSeconds(CadenceActor.Production));
            Assert.Equal(TimeSpan.FromSeconds(840), cadence.Lifetime(tuning, CadenceActor.Production, 60.0));
        }

        [Fact]
        public void Cadence_RisesOnOneSlowSweep_AndFallsOnlyAfterTwoFastOnes()
        {
            var cadence = new ManagerCadence();
            DateTime t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            cadence.MarkSweepStart(CadenceActor.Shipyard, t);
            t = t.AddSeconds(180); cadence.MarkSweepStart(CadenceActor.Shipyard, t);
            t = t.AddSeconds(470); cadence.MarkSweepStart(CadenceActor.Shipyard, t);
            Assert.Equal(470.0, cadence.ObservedSeconds(CadenceActor.Shipyard));
            t = t.AddSeconds(180); cadence.MarkSweepStart(CadenceActor.Shipyard, t);
            Assert.Equal(470.0, cadence.ObservedSeconds(CadenceActor.Shipyard));
            t = t.AddSeconds(180); cadence.MarkSweepStart(CadenceActor.Shipyard, t);
            Assert.Equal(180.0, cadence.ObservedSeconds(CadenceActor.Shipyard));
        }

        [Fact]
        public void Cadence_IsTheSlowestParty_PosterOrReader()
        {
            var tuning = new FactionTuning { StoreStockIntervalSeconds = 180, ShipyardIntervalSeconds = 180 };
            var cadence = new ManagerCadence();
            DateTime t = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            cadence.MarkSweepStart(CadenceActor.Shipyard, t);
            cadence.MarkSweepStart(CadenceActor.Shipyard, t.AddSeconds(450));

            // The poster runs on time; its reader does not. The row follows the reader.
            Assert.Equal(TimeSpan.FromSeconds(900),
                cadence.Lifetime(tuning, CadenceActor.StoreStock | ManagerCadence.ShipReaders, 120.0));
            // An actor that is not a party does not lengthen it.
            Assert.Equal(TimeSpan.FromSeconds(360),
                cadence.Lifetime(tuning, CadenceActor.StoreStock, 120.0));
        }

        // ---- reader 1: the refinery admission gate ----------------------------------------------

        private static Dictionary<NodeCapabilityKind, List<ConversionRecipe>> IronRefinery()
        {
            var ironIngot = new ConversionRecipe
            {
                BlueprintId = "IronIngot", TimeSecs = 1f,
                Inputs  = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Ore",   SubTypeId = "Iron", Amount = 1 } },
                Outputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Ingot", SubTypeId = "Iron", Amount = 1 } },
            };
            return new Dictionary<NodeCapabilityKind, List<ConversionRecipe>>
            {
                [NodeCapabilityKind.Refinery] = new List<ConversionRecipe> { ironIngot },
            };
        }

        private static int IronSlots(ProductionManager manager)
        {
            int total = 0;
            foreach (ThroughputEntry t in manager.SnapshotThroughput("F"))
                if (t.PrimaryOutputId == "Ingot:Iron") total += t.SlotCount;
            return total;
        }

        [Fact]
        public void Refinery_ReaderSlowerThanTheConfiguredLifetime_StillAdmitsTheDemandedRecipeOnTheNextPass()
        {
            var world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.Tuning.ProductionIntervalSeconds = 180;   // old lifetime: 2 x 180 = 360 s

            SpatialNode node = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "N1");
            node.OwnerFactionTag = "F";
            node.HoldStrength = 1.0;
            node.StableStationId = 42;
            node.Capabilities[NodeCapabilityKind.Refinery] = 1;
            node.Inventory["Ore:Iron"] = 100_000;

            var manager = new ProductionManager(IronRefinery());
            var states = new List<FactionState> { new FactionState { Tag = "F" } };
            var log = new List<string>();

            // Pass 1: nothing demands iron yet, so the gate is shut; the pass asks for the ingot.
            manager.Tick(states, world, world.Tuning, log);
            Assert.Equal(0, IronSlots(manager));
            Assert.Contains(log, l => l.Contains("REFINE_DEMAND Ingot:Iron"));

            // Pass 2, 420 s on, after the flush's prune: pass 1's row was sized before any cadence
            // was observed, so it has expired in either build. This is the production failure.
            world.UtcNow = world.UtcNow.AddSeconds(ProductionCadenceSeconds);
            world.Demand.Prune(world.UtcNow);
            manager.Tick(states, world, world.Tuning, log);
            Assert.Equal(0, IronSlots(manager));

            // Pass 3: pass 2's row was sized from the observed 420 s cadence, so it is still on the
            // board and the refinery runs.
            world.UtcNow = world.UtcNow.AddSeconds(ProductionCadenceSeconds);
            world.Demand.Prune(world.UtcNow);
            manager.Tick(states, world, world.Tuning, log);
            Assert.True(IronSlots(manager) > 0, "the refinery should admit the demanded iron recipe");
        }

        // ---- reader 2: store ship demand -> shipyard ---------------------------------------------

        private const string Hauler = "Hauler";

        private sealed class Catalogue : IPrefabCatalogue
        {
            public long CargoLiters(string p) { return p == Hauler ? 5000 : 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string p) { return new Dictionary<string, long>(); }
            public long Cost(string p) { return 10; }
            public string FactionHint(string p) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string p) { return new WeaponBand[0]; }
            public string GridSize(string p) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string r, string h) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string p)
            { return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>(); }
            public double DryMassKg(string p) { return 0; }
            public double DrillYieldScore(string p) { return 0; }
        }

        private sealed class Recipes : IRecipeRegistry
        {
            public IEnumerable<ConversionRecipe> GetRecipesFor(string outType, string outSub)
            {
                if (outType != "Prefab" || outSub != Hauler) yield break;
                yield return new ConversionRecipe
                {
                    BlueprintId = outSub,
                    Inputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Component", SubTypeId = "Steel", Amount = 10 } },
                    Outputs = new RecipeItem[0],
                };
            }
            public IEnumerable<ConversionRecipe> AllRecipes { get { yield break; } }
            public int Count { get { return 1; } }
        }

        private static int SaleBuilds(SpatialNode yard)
        {
            int n = 0;
            foreach (BuildQueueEntry e in yard.BuildQueue) if (e.DestinedForSale) n++;
            return n;
        }

        [Fact]
        public void StoreShipDemand_ReachesASlowerShipyard_AndQueuesASaleBuild()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.PrefabCatalogue = new Catalogue();
            world.Recipes = new Recipes();
            world.Tuning.StoreStockIntervalSeconds = 180;   // old lifetime: 2 x 180 = 360 s
            world.Tuning.ShipyardIntervalSeconds = 180;
            world.Tuning.StoreShipSlotsSmallGrid = 1;
            world.Tuning.StoreShipSlotsLargeGrid = 0;

            SpatialNode yard = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "N1");
            yard.OwnerFactionTag = "F";
            yard.HoldStrength = 1.0;
            yard.StableStationId = 7;
            yard.Capabilities[NodeCapabilityKind.Shipyard] = 1;

            var states = new List<FactionState> { new FactionState { Tag = "F" } };
            var stock = new StoreStockManager();
            var shipyard = new ShipyardManager { PrefabListPicker = (role, tag) => new[] { Hauler } };
            var log = new List<string>();

            // The store pass posts; the yard sweep comes 430 s later, as on production.
            stock.Tick(states, world, world.Tuning, log);
            Assert.Contains(log, l => l.Contains("STORE_SHIP_DEMAND"));
            world.UtcNow = world.UtcNow.AddSeconds(StoreCadenceSeconds);
            shipyard.Tick(states, world, world.Tuning, log);
            // The first row was sized before any cadence was observed: gone in either build.
            Assert.Equal(0, SaleBuilds(yard));

            stock.Tick(states, world, world.Tuning, log);
            world.UtcNow = world.UtcNow.AddSeconds(StoreCadenceSeconds);
            shipyard.Tick(states, world, world.Tuning, log);

            Assert.Equal(1, SaleBuilds(yard));
        }

        // ---- a shelf demand is answered by a sale hull, never by the fleet's -------------------

        private static WorldModel StoreWorld(out SpatialNode yard)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.PrefabCatalogue = new Catalogue();
            world.Recipes = new Recipes();
            world.Tuning.StoreStockIntervalSeconds = 180;
            world.Tuning.ShipyardIntervalSeconds = 180;
            world.Tuning.StoreShipSlotsSmallGrid = 1;
            world.Tuning.StoreShipSlotsLargeGrid = 0;

            yard = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "N1");
            yard.OwnerFactionTag = "F";
            yard.HoldStrength = 1.0;
            yard.StableStationId = 7;
            yard.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            return world;
        }

        private static int Count(List<string> log, string token)
        {
            int n = 0;
            foreach (string l in log) if (l.Contains(token)) n++;
            return n;
        }

        /// <summary>Stocks every BOM line of the yard's open builds, so the next sweep completes them.</summary>
        private static void FeedBuilds(WorldModel world, SpatialNode yard)
        {
            foreach (BuildQueueEntry e in yard.BuildQueue)
                foreach (KeyValuePair<string, long> kv in e.Bom)
                    world.AddNodeInventory(yard.Id, kv.Key, kv.Value);
        }

        [Fact]
        public void StoreDemand_AtAYardHoldingAFleetHullOfThatRole_QueuesASaleBuild()
        {
            SpatialNode yard;
            WorldModel world = StoreWorld(out yard);
            yard.ShipStock[Hauler] = 1;   // a working hull, not on sale

            var states = new List<FactionState> { new FactionState { Tag = "F" } };
            var stock = new StoreStockManager();
            var shipyard = new ShipyardManager { PrefabListPicker = (role, tag) => new[] { Hauler } };
            var log = new List<string>();

            stock.Tick(states, world, world.Tuning, log);
            world.UtcNow = world.UtcNow.AddSeconds(60);
            shipyard.Tick(states, world, world.Tuning, log);

            Assert.Equal(0, Count(log, "SHIP_DEMAND_MET"));
            Assert.Equal(1, SaleBuilds(yard));
            Assert.Equal(1, yard.ShipStock[Hauler]);
        }

        [Fact]
        public void StoreDemand_WithAFleetHullElsewhere_IsNotAnsweredByARelocation()
        {
            SpatialNode yard;
            WorldModel world = StoreWorld(out yard);
            SpatialNode donor = world.Graph.Add(new Vec3(10, 0, 0), 1.0, "N2");
            donor.OwnerFactionTag = "F";
            donor.HoldStrength = 1.0;
            donor.ShipStock[Hauler] = 1;

            var states = new List<FactionState> { new FactionState { Tag = "F" } };
            var stock = new StoreStockManager();
            var shipyard = new ShipyardManager { PrefabListPicker = (role, tag) => new[] { Hauler } };
            var log = new List<string>();

            stock.Tick(states, world, world.Tuning, log);
            world.UtcNow = world.UtcNow.AddSeconds(60);
            shipyard.Tick(states, world, world.Tuning, log);

            Assert.Equal(0, Count(log, "SHIP_RELOCATE_DISPATCHED"));
            Assert.Equal(1, SaleBuilds(yard));
            Assert.Equal(1, donor.ShipStock[Hauler]);
        }

        [Fact]
        public void StoreDemand_StopsOnceListedStockCoversTheTarget_OneSaleHullPerSlot()
        {
            SpatialNode yard;
            WorldModel world = StoreWorld(out yard);
            yard.ShipStock[Hauler] = 1;   // a working hull, not on sale

            var states = new List<FactionState> { new FactionState { Tag = "F" } };
            var stock = new StoreStockManager();
            var shipyard = new ShipyardManager { PrefabListPicker = (role, tag) => new[] { Hauler } };
            var log = new List<string>();

            // Several store passes and yard sweeps while the build collects: one sale build, not one
            // per pass.
            for (int i = 0; i < 3; i++)
            {
                stock.Tick(states, world, world.Tuning, log);
                world.UtcNow = world.UtcNow.AddSeconds(90);
                shipyard.Tick(states, world, world.Tuning, log);
                world.UtcNow = world.UtcNow.AddSeconds(90);
            }
            Assert.Equal(1, SaleBuilds(yard));

            FeedBuilds(world, yard);
            for (int i = 0; i < 6 && SaleBuilds(yard) > 0; i++)
            {
                stock.Tick(states, world, world.Tuning, log);
                world.UtcNow = world.UtcNow.AddSeconds(90);
                shipyard.Tick(states, world, world.Tuning, log);
                world.UtcNow = world.UtcNow.AddSeconds(90);
            }
            int listed;
            yard.ListedForSale.TryGetValue(Hauler, out listed);
            Assert.Equal(1, listed);
            Assert.Equal(0, SaleBuilds(yard));

            // The shelf is full: further passes post nothing and open nothing.
            int demandsBefore = Count(log, "STORE_SHIP_DEMAND");
            for (int i = 0; i < 3; i++)
            {
                stock.Tick(states, world, world.Tuning, log);
                world.UtcNow = world.UtcNow.AddSeconds(90);
                shipyard.Tick(states, world, world.Tuning, log);
                world.UtcNow = world.UtcNow.AddSeconds(90);
            }
            Assert.Equal(demandsBefore, Count(log, "STORE_SHIP_DEMAND"));
            Assert.Equal(0, SaleBuilds(yard));
            Assert.Equal(1, Count(log, "SHIP_BUILT role=Trade"));
        }

        [Fact]
        public void FleetDemand_AtAYardHoldingAFleetHullOfThatRole_IsStillMet()
        {
            SpatialNode yard;
            WorldModel world = StoreWorld(out yard);
            yard.ShipStock[Hauler] = 1;

            var states = new List<FactionState> { new FactionState { Tag = "F" } };
            var shipyard = new ShipyardManager { PrefabListPicker = (role, tag) => new[] { Hauler } };
            var log = new List<string>();

            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F",
                Kind = "Ship:Trade",
                NodeId = yard.Id,
                ExpiresUtc = world.UtcNow.AddMinutes(10),
                FirstPostedUtc = world.UtcNow,
            });
            shipyard.Tick(states, world, world.Tuning, log);

            Assert.Equal(1, Count(log, "SHIP_DEMAND_MET role=Trade"));
            // The fixture's yard also keeps itself a Raid hull (proactive demand); only Trade is asked.
            Assert.DoesNotContain(yard.BuildQueue, e => e.Role == "Trade");
        }
    }
}
