using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-629 slice 4. A planner-run NPC equips each nest it holds a yard in to build its own
    /// planned hulls: the crafting capability at the yard, the refining for its ingots in the nest.
    ///
    /// <para>Production 2026-12-08/09: FCTM's two forges and all its precious-metal refining stood in one
    /// nest; the faction-wide capability-gap pass never asked for another because the network already had
    /// one, and five of seven yards could not make a gunship's parts.</para></summary>
    public class NestIndustryTests
    {
        private const string Planned = "testplan";
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly Vec3 NestCenter = new Vec3(2000, 0, 0);

        [Fact]
        public void ANestYardWithoutAForge_AsksForOneAtTheYard_AndForRefiningInTheNest()
        {
            SpatialNode yard, other; FactionState st;
            WorldModel world = NestWorld(true, out yard, out other, out st);
            var mgr = Manager();

            var log = new List<string>();
            mgr.Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.Contains(log, l => l.Contains("F INVEST_REQUEST PrototechForge feature=Nest node=Y")
                                      && l.Contains("for=Comp:Frame"));
            Assert.Contains(log, l => l.Contains("F INVEST_REQUEST RefineryII feature=Nest urgency=0.90 for=Ingot:Platinum"));
            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST Refinery feature="));   // iron is refined in the nest already

            InvestmentRequest forge = world.Investments.SnapshotFor("F").Find(r => r.Cap == NodeCapabilityKind.PrototechForge);
            Assert.Equal("Nest", forge.TargetFeature);
            Assert.Equal("Y", forge.TargetNodeId);
            InvestmentRequest refinery = world.Investments.SnapshotFor("F").Find(r => r.Cap == NodeCapabilityKind.RefineryII);
            Assert.Equal("Nest", refinery.TargetFeature);
            Assert.Null(refinery.TargetNodeId);
        }

        /// <summary>The paired direction: a nest that already crafts and refines everything asks for
        /// nothing.</summary>
        [Fact]
        public void ANestThatCanBuildItsHulls_AsksForNothing()
        {
            SpatialNode yard, other; FactionState st;
            WorldModel world = NestWorld(true, out yard, out other, out st);
            yard.Capabilities[NodeCapabilityKind.PrototechForge] = 1;
            other.Capabilities[NodeCapabilityKind.RefineryII] = 1;

            var log = new List<string>();
            Manager().Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST"));
        }

        [Fact]
        public void AFeatureThatIsNotADomain_AsksForNothing()
        {
            SpatialNode yard, other; FactionState st;
            WorldModel world = NestWorld(false, out yard, out other, out st);

            var log = new List<string>();
            Manager().Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST PrototechForge"));
            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST RefineryII"));
        }

        [Fact]
        public void AnNpcWithoutAPlan_AsksForNothing()
        {
            SpatialNode yard, other; FactionState st;
            WorldModel world = NestWorld(true, out yard, out other, out st);
            st.PersonalityId = "trader";

            var log = new List<string>();
            Manager().Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST PrototechForge"));
            Assert.DoesNotContain(log, l => l.Contains("INVEST_REQUEST RefineryII"));
        }

        // ---- the pin -------------------------------------------------------------------------------

        /// <summary>A request pinned to a node resolves to that node even where another in the region
        /// would fit better; unpinned, the better fit wins.</summary>
        [Fact]
        public void APinnedRequest_ResolvesToItsNode()
        {
            SpatialNode yard, other; FactionState st;
            WorldModel world = NestWorld(true, out yard, out other, out st);
            world.Tuning.CapabilityAffinity = new Dictionary<string, Dictionary<string, double>>
            {
                { "PrototechForge", new Dictionary<string, double> { { "Mineable", 0.1 }, { "HasIndustry", 0.9 }, { "Default", 0.1 } } },
            };
            yard.Capabilities.Remove(NodeCapabilityKind.ManufactoryII);   // the yard reads as no industry, O as industry
            var owned = new List<SpatialNode>(world.Graph.OwnedBy("F"));
            int[] installed = InvestmentTargeting.InstalledCounts(owned);
            installed[(int)NodeCapabilityKind.ManufactoryII] = 1;
            var req = NodeRegion.Feature("Nest").Scope(new InvestmentRequest
            {
                FactionTag = "F", Cap = NodeCapabilityKind.PrototechForge, Urgency = 0.9, ExpiresUtc = T0.AddMinutes(5),
            });

            InvestmentTarget free = InvestmentTargeting.Resolve(world, "F", owned, installed, req, world.Tuning);
            req.TargetNodeId = "Y";
            InvestmentTarget pinned = InvestmentTargeting.Resolve(world, "F", owned, installed, req, world.Tuning);

            Assert.Equal("O", free.NodeId);
            Assert.Equal("Y", pinned.NodeId);
        }

        // ---- fixtures --------------------------------------------------------------------------------

        private static ShipyardManager Manager()
        {
            return new ShipyardManager { PrefabListPicker = (r, t) => new string[0], CapabilityRecipes = Recipes() };
        }

        /// <summary>A nest (domain or not) holding yard <c>Y</c> (ManufactoryII, no forge) and node
        /// <c>O</c> (a Refinery), and a <c>testplan</c> roster whose warship needs two forge-made frames.</summary>
        private static WorldModel NestWorld(bool domain, out SpatialNode yard, out SpatialNode other, out FactionState st)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            world.Features = new WorldFeaturePlacement(new[]
            {
                new WorldFeature
                {
                    Name = "Nest", Shape = WorldFeatureShape.Sphere, Center = NestCenter,
                    OuterRadiusKm = 750.0, Domain = domain,
                },
            }, null);
            yard = Node(world, "Y", 0);
            other = Node(world, "O", 100);
            yard.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            yard.Capabilities[NodeCapabilityKind.ManufactoryII] = 1;
            other.Capabilities[NodeCapabilityKind.Refinery] = 1;
            world.PrefabCatalogue = new ArmedYard.ArmedCatalogue().Add("Warship", 25000, "Large");
            world.Recipes = new WarshipRecipes();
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

        private static SpatialNode Node(WorldModel w, string id, double dxKm)
        {
            SpatialNode n = w.Graph.Add(new Vec3(NestCenter.X + dxKm, 0, 0), 1.0, id);
            n.OwnerFactionTag = "F";
            n.HoldStrength = 1.0;
            n.StableStationId = 1;
            n.ShipStock["Hauler"] = 1;
            string key;
            n.FeatureKey = w.Features.TryFeatureAt(n.Position, out key) ? key : null;
            return n;
        }

        private static RecipeItem Item(string type, string sub, float amount)
        {
            return new RecipeItem { TypeId = "MyObjectBuilder_" + type, SubTypeId = sub, Amount = amount };
        }

        private static Dictionary<NodeCapabilityKind, List<ConversionRecipe>> Recipes()
        {
            return new Dictionary<NodeCapabilityKind, List<ConversionRecipe>>
            {
                { NodeCapabilityKind.Refinery, new List<ConversionRecipe> { new ConversionRecipe {
                    BlueprintId = "IronIngot", TimeSecs = 10,
                    Inputs = new[] { Item("Ore", "Iron", 10) }, Outputs = new[] { Item("Ingot", "Iron", 7) } } } },
                { NodeCapabilityKind.RefineryII, new List<ConversionRecipe> { new ConversionRecipe {
                    BlueprintId = "PlatinumIngot", TimeSecs = 10,
                    Inputs = new[] { Item("Ore", "Platinum", 10) }, Outputs = new[] { Item("Ingot", "Platinum", 1) } } } },
                { NodeCapabilityKind.ManufactoryII, new List<ConversionRecipe> { new ConversionRecipe {
                    BlueprintId = "SteelPlate", TimeSecs = 10,
                    Inputs = new[] { Item("Ingot", "Iron", 21) }, Outputs = new[] { Item("Component", "SteelPlate", 1) } } } },
                { NodeCapabilityKind.PrototechForge, new List<ConversionRecipe> { new ConversionRecipe {
                    BlueprintId = "Frame", TimeSecs = 60,
                    Inputs = new[] { Item("Ingot", "Platinum", 1), Item("Ingot", "Iron", 100) },
                    Outputs = new[] { Item("Component", "Frame", 1) } } } },
            };
        }

        /// <summary>A warship costing two frames and ten steel plates.</summary>
        private sealed class WarshipRecipes : IRecipeRegistry
        {
            public IEnumerable<ConversionRecipe> GetRecipesFor(string outputTypeId, string outputSubTypeId)
            {
                if (outputTypeId != "Prefab" || outputSubTypeId != "Warship") yield break;
                yield return new ConversionRecipe
                {
                    BlueprintId = "Warship",
                    Inputs = new[] { Item("Component", "Frame", 2), Item("Component", "SteelPlate", 10) },
                    Outputs = new RecipeItem[0],
                };
            }
            public IEnumerable<ConversionRecipe> AllRecipes { get { yield break; } }
            public int Count { get { return 1; } }
        }
    }
}
