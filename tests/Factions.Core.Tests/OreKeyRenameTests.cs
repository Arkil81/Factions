using System.Collections.Generic;
using System.IO;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Far-nest deuterium was authored under Life'Tech's voxel-material name <c>Deuterium</c> instead
    /// of the ore item that material mines, <c>Deuterium1</c>, so the far-nest nodes held
    /// <c>Ore:Deuterium</c>. The world files are corrected; this covers the load-time rename of what
    /// the brains already hold and the parse-time rename of a world file deployed before the fix.
    /// FAC-643.
    /// </summary>
    public class OreKeyRenameTests
    {
        // The production FCTM shape: a far-nest node whose stock and deposit carry the old key.
        private const string FctmBrain = @"{
  ""Tag"": ""FCTM"",
  ""Sources"": [
    {
      ""Id"": ""N051"", ""X"": 1941.9, ""Y"": 4695.9, ""Z"": -3377.9, ""Strength"": 1.0,
      ""Deposit"": [
        { ""O"": ""Ice"", ""S"": 624569.2, ""R"": 624569.2, ""V"": 487164.0 },
        { ""O"": ""Deuterium"", ""S"": 54128.0, ""R"": 54128.0 }
      ],
      ""DepositPoints"": 337984, ""DepositUnits"": 2,
      ""Inventory"": { ""Ore:Ice"": 12666902, ""Ore:Deuterium"": 156000 },
      ""MinedEma"": { ""Ore:Deuterium"": 12.5 }
    },
    {
      ""Id"": ""N052"", ""X"": 1950.0, ""Y"": 4700.0, ""Z"": -3380.0, ""Strength"": 1.0,
      ""Deposit"": [
        { ""O"": ""Deuterium1"", ""S"": 1000.0, ""R"": 1000.0, ""V"": 50.0 },
        { ""O"": ""Deuterium"", ""S"": 3000.0, ""R"": 3000.0 }
      ],
      ""DepositPoints"": 1000, ""DepositUnits"": 2,
      ""Inventory"": { ""Ore:Deuterium"": 700, ""Ore:Deuterium1"": 300, ""Gas:Deuterium"": 5 }
    }
  ]
}";

        private static FactionState Load(SpatialGraph graph)
        {
            BrainDoc doc = JsonConvert.DeserializeObject<BrainDoc>(FctmBrain);
            return FactionStore.ApplyBrainDoc(doc, graph);
        }

        [Fact]
        public void MovesStockAndDepositOntoTheRealItem()
        {
            var graph = new SpatialGraph();
            FactionState st = Load(graph);

            OreKeyRenames.Result r = OreKeyRenames.Apply(st, graph);

            SpatialNode n = graph.Nodes["N051"];
            Assert.False(n.Inventory.ContainsKey("Ore:Deuterium"));
            Assert.Equal(156000, n.Inventory["Ore:Deuterium1"]);
            Assert.Equal(12666902, n.Inventory["Ore:Ice"]);
            Assert.Equal(12.5, n.MinedEma["Ore:Deuterium1"]);
            Assert.DoesNotContain(n.Deposit.Entries, e => e.SubTypeId == "Deuterium");
            DepositEntry d = n.Deposit.Entries.Single(e => e.SubTypeId == "Deuterium1");
            Assert.Equal(54128.0, d.Weight);

            Assert.Equal(2, r.Nodes);
            Assert.Equal(156000 + 700, r.Stock);
            Assert.Equal(2, r.Deposits);
            Assert.True(r.Any);
            Assert.Equal(
                "ORE_KEY_MIGRATED FCTM renames=Deuterium->Deuterium1 nodes=2 keys=5 stock=156700 deposits=2 fleets=0 orders=0",
                OreKeyRenames.Describe("FCTM", r));
        }

        [Fact]
        public void MergesIntoTheRealKeyWhenBothExist()
        {
            var graph = new SpatialGraph();
            FactionState st = Load(graph);

            OreKeyRenames.Apply(st, graph);

            SpatialNode n = graph.Nodes["N052"];
            Assert.Equal(1000, n.Inventory["Ore:Deuterium1"]);
            Assert.False(n.Inventory.ContainsKey("Ore:Deuterium"));
            Assert.Equal(5, n.Inventory["Gas:Deuterium"]);   // a gas key is not an ore key

            DepositEntry d = n.Deposit.Entries.Single(e => e.SubTypeId == "Deuterium1");
            Assert.Equal(4000.0, d.Weight);
            Assert.Equal(50.0, d.Volume);
            Assert.Single(n.Deposit.Entries);
        }

        [Fact]
        public void ASecondRunMovesNothing()
        {
            var graph = new SpatialGraph();
            FactionState st = Load(graph);
            OreKeyRenames.Apply(st, graph);

            OreKeyRenames.Result second = OreKeyRenames.Apply(st, graph);

            Assert.False(second.Any);
            Assert.Equal(0, second.Stock);
            Assert.Null(OreKeyRenames.Describe("FCTM", second));
            Assert.Equal(156000, graph.Nodes["N051"].Inventory["Ore:Deuterium1"]);
        }

        [Fact]
        public void TheMigratedBrainWritesOnlyTheRealKey()
        {
            var graph = new SpatialGraph();
            FactionState st = Load(graph);
            OreKeyRenames.Apply(st, graph);

            string json = JsonConvert.SerializeObject(
                FactionStore.ToBrainDoc(st, graph.OwnedBy("FCTM"), FactionStore.DefaultLogCap));

            Assert.DoesNotContain("\"Ore:Deuterium\"", json);
            Assert.DoesNotContain("\"O\":\"Deuterium\"", json);
            Assert.Contains("\"Ore:Deuterium1\"", json);
            Assert.Contains("\"O\":\"Deuterium1\"", json);
        }

        [Fact]
        public void RenamesFleetCargoStopsAndStandingOrders()
        {
            var graph = new SpatialGraph();
            FactionState st = Load(graph);
            st.PendingFleets.Add(new PendingFleetAction
            {
                Cargo = new Dictionary<string, long> { { "Ore:Deuterium", 40 }, { "Ore:Deuterium1", 2 } },
                PickupItemKey = "Ore:Deuterium",
                MineWeights = new Dictionary<string, double> { { "Deuterium", 1.0 } },
                RemainingStops = new List<FleetStop>
                {
                    new FleetStop { PickupItemKey = "Ore:Deuterium" },
                    new FleetStop { MineWeights = new Dictionary<string, double> { { "Ore:Deuterium", 0.5 }, { "Ore:Ice", 0.5 } } },
                },
            });
            st.StandingOrders.Add(new StandingOrder
            {
                ItemKey = "Ore:Deuterium",
                OreWeights = new Dictionary<string, double> { { "Deuterium", 30 } },
            });
            st.CentralBankDontSell.Add("Ore:Deuterium");
            st.CentralBankTargets["Ore:Deuterium"] = 10;

            OreKeyRenames.Result r = OreKeyRenames.Apply(st, graph);

            PendingFleetAction f = st.PendingFleets[0];
            Assert.Equal(42, f.Cargo["Ore:Deuterium1"]);
            Assert.Equal("Ore:Deuterium1", f.PickupItemKey);
            Assert.Equal(1.0, f.MineWeights["Deuterium1"]);
            Assert.Equal("Ore:Deuterium1", f.RemainingStops[0].PickupItemKey);
            Assert.Equal(0.5, f.RemainingStops[1].MineWeights["Ore:Deuterium1"]);
            Assert.Equal("Ore:Deuterium1", st.StandingOrders[0].ItemKey);
            Assert.Equal(30, st.StandingOrders[0].OreWeights["Deuterium1"]);
            Assert.Contains("Ore:Deuterium1", st.CentralBankDontSell);
            Assert.DoesNotContain("Ore:Deuterium", st.CentralBankDontSell);
            Assert.Equal(10, st.CentralBankTargets["Ore:Deuterium1"]);
            Assert.Equal(1, r.Fleets);
            Assert.Equal(1, r.Orders);
        }

        [Theory]
        [InlineData("Deuterium", "Deuterium1")]
        [InlineData("Ore:Deuterium", "Ore:Deuterium1")]
        [InlineData("Ore:Deuterium1", "Ore:Deuterium1")]
        [InlineData("Gas:Deuterium", "Gas:Deuterium")]
        [InlineData("Ingot:Deuterium", "Ingot:Deuterium")]
        [InlineData("Ore:Ice", "Ore:Ice")]
        public void CanonicalRenamesOnlyTheOreKeys(string key, string expected)
        {
            Assert.Equal(expected, OreKeyRenames.Canonical(key));
        }

        // ---- the world files ------------------------------------------------------------------

        private static List<WorldFeature> AuthoredFeatures(out string status)
        {
            return WorldFeatureFile.Parse(
                File.ReadAllText(TestSupport.RepoFile("instance/worlds/awl-factions-genesis/world_features.json")), out status);
        }

        [Fact]
        public void TheAuthoredWorldMintsDeuterium1()
        {
            string status;
            List<WorldFeature> features = AuthoredFeatures(out status);
            var geo = new WorldFeatureGeography(features, null);

            List<string> ores = geo.MintableOres.ToList();
            Assert.Contains("Deuterium1", ores);
            Assert.DoesNotContain("Deuterium", ores);
            Assert.DoesNotContain("renamed", status);   // the committed file needs no repair

            List<string> nests = features
                .Where(f => f.AllMaterials().Any(m => m.SubTypeId == "Deuterium1"))
                .Select(f => f.Name).OrderBy(x => x).ToList();
            Assert.Equal(new List<string> { "Far Nest Threnody", "Far Nest Umbra", "Far Nest Vigil" }, nests);
        }

        [Fact]
        public void TheRecipePlansDeuterium1ForTheFarNests()
        {
            string error;
            WorldRecipe recipe = WorldRecipe.Parse(
                File.ReadAllText(TestSupport.RepoFile("instance/worlds/awl-factions-genesis/world_recipe.json")), out error);
            Assert.Null(error);

            List<string> subtypes = recipe.Features
                .Where(f => f.Materials != null)
                .SelectMany(f => f.Materials).Select(m => m.SubTypeId).ToList();
            Assert.Equal(3, subtypes.Count(s => s == "Deuterium1"));
            Assert.DoesNotContain("Deuterium", subtypes);
        }

        [Fact]
        public void AWorldFileDeployedBeforeTheFixStillMintsDeuterium1()
        {
            string status;
            string stale = File.ReadAllText(TestSupport.RepoFile("instance/worlds/awl-factions-genesis/world_features.json"))
                .Replace("\"SubTypeId\": \"Deuterium1\"", "\"SubTypeId\": \"Deuterium\"");
            Assert.Contains("\"SubTypeId\": \"Deuterium\"", stale);

            List<WorldFeature> features = WorldFeatureFile.Parse(stale, out status);
            var geo = new WorldFeatureGeography(features, null);

            Assert.Contains("Deuterium1", geo.MintableOres);
            Assert.DoesNotContain("Deuterium", geo.MintableOres);
            Assert.Contains("3 material(s) renamed to their ore item", status);
        }
    }
}
