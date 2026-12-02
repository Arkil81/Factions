using System.Collections.Generic;
using Factions;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// SE's plushie blueprints take zero of the plushie and run 99,999 s, so a hull carrying one
    /// (<c>RE20_MoonmothShuttle</c> carries an <c>EngineerPlushie</c>) had a BOM row nothing could
    /// fill and its build expired every six hours. <c>Synth*Plushie</c> closes it; these pin that the
    /// recipes exist, that the closure reaches the plushie through them, and that a config file
    /// whose ManufactoryII list predates them gains them.
    /// </summary>
    public sealed class PlushieRecipeTests
    {
        private static readonly string[] Plushies = { "EngineerPlushie", "EngineerPlushieSE2", "SabiroidPlushie" };

        private static RecipeItem Ingredient(string typeId, string subTypeId, double amount)
        {
            var item = new RecipeItem();
            item.TypeId    = typeId;
            item.SubTypeId = subTypeId;
            item.Amount    = amount;
            return item;
        }

        /// <summary>SE's stub, as the SBC ships it: 0 of the plushie in, 1 out.</summary>
        private static ConversionRecipe SeStub(string plushie)
        {
            return new ConversionRecipe
            {
                BlueprintId = plushie,
                TimeSecs    = 99999f,
                Inputs      = new[] { Ingredient("MyObjectBuilder_Component", plushie, 0) },
                Outputs     = new[] { Ingredient("MyObjectBuilder_Component", plushie, 1) },
            };
        }

        [Fact]
        public void EveryPlushieIsMadeOnManufactoryII()
        {
            var made = new HashSet<string>();
            foreach (ConversionRecipe r in CapabilityRecipesConfig.Defaults().SyntheticRecipesFor("ManufactoryII"))
                made.Add(r.Outputs[0].SubTypeId);
            foreach (string p in Plushies) Assert.Contains(p, made);
        }

        [Fact]
        public void SeStubCannotBootstrapThePlushie_ButTheSyntheticRecipeCan()
        {
            string[] minted = { "MyObjectBuilder_Ingot/Iron", "MyObjectBuilder_Ingot/Nickel", "MyObjectBuilder_Ingot/Silicon" };
            const string Key = "MyObjectBuilder_Component/EngineerPlushie";

            var seOnly = new List<ConversionRecipe> { SeStub("EngineerPlushie") };
            Assert.DoesNotContain(Key, RecipeReachability.Resolve(minted, seOnly));

            var withSynthetic = new List<ConversionRecipe> { SeStub("EngineerPlushie") };
            withSynthetic.AddRange(CapabilityRecipesConfig.DefaultPlushieRecipes());
            Assert.Contains(Key, RecipeReachability.Resolve(minted, withSynthetic));
        }

        [Fact]
        public void MergeDefaults_AddsThePlushiesToAManufactoryIIListThatHoldsOnlyTheChip()
        {
            // The live file's shape since v0.233.0: ManufactoryII exists and holds the chip alone.
            // A per-capability merge sees the key and adds nothing.
            var live = new CapabilityRecipesConfig();
            live.SyntheticRecipes["ManufactoryII"] = CapabilityRecipesConfig.DefaultZoneChipRecipes();
            live.SyntheticRecipes["PrototechForge"] = CapabilityRecipesConfig.DefaultPrototechRecipes();

            var added = new List<string>();
            foreach (string path in CapabilityRecipesConfig.MergeDefaults(live))
                if (path.StartsWith("SyntheticRecipes.")) added.Add(path);

            Assert.Equal(new[]
            {
                "SyntheticRecipes.ManufactoryII.SynthEngineerPlushie",
                "SyntheticRecipes.ManufactoryII.SynthEngineerPlushieSE2",
                "SyntheticRecipes.ManufactoryII.SynthSabiroidPlushie",
            }, added.ToArray());
            Assert.Equal(4, live.SyntheticRecipesFor("ManufactoryII").Count);
            Assert.Equal("SynthZoneChip", live.SyntheticRecipesFor("ManufactoryII")[0].BlueprintId);

            Assert.Empty(CapabilityRecipesConfig.MergeDefaults(live)); // a second boot rewrites nothing
        }
    }
}
