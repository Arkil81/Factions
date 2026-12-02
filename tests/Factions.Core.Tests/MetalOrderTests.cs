using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Metal Stock orders (<c>Metal:Iron</c>): "keep N of iron here, from any source". The ingot
    /// and every ore that refines to it count, in metal-equivalent units, co-products included.
    /// The case they exist for: on Cauldron+ an NPC holds <c>Ore:[CM] Iron (Fe)</c>, nobody holds
    /// <c>Ore:Iron</c>, and a per-ore order names a key no seller has.
    /// </summary>
    public class MetalOrderTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);

        private static RecipeItem Ore(string sub, double amount)
        {
            return new RecipeItem { TypeId = "MyObjectBuilder_Ore", SubTypeId = sub, Amount = amount };
        }

        private static RecipeItem Ingot(string sub, double amount)
        {
            return new RecipeItem { TypeId = "MyObjectBuilder_Ingot", SubTypeId = sub, Amount = amount };
        }

        private static ConversionRecipe Recipe(string id, RecipeItem input, params RecipeItem[] outputs)
        {
            return new ConversionRecipe { BlueprintId = id, Inputs = new[] { input }, Outputs = outputs, TimeSecs = 1 };
        }

        // Shaped on the Cauldron+ blueprints: a plain iron ore, a co-product mineral, an ore that
        // also gives back ice, the stone recipe, and an ore only the prototech refinery runs.
        private static Dictionary<NodeCapabilityKind, List<ConversionRecipe>> Recipes()
        {
            return new Dictionary<NodeCapabilityKind, List<ConversionRecipe>>
            {
                [NodeCapabilityKind.Refinery] = new List<ConversionRecipe>
                {
                    Recipe("IronOre", Ore("Iron", 1), Ingot("Iron", 0.7)),
                    Recipe("Taenite", Ore("Taenite", 1), Ingot("Iron", 0.35), Ingot("Nickel", 0.20)),
                    Recipe("IcyIron", Ore("IcyIron", 1), Ingot("Iron", 0.4), Ore("Ice", 0.5)),
                    Recipe("Stone", Ore("Stone", 1), Ingot("Iron", 0.01), Ingot("Stone", 0.9)),
                },
                [NodeCapabilityKind.PrototechRefinery] = new List<ConversionRecipe>
                {
                    Recipe("IronOreP", Ore("Iron", 1), Ingot("Iron", 1.4)),
                    Recipe("Exotic", Ore("Exotic", 1), Ingot("Platinum", 0.1)),
                },
            };
        }

        private static MetalYieldTable Table()
        {
            return MetalYieldTable.Build(Recipes(), null);
        }

        private sealed class Prices : IItemPriceCatalogue
        {
            private readonly Dictionary<string, long> _p = new Dictionary<string, long>(StringComparer.Ordinal);
            public Prices Set(string key, long price) { _p[key] = price; return this; }
            public long BasePrice(string key) { long v; return key != null && _p.TryGetValue(key, out v) ? v : 1; }
        }

        private static Prices DefaultPrices()
        {
            return new Prices()
                .Set("Ingot:Iron", 10).Set("Ingot:Nickel", 40)
                .Set("Ore:Iron", 2).Set("Ore:Taenite", 3).Set("Ore:IcyIron", 3);
        }

        private static WorldModel World()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            world.MetalYields = Table();
            world.PriceCatalogue = DefaultPrices();
            return world;
        }

        private static SpatialNode Node(WorldModel world, string id, double x = 0, string owner = "P")
        {
            SpatialNode node = world.Graph.Add(new Vec3(x, 0, 0), 1.0, id);
            node.OwnerFactionTag = owner;
            node.HoldStrength = 1.0;
            node.StableStationId = 1;
            return node;
        }

        private static void AddOrder(FactionState st, string nodeId, string itemKey, long target)
        {
            st.AddStandingOrder(new StandingOrder
            {
                Id = st.MintStandingOrderId(),
                Kind = StandingOrderKind.Stock,
                NodeId = nodeId,
                ItemKey = itemKey,
                TargetQuantity = target,
            });
        }

        private static void RunProduction(WorldModel world, FactionState st)
        {
            new ProductionManager(new Dictionary<NodeCapabilityKind, List<ConversionRecipe>>())
                .Tick(new List<FactionState> { st }, world, world.Tuning, new List<string>());
        }

        private static long SurplusOf(SpatialNode node, string key, WorldModel world)
        {
            MethodInfo m = typeof(OperationsManager).GetMethod("SurplusOf", BindingFlags.NonPublic | BindingFlags.Static,
                null, new[] { typeof(SpatialNode), typeof(string), typeof(WorldModel), typeof(FactionTuning) }, null);
            return (long)m.Invoke(null, new object[] { node, key, world, world.Tuning });
        }

        private static long Row(WorldModel world, string kind, string nodeId)
        {
            DemandEntry row;
            return world.Demand.TryGet("P", kind, nodeId, null, out row) ? row.Quantity : -1;
        }

        private static MaterialVector Vector(string source, string deliver, string item, long qty)
        {
            return new MaterialVector
            {
                FactionTag = "N", ItemKey = item, Quantity = qty,
                SourceNodeId = source, NeedNodeId = deliver, DeliverNodeId = deliver, Urgency = 1,
            };
        }

        // ---- the yield table ---------------------------------------------------------------

        [Fact]
        public void TheTable_CountsEveryIngotOutput_AndNothingFromStone()
        {
            MetalYieldTable t = Table();

            Assert.Equal(new[] { "Ingot:Iron", "Ingot:Nickel", "Ingot:Platinum" }, t.Ingots.ToArray());
            Dictionary<string, double> iron = t.SourcesOf(null, "Ingot:Iron");
            Assert.Equal(1.0, iron["Ingot:Iron"]);
            Assert.Equal(0.7, iron["Ore:Iron"], 6);          // the ordinary tier, not prototech's 1.4
            Assert.Equal(0.35, iron["Ore:Taenite"], 6);
            Assert.Equal(0.4, iron["Ore:IcyIron"], 6);       // the ice it gives back is not metal
            Assert.False(iron.ContainsKey("Ore:Stone"));
            Assert.Equal(0.20, t.SourcesOf(null, "Ingot:Nickel")["Ore:Taenite"], 6);
            Assert.Equal(0.1, t.SourcesOf(null, "Ingot:Platinum")["Ore:Exotic"], 6);   // prototech-only ore
        }

        [Fact]
        public void ANodeWithAPrototechRefinery_CountsItsYield()
        {
            WorldModel world = World();
            SpatialNode home = Node(world, "Home");
            home.Capabilities[NodeCapabilityKind.PrototechRefinery] = 1;

            Assert.Equal(1.4, world.MetalYields.SourcesOf(home, "Ingot:Iron")["Ore:Iron"], 6);
            Assert.Equal(0.35, world.MetalYields.SourcesOf(home, "Ingot:Iron")["Ore:Taenite"], 6);  // it does not run Taenite
        }

        [Fact]
        public void AMetal_ResolvesCaseForgiven_AndOnlyIfSomeOreRefinesToIt()
        {
            string key;
            Assert.True(Table().TryResolveMetal("metal:nickel", out key));
            Assert.Equal("Metal:Nickel", key);
            Assert.False(Table().TryResolveMetal("Metal:Stone", out key));
            Assert.False(Table().TryResolveMetal("Metal:Gold", out key));
        }

        // ---- asking ------------------------------------------------------------------------

        [Fact]
        public void AMetalOrder_PostsTheGapInEachSourcesOwnUnits()
        {
            WorldModel world = World();
            SpatialNode home = Node(world, "Home");
            home.Inventory["Ore:Taenite"] = 100;                      // 35 iron-equivalent
            var st = new FactionState { Tag = "P" };
            AddOrder(st, "Home", "Metal:Iron", 100);

            RunProduction(world, st);

            Assert.Equal(65L, Row(world, DemandRegister.NeedKind("Ingot:Iron"), "Home"));
            Assert.Equal(93L, Row(world, DemandRegister.NeedKind("Ore:Iron"), "Home"));       // ceil(65 / 0.7)
            Assert.Equal(186L, Row(world, DemandRegister.NeedKind("Ore:Taenite"), "Home"));   // ceil(65 / 0.35)
            Assert.Equal(286L, Row(world, DemandRegister.ItemKind("Ore:Taenite"), "Home"));   // gross: held + gap
            Assert.Equal(-1L, Row(world, DemandRegister.NeedKind("Ore:Stone"), "Home"));
            Assert.Equal(-1L, Row(world, DemandRegister.NeedKind("Metal:Iron"), "Home"));     // no row for the metal key itself
        }

        [Fact]
        public void AnIngotCountsAtOne_AndAFullOrderAsksForNothing()
        {
            WorldModel world = World();
            SpatialNode home = Node(world, "Home");
            home.Inventory["Ingot:Iron"] = 60;
            home.Inventory["Ore:Iron"] = 60;                          // 42
            var st = new FactionState { Tag = "P" };
            AddOrder(st, "Home", "Metal:Iron", 100);

            RunProduction(world, st);

            Assert.Equal(-1L, Row(world, DemandRegister.NeedKind("Ingot:Iron"), "Home"));
            Assert.Equal(-1L, Row(world, DemandRegister.NeedKind("Ore:Iron"), "Home"));
            Assert.False(world.HasMetalGroups);
            Assert.Equal(102L, StockOrders.HaveAt(home, "Metal:Iron", world));
        }

        [Fact]
        public void AnItemAPlainOrderNames_IsLeftToThatOrder()
        {
            WorldModel world = World();
            Node(world, "Home");
            var st = new FactionState { Tag = "P" };
            AddOrder(st, "Home", "Metal:Iron", 100);
            AddOrder(st, "Home", "Ore:Iron", 10);

            RunProduction(world, st);

            Assert.Equal(10L, Row(world, DemandRegister.NeedKind("Ore:Iron"), "Home"));
            Assert.Equal(100L, Row(world, DemandRegister.NeedKind("Ingot:Iron"), "Home"));
        }

        // ---- holding -----------------------------------------------------------------------

        [Fact]
        public void AMetalOrder_HoldsTheIngotFirst_ThenTheBestOreUntilTheTarget()
        {
            WorldModel world = World();
            SpatialNode home = Node(world, "Home");
            home.Inventory["Ingot:Iron"] = 50;
            home.Inventory["Ore:Iron"] = 100;
            home.Inventory["Ore:Taenite"] = 100;
            var st = new FactionState { Tag = "P" };
            AddOrder(st, "Home", "Metal:Iron", 80);

            StockOrders.Publish(st, world);

            Assert.Equal(0L, SurplusOf(home, "Ingot:Iron", world));
            Assert.Equal(57L, SurplusOf(home, "Ore:Iron", world));       // 43 held: ceil(30 / 0.7)
            Assert.Equal(100L, SurplusOf(home, "Ore:Taenite", world));   // the target is met before it
        }

        // ---- one sibling at a time ---------------------------------------------------------

        [Fact]
        public void ADeliveryOfOneSource_BlocksTheOthersAtThatNodeOnly()
        {
            WorldModel world = World();
            Node(world, "Home");
            Node(world, "Away", x: 10);
            var st = new FactionState { Tag = "P" };
            AddOrder(st, "Home", "Metal:Iron", 100);
            AddOrder(st, "Away", "Metal:Iron", 100);
            StockOrders.Publish(st, world);
            var claims = new HashSet<(string NodeId, string ItemKey)> { ("Home", "Ore:Iron") };

            Assert.True(MetalOrders.SiblingClaimed(world, "Home", "Ore:Taenite", claims));
            Assert.True(MetalOrders.SiblingClaimed(world, "Home", "Ingot:Iron", claims));
            Assert.False(MetalOrders.SiblingClaimed(world, "Home", "Ore:Iron", claims));    // its own claim is the plain check's
            Assert.False(MetalOrders.SiblingClaimed(world, "Away", "Ore:Taenite", claims));
            Assert.False(MetalOrders.SiblingClaimed(world, "Home", "Ingot:Nickel", claims)); // no nickel order
        }

        [Fact]
        public void OfSiblingVectors_TheCheapestPerUnitOfMetalIsKept()
        {
            WorldModel world = World();
            Node(world, "Home");
            var st = new FactionState { Tag = "P" };
            AddOrder(st, "Home", "Metal:Iron", 100);
            StockOrders.Publish(st, world);
            var vectors = new List<MaterialVector>
            {
                Vector("S", "Home", "Ingot:Iron", 100),     // 10 / 10   = 1.00 per iron
                Vector("S", "Home", "Ore:Taenite", 286),    // 3 / 3.5   = 0.86
                Vector("S", "Home", "Ore:Iron", 143),       // 2 / 7     = 0.29
                Vector("S", "Else", "Mag", 5),              // no member: untouched
            };
            var dropped = new List<MaterialVector>();

            List<MaterialVector> kept = MetalOrders.DropSiblingVectors(world, vectors, null, dropped);

            Assert.Equal(new[] { "Ore:Iron", "Mag" }, kept.Select(v => v.ItemKey).ToArray());
            Assert.Equal(2, dropped.Count);
        }

        [Fact]
        public void ACoProduct_CountsTowardTheCostWhenItsMetalIsAlsoOrdered()
        {
            WorldModel world = World();
            Node(world, "Home");
            var st = new FactionState { Tag = "P" };
            AddOrder(st, "Home", "Metal:Iron", 100);
            AddOrder(st, "Home", "Metal:Nickel", 100);
            StockOrders.Publish(st, world);
            var vectors = new List<MaterialVector>
            {
                Vector("S", "Home", "Ore:Iron", 143),       // 2 / 7          = 0.29
                Vector("S", "Home", "Ore:Taenite", 286),    // 3 / (3.5 + 8)  = 0.26
            };

            List<MaterialVector> kept = MetalOrders.DropSiblingVectors(world, vectors, null);

            Assert.Equal("Ore:Taenite", Assert.Single(kept).ItemKey);
        }

        // End to end: an NPC holding two iron sources fills a player's metal order with one of
        // them, the cheaper per unit of iron (ore 2/0.7 against ingot 10/1). Without the sibling
        // rule it ships both: each row is sized to close the whole gap.
        [Fact]
        public void AnNpcFillsAMetalOrderWithOneSource_NotEvery()
        {
            WorldModel world = TradeTest.World();                     // cargo hulls
            world.MetalYields = Table();
            world.PriceCatalogue = DefaultPrices();
            world.SetTreasury("P", 1_000_000);
            world.SetTreasury("N", 1_000_000);
            SpatialNode n1 = Node(world, "N1", owner: "N");
            n1.Inventory["Ore:Iron"] = 5000;
            n1.Inventory["Ingot:Iron"] = 5000;
            n1.ShipStock["Trade"] = 2;
            Node(world, "P1", x: 10);

            var oracle = new TradeTest.NodeScarcityOracle()
                .Set("N1", "Ore:Iron", 0.1).Set("N1", "Ingot:Iron", 0.1)
                .Set("P1", "Ore:Iron", 2.0).Set("P1", "Ingot:Iron", 2.0);

            FactionState npc = TradeTest.State("N");
            npc.CentralBankRecentIncome = 1_000_000;
            TradeTest.Whitelist(npc, "P");
            FactionState player = TradeTest.State("P");
            player.IsPlayerFaction = true;
            player.CentralBankRecentIncome = 1_000_000;
            player.TradeBuyOptIn = true;
            AddOrder(player, "P1", "Metal:Iron", 100);
            StockOrders.Publish(player, world);
            TradeTest.Unserved(player, "P1", "Ingot:Iron", 100, demandClass: DemandClass.StoreStock);
            TradeTest.Unserved(player, "P1", "Ore:Iron", 143, demandClass: DemandClass.StoreStock);

            TradeTest.Manager(oracle).Tick(new List<FactionState> { npc, player }, world, world.Tuning, new List<string>());

            List<PendingFleetAction> trades = npc.PendingFleets.Where(f => f.Kind == ActionKind.Trade).ToList();
            Assert.NotEmpty(trades);
            var shipped = trades.SelectMany(f => f.Cargo.Keys).Distinct().ToList();
            Assert.Equal(new[] { "Ore:Iron" }, shipped.ToArray());
        }
    }
}
