using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class ItemPriceResolverTests
    {
        [Fact]
        public void ResolveExactPrices_UsesBlueprintChainForMissingItems()
        {
            var seeds = new Dictionary<string, long>
            {
                { ItemPriceResolver.ExactKey("MyObjectBuilder_Ore", "Iron"), 100 }
            };

            var recipes = new List<ConversionRecipe>
            {
                new ConversionRecipe
                {
                    BlueprintId = "IronIngot",
                    Inputs = new[]
                    {
                        new RecipeItem
                        {
                            TypeId = "MyObjectBuilder_Ore",
                            SubTypeId = "Iron",
                            Amount = 1
                        }
                    },
                    Outputs = new[]
                    {
                        new RecipeItem
                        {
                            TypeId = "MyObjectBuilder_Ingot",
                            SubTypeId = "Iron",
                            Amount = 1
                        }
                    }
                },
                new ConversionRecipe
                {
                    BlueprintId = "SteelPlate",
                    Inputs = new[]
                    {
                        new RecipeItem
                        {
                            TypeId = "MyObjectBuilder_Ingot",
                            SubTypeId = "Iron",
                            Amount = 2
                        }
                    },
                    Outputs = new[]
                    {
                        new RecipeItem
                        {
                            TypeId = "MyObjectBuilder_Component",
                            SubTypeId = "SteelPlate",
                            Amount = 1
                        }
                    }
                }
            };

            var resolved = ItemPriceResolver.ResolveExactPrices(recipes, seeds);

            Assert.Equal(100L, resolved[ItemPriceResolver.ExactKey("MyObjectBuilder_Ore", "Iron")]);
            Assert.Equal(100L, resolved[ItemPriceResolver.ExactKey("MyObjectBuilder_Ingot", "Iron")]);
            Assert.Equal(200L, resolved[ItemPriceResolver.ExactKey("MyObjectBuilder_Component", "SteelPlate")]);
        }

        private static ConversionRecipe OneToOne(string inType, string inSub, double inAmount,
            string outType, string outSub, double outAmount)
        {
            return new ConversionRecipe
            {
                BlueprintId = inSub + "To" + outSub,
                Inputs = new[] { new RecipeItem { TypeId = inType, SubTypeId = inSub, Amount = inAmount } },
                Outputs = new[] { new RecipeItem { TypeId = outType, SubTypeId = outSub, Amount = outAmount } },
            };
        }

        private static readonly string IceKey = ItemPriceResolver.ExactKey("MyObjectBuilder_Ore", "Ice");
        private static readonly string H2Key = ItemPriceResolver.ExactKey("MyObjectBuilder_GasProperties", "Hydrogen");
        private static readonly string O2Key = ItemPriceResolver.ExactKey("MyObjectBuilder_GasProperties", "Oxygen");

        [Fact]
        public void CapInputsAtOutputValue_PricesIceAtTheGasItMakes()
        {
            // 1 kg of ice makes 20 L = 0.02 kL of hydrogen at 300 per kL: 6 credits.
            var prices = new Dictionary<string, long> { { IceKey, 50 }, { H2Key, 300 } };
            var recipes = new[] { OneToOne("MyObjectBuilder_Ore", "Ice", 1, "MyObjectBuilder_GasProperties", "Hydrogen", 0.02) };

            int lowered = ItemPriceResolver.CapInputsAtOutputValue(recipes, prices);

            Assert.Equal(1, lowered);
            Assert.Equal(6L, prices[IceKey]);
            Assert.Equal(300L, prices[H2Key]);
        }

        [Fact]
        public void CapInputsAtOutputValue_UsesTheBestProduct()
        {
            var prices = new Dictionary<string, long> { { IceKey, 50 }, { H2Key, 300 }, { O2Key, 300 } };
            var recipes = new[]
            {
                OneToOne("MyObjectBuilder_Ore", "Ice", 1, "MyObjectBuilder_GasProperties", "Hydrogen", 0.02),
                OneToOne("MyObjectBuilder_Ore", "Ice", 1, "MyObjectBuilder_GasProperties", "Oxygen", 0.03),
            };

            ItemPriceResolver.CapInputsAtOutputValue(recipes, prices);

            Assert.Equal(9L, prices[IceKey]);
        }

        [Fact]
        public void CapInputsAtOutputValue_NeverRaisesAnInput()
        {
            var prices = new Dictionary<string, long> { { IceKey, 4 }, { H2Key, 300 } };
            var recipes = new[] { OneToOne("MyObjectBuilder_Ore", "Ice", 1, "MyObjectBuilder_GasProperties", "Hydrogen", 0.02) };

            Assert.Equal(0, ItemPriceResolver.CapInputsAtOutputValue(recipes, prices));
            Assert.Equal(4L, prices[IceKey]);
        }

        [Fact]
        public void CapInputsAtOutputValue_SkipsUnpricedOutputsAndMultiInputRecipes()
        {
            var prices = new Dictionary<string, long> { { IceKey, 50 }, { H2Key, 300 } };
            var multi = OneToOne("MyObjectBuilder_Ore", "Ice", 1, "MyObjectBuilder_GasProperties", "Hydrogen", 0.02);
            multi.Inputs = new[]
            {
                multi.Inputs[0],
                new RecipeItem { TypeId = "MyObjectBuilder_Ore", SubTypeId = "Stone", Amount = 1 },
            };
            var recipes = new[]
            {
                multi,
                OneToOne("MyObjectBuilder_Ore", "Ice", 1, "MyObjectBuilder_GasProperties", "Water", 1),
            };

            Assert.Equal(0, ItemPriceResolver.CapInputsAtOutputValue(recipes, prices));
            Assert.Equal(50L, prices[IceKey]);
        }

        [Fact]
        public void CapInputsAtOutputValue_ThenResolve_CarriesTheLowerInputDownstream()
        {
            // Irrigation: 1 kg ice -> 1 L = 0.001 kL water, derived from ice. Once ice is capped
            // against hydrogen, re-resolving lowers water with it.
            var waterKey = ItemPriceResolver.ExactKey("MyObjectBuilder_GasProperties", "Water");
            var toWater = OneToOne("MyObjectBuilder_Ore", "Ice", 1, "MyObjectBuilder_GasProperties", "Water", 0.001);
            var toH2 = OneToOne("MyObjectBuilder_Ore", "Ice", 1, "MyObjectBuilder_GasProperties", "Hydrogen", 0.02);
            var prices = ItemPriceResolver.ResolveExactPrices(new[] { toWater }, new Dictionary<string, long> { { IceKey, 50 } });
            Assert.Equal(50000L, prices[waterKey]);
            prices[H2Key] = 300;

            ItemPriceResolver.CapInputsAtOutputValue(new[] { toH2 }, prices);
            prices = ItemPriceResolver.ResolveExactPrices(new[] { toWater, toH2 }, prices);

            Assert.Equal(6L, prices[IceKey]);
            Assert.Equal(6000L, prices[waterKey]);
            Assert.Equal(300L, prices[H2Key]);
        }

        [Fact]
        public void CollapseToSubtypePrices_PrefersHigherExactValueForSharedSubtype()
        {
            var exact = new Dictionary<string, long>
            {
                { ItemPriceResolver.ExactKey("MyObjectBuilder_Ore", "Iron"), 100 },
                { ItemPriceResolver.ExactKey("MyObjectBuilder_Ingot", "Iron"), 140 },
                { ItemPriceResolver.ExactKey("MyObjectBuilder_Component", "SteelPlate"), 200 },
            };

            var collapsed = ItemPriceResolver.CollapseToSubtypePrices(exact);

            Assert.Equal(140L, collapsed["Iron"]);
            Assert.Equal(200L, collapsed["SteelPlate"]);
        }

        [Fact]
        public void ExactKeyFromInventoryKey_NormalizesKnownPrefixes()
        {
            Assert.Equal("MyObjectBuilder_Ore/Iron", ItemPriceResolver.ExactKeyFromInventoryKey("Ore:Iron"));
            Assert.Equal("MyObjectBuilder_Ingot/Iron", ItemPriceResolver.ExactKeyFromInventoryKey("Ingot:Iron"));
            Assert.Equal("MyObjectBuilder_Component/SteelPlate", ItemPriceResolver.ExactKeyFromInventoryKey("Comp:SteelPlate"));
        }
    }
}
