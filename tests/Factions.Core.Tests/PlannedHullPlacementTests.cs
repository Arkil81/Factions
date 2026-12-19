using System.Collections.Generic;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>FAC-629 slice 1. A planner-run NPC's cargo roles build cargo hulls, and its plan places a
    /// build only at a yard that can make the hull's components.
    ///
    /// <para>Production 2026-12-08/09: every FCTM gunship was a <c>Ship:Trade</c> build, because under its
    /// livery the gunship is its cheapest hull with cargo room. A finished one joined the raid roster, so the
    /// cargo need stayed open (<c>HAUL_BLOCKED reason=no_ship_anywhere</c> 565 in a day), and the plan's own
    /// gunship line read the Trade entries as its builds and placed none. Five of seven yards had no forge;
    /// their entries waited on prototech parts and expired after 6 h.</para></summary>
    public class PlannedHullPlacementTests
    {
        private const string Planned = "testplan";

        // ---- cargo roles -------------------------------------------------------------------------

        [Fact]
        public void APlannedNpcsTradeDemand_BuildsACargoHull_NotTheHullItsPlanKeeps()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = CargoYard(Planned, out yard, out st);
            PostTradeDemand(world, yard);
            var mgr = new ShipyardManager { PrefabListPicker = TradePicker };

            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            BuildQueueEntry trade = yard.BuildQueue.Find(e => e.Role == "Trade");
            Assert.NotNull(trade);
            Assert.Equal("Freighter", trade.PrefabId);
        }

        /// <summary>The paired direction: an NPC with no roster still takes the cheaper armed hull for
        /// its cargo role. Without this the test above passes under a rule that bans armed haulers.</summary>
        [Fact]
        public void AnNpcWithoutARoster_StillTakesTheCheaperHullForItsTradeDemand()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = CargoYard("trader", out yard, out st);
            PostTradeDemand(world, yard);
            var mgr = new ShipyardManager { PrefabListPicker = TradePicker };

            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, new List<string>());

            BuildQueueEntry trade = yard.BuildQueue.Find(e => e.Role == "Trade");
            Assert.NotNull(trade);
            Assert.Equal("Gunship", trade.PrefabId);
        }

        /// <summary>The live state: a Trade build of the planned hull is already queued and no demand
        /// reaches it this pass. It is swapped for the cargo hull and its components go back to the node.</summary>
        [Fact]
        public void ATradeBuildOfAPlannedHull_IsReselectedToACargoHull()
        {
            SpatialNode yard; FactionState st;
            WorldModel world = CargoYard(Planned, out yard, out st);
            var incumbent = new BuildQueueEntry
            {
                Id = "Trade:001", Role = "Trade", PrefabId = "Gunship",
                CreatedUtc = world.UtcNow, ExpiresUtc = world.UtcNow.AddHours(24),
            };
            incumbent.Bom["Comp:Steel"] = 300;
            incumbent.Collected["Comp:Steel"] = 120;
            yard.BuildQueue.Add(incumbent);
            var mgr = new ShipyardManager { PrefabListPicker = TradePicker };

            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            BuildQueueEntry trade = yard.BuildQueue.Find(e => e.Role == "Trade");
            Assert.NotNull(trade);
            Assert.Equal("Freighter", trade.PrefabId);
            Assert.Contains(log, l => l.Contains("BUILD_RESELECTED role=Trade") && l.Contains("from=Gunship")
                                      && l.Contains("to=Freighter") && l.Contains("reason=planned-hull"));
            long collectedNow;
            trade.Collected.TryGetValue("Comp:Steel", out collectedNow);
            Assert.Equal(120, world.GetNodeInventory(yard.Id, "Comp:Steel") + collectedNow);
        }

        // ---- placement ---------------------------------------------------------------------------

        /// <summary>THE DEFECT. Two yards, the first by id without a forge. The plan's warship needs a
        /// forge-only part, so it is placed only at the yard with the forge.</summary>
        [Fact]
        public void APlannedBuild_IsPlacedOnlyAtAYardThatCanMakeItsParts()
        {
            SpatialNode plain, forge; FactionState st;
            WorldModel world = TwoYards(out plain, out forge, out st);
            var mgr = new ShipyardManager { PrefabListPicker = NoRoles, CapabilityRecipes = ForgeRecipes() };

            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.DoesNotContain(plain.BuildQueue, e => e.PrefabId == "Warship");
            Assert.Contains(forge.BuildQueue, e => e.PrefabId == "Warship");
            Assert.Contains(log, l => l.Contains("DOCTRINE_BUILD line=PL-Warship")
                                      && l.Contains("unsourced=1 missing=Comp:Frame"));
        }

        /// <summary>Stock the faction already holds sources the part anywhere: the plain yard is placeable
        /// again, and the line builds at both yards rather than at one.</summary>
        [Fact]
        public void APartTheFactionHolds_MakesEveryYardPlaceable_AndTheLineUsesThemAll()
        {
            SpatialNode plain, forge; FactionState st;
            WorldModel world = TwoYards(out plain, out forge, out st);
            world.AddNodeInventory(forge.Id, "Comp:Frame", 10);
            world.Tuning.PersonalityRosters[Planned][0].Squadrons = 2;
            var mgr = new ShipyardManager { PrefabListPicker = NoRoles, CapabilityRecipes = ForgeRecipes() };

            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.Contains(log, l => l.Contains("BUILD_QUEUED_BY_PLAN role=- node=A prefab=Warship"));
            Assert.Contains(log, l => l.Contains("BUILD_QUEUED_BY_PLAN role=- node=B prefab=Warship"));
            Assert.Contains(log, l => l.Contains("DOCTRINE_BUILD line=PL-Warship") && l.Contains("concurrency=2 placeable=2 placed=2"));
            Assert.DoesNotContain(log, l => l.Contains("unsourced="));
        }

        /// <summary>FAC-686: while mustering, the bulk hull (placeable anywhere) leaves the forge yard to the
        /// short line that can be built only there; in calm it builds at both.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WhileMustering_TheBulkHullYieldsTheForgeYard_ToTheLineThatNeedsIt(bool mustering)
        {
            SpatialNode plain, forge; FactionState st;
            WorldModel world = TwoYards(out plain, out forge, out st);
            ((ArmedCatalogue)world.PrefabCatalogue).Add("Drone", 2000, "Small");
            world.Tuning.PersonalityRosters[Planned][0].Slots.Add(new FleetRosterSlot { PrefabId = "Drone", Count = 4 });
            world.AddNodeInventory(plain.Id, "Ingot:Iron", 1000);
            if (mustering) st.MusterThreatDps = 1000000;
            var mgr = new ShipyardManager { PrefabListPicker = NoRoles, CapabilityRecipes = ForgeRecipes() };

            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.Contains(forge.BuildQueue, e => e.PrefabId == "Warship");
            Assert.Contains(log, l => l.Contains("BUILD_QUEUED_BY_PLAN role=- node=A prefab=Drone"));
            Assert.Equal(!mustering, log.Exists(l => l.Contains("BUILD_QUEUED_BY_PLAN role=- node=B prefab=Drone")));
            if (mustering) Assert.Contains(log, l => l.Contains("DOCTRINE_BUILD line=PL-Drone") && l.Contains("yielded=1"));
        }

        /// <summary>A player's line is placed as before: the check is for the NPC plan only.</summary>
        [Fact]
        public void APlayersLine_IsNotFilteredBySourcing()
        {
            SpatialNode plain, forge; FactionState st;
            WorldModel world = TwoYards(out plain, out forge, out st);
            st.IsPlayerFaction = true;
            st.Rosters.Add(new FleetRoster
            {
                Id = "R-001", Duty = "Raid", Squadrons = 1,
                Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Warship", Count = 1 } },
            });
            var mgr = new ShipyardManager { PrefabListPicker = NoRoles, CapabilityRecipes = ForgeRecipes() };

            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.Contains(plain.BuildQueue, e => e.PrefabId == "Warship");
            Assert.DoesNotContain(log, l => l.Contains("unsourced="));
        }

        [Fact]
        public void FirstUnsourceable_NamesTheFirstKeyNeitherCraftedNorHeld()
        {
            var node = new SpatialNode();
            node.Capabilities[NodeCapabilityKind.PrototechForge] = 1;
            var bom = new Dictionary<string, long> { { "Comp:Steel", 5 }, { "Comp:Frame", 2 }, { "Comp:Bolt", 1 } };
            var stock = new Dictionary<string, long> { { "Comp:Steel", 5 } };

            Assert.Equal("Comp:Bolt", YardSourcing.FirstUnsourceable(node, bom, stock, ForgeRecipes()));
            stock["Comp:Bolt"] = 1;
            Assert.Null(YardSourcing.FirstUnsourceable(node, bom, stock, ForgeRecipes()));
            node.Capabilities[NodeCapabilityKind.PrototechForge] = 0;
            Assert.Equal("Comp:Frame", YardSourcing.FirstUnsourceable(node, bom, stock, ForgeRecipes()));
        }

        // ---- fixtures ----------------------------------------------------------------------------

        private static IList<string> TradePicker(string role, string tag)
        {
            return role == "Trade" ? new[] { "Gunship", "Freighter" } : new string[0];
        }

        private static IList<string> NoRoles(string role, string tag) { return new string[0]; }

        private static void PostTradeDemand(WorldModel world, SpatialNode yard)
        {
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F", Kind = "Ship:Trade", NodeId = yard.Id, MinCargoLiters = 500,
                ExpiresUtc = world.UtcNow.AddMinutes(30),
            });
        }

        /// <summary>An armed hull with cargo room that is cheaper than an unarmed freighter, and a
        /// <c>testplan</c> roster that keeps the armed one.</summary>
        private static WorldModel CargoYard(string personality, out SpatialNode yard, out FactionState st)
        {
            var cat = new ArmedCatalogue()
                .Add("Gunship", 14000, "Large", cargo: 3375)
                .Add("Freighter", 0, "Large", cargo: 5000);
            var recipes = new CostRecipes();
            recipes.CostByPrefab["Gunship"] = 300;
            recipes.CostByPrefab["Freighter"] = 900;
            WorldModel world = ArmedYard.Yard(cat, recipes, out yard);
            world.Tuning.PersonalityRosters[Planned] = new List<FleetRoster>
            {
                new FleetRoster
                {
                    Id = "raid", Duty = "Raid", Squadrons = 1,
                    Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Gunship", Count = 1 } },
                },
            };
            st = new FactionState { Tag = "F", PersonalityId = personality };
            return world;
        }

        /// <summary>Yard <c>A</c> (first by id) with no forge, yard <c>B</c> with one, and a warship whose
        /// BOM needs <c>Comp:Frame</c>, which only the forge makes.</summary>
        private static WorldModel TwoYards(out SpatialNode plain, out SpatialNode forge, out FactionState st)
        {
            var cat = new ArmedCatalogue().Add("Warship", 25000, "Large");
            WorldModel world = TestSupport.World();
            world.UtcNow = YardT0;
            plain = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "A");
            forge = world.Graph.Add(new Vec3(10, 0, 0), 1.0, "B");
            foreach (SpatialNode n in new[] { plain, forge })
            {
                n.OwnerFactionTag = "F"; n.HoldStrength = 1.0; n.StableStationId = 1;
                n.Capabilities[NodeCapabilityKind.Shipyard] = 1;
                n.ShipStock["Hauler"] = 1;
            }
            forge.Capabilities[NodeCapabilityKind.PrototechForge] = 1;
            world.PrefabCatalogue = cat;
            world.Recipes = new FrameRecipes();
            world.Tuning.PersonalityRosters[Planned] = new List<FleetRoster>
            {
                new FleetRoster
                {
                    Id = "raid", Duty = "Raid", Squadrons = 1,
                    Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Warship", Count = 1 } },
                },
            };
            st = new FactionState { Tag = "F", PersonalityId = Planned };
            return world;
        }

        private static Dictionary<NodeCapabilityKind, List<ConversionRecipe>> ForgeRecipes()
        {
            return new Dictionary<NodeCapabilityKind, List<ConversionRecipe>>
            {
                {
                    NodeCapabilityKind.PrototechForge, new List<ConversionRecipe>
                    {
                        new ConversionRecipe
                        {
                            BlueprintId = "Frame", TimeSecs = 60,
                            Inputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Ingot", SubTypeId = "Iron", Amount = 100 } },
                            Outputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Component", SubTypeId = "Frame", Amount = 1 } },
                        },
                    }
                },
            };
        }

        /// <summary>A warship costing two frames.</summary>
        private sealed class FrameRecipes : IRecipeRegistry
        {
            public IEnumerable<ConversionRecipe> GetRecipesFor(string outputTypeId, string outputSubTypeId)
            {
                if (outputTypeId == "Prefab" && outputSubTypeId == "Drone")
                {
                    yield return new ConversionRecipe
                    {
                        BlueprintId = "Drone",
                        Inputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Ingot", SubTypeId = "Iron", Amount = 10 } },
                        Outputs = new RecipeItem[0],
                    };
                    yield break;
                }
                if (outputTypeId != "Prefab" || outputSubTypeId != "Warship") yield break;
                yield return new ConversionRecipe
                {
                    BlueprintId = "Warship",
                    Inputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Component", SubTypeId = "Frame", Amount = 2 } },
                    Outputs = new RecipeItem[0],
                };
            }
            public IEnumerable<ConversionRecipe> AllRecipes { get { yield break; } }
            public int Count { get { return 1; } }
        }
    }
}
