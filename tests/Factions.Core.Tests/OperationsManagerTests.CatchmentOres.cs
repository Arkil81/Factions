using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The ores a Mine hub can reach (PRD-2): the pick-list the new-order dialog offers,
    /// drawn from the scan's own catchment so an ore offered is one an order naming it can be
    /// given.</summary>
    public partial class OperationsManagerTests
    {
        [Fact]
        public void MineCatchmentOres_CountsDepositsPerOreInReach_MostFirst_AndAgreesWithTheFlag()
        {
            var world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            world.Tuning.MineSearchRadiusKm = 50;
            SpatialNode hub = AddNodeAt(world, "Hub", new Vec3(0, 0, 0));
            SpatialNode iron = AddOreFieldNode(world, "Iron1", new Vec3(10, 0, 0));
            SpatialNode mixed = AddOreFieldNode(world, "Mixed", new Vec3(20, 0, 0));
            mixed.Deposit = GroundHolding("Iron", "Nickel");
            SpatialNode far = AddOreFieldNode(world, "Far", new Vec3(1000, 0, 0));
            far.Deposit = GroundHolding("Cobalt");
            var owned = new List<SpatialNode> { hub, iron, mixed, far };

            List<KeyValuePair<string, int>> ores = OperationsManager.MineCatchmentOres(hub, owned, world.Tuning);

            // Every ore a deposit in reach yields in its natural mix, stone included (an iron field
            // yields it too); the far cobalt field is out of reach. Ties order by key.
            Assert.Equal(new[] { "Ore:Iron", "Ore:Stone", "Ore:Nickel" }, ores.Select(o => o.Key).ToArray());
            Assert.Equal(new[] { 2, 2, 1 }, ores.Select(o => o.Value).ToArray());
            Assert.True(OperationsManager.HasMineCatchment(hub, owned, world.Tuning));

            // A hub with nothing in reach: no ores, and no flag either.
            SpatialNode lonely = AddNodeAt(world, "Lonely", new Vec3(0, 500, 0));
            Assert.Empty(OperationsManager.MineCatchmentOres(lonely, owned, world.Tuning));
            Assert.False(OperationsManager.HasMineCatchment(lonely, owned, world.Tuning));
        }

        /// <summary>The name the pick-list puts in the weight list parses back to the key it came
        /// from, on both sides of the wire.</summary>
        [Fact]
        public void OreToken_ParsesBackToItsKey_AndAKeyATokenCannotNameIsNotOffered()
        {
            string name = OreWeightSpec.TokenName("Ore:Iron");
            Assert.Equal("Iron", name);
            Assert.Equal(name, CampaignText.OreToken("Ore:Iron"));
            Dictionary<string, double> weights;
            string error;
            Assert.True(OreWeightSpec.TryParse(CampaignText.AddOre("", name), out weights, out error));
            Assert.Equal("Ore:Iron", Assert.Single(weights.Keys));

            Assert.Null(OreWeightSpec.TokenName("Ingot:Iron"));
            Assert.Null(CampaignText.OreToken("Ingot:Iron"));
            Assert.Null(OreWeightSpec.TokenName("Ore:"));
        }
    }
}
