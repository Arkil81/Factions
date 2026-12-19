using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// What an install spends (<see cref="InstallMaterials.Consume"/>): the same two pools the gate
    /// sums, reserved first. Before it the player path spent no materials and the brain path spent
    /// only the reserved share of a BOM key, so stock that passed the gate from routable inventory
    /// was installed for nothing.
    /// </summary>
    public class InstallMaterialsConsumeTests
    {
        private const string Plate = "Comp:SteelPlate";
        private const string Grid  = "Comp:MetalGrid";

        private static SpatialNode Owned(WorldModel world, string id, string tag)
        {
            SpatialNode node = world.Graph.Add(new Vec3(0, 0, 0), 1.0, id);
            node.OwnerFactionTag = tag;
            node.HoldStrength = 1.0;
            node.StableStationId = 1;
            return node;
        }

        private static WorldModel BomWorld()
        {
            WorldModel world = TestSupport.World();
            world.Tuning.InstallBoms[NodeCapabilityKind.Refinery] = new Dictionary<string, long>
            {
                [Plate] = 100,
                [Grid] = 10,
            };
            return world;
        }

        [Fact]
        public void BomInstall_SpendsReservedFirst_ThenRoutable()
        {
            WorldModel world = BomWorld();
            SpatialNode n = Owned(world, "N1", "F");
            n.ReservedInventory[Plate] = 60;
            n.Inventory[Plate] = 70;
            n.Inventory[Grid] = 10;

            long taken = InstallMaterials.Consume(world, world.Tuning, "F", NodeCapabilityKind.Refinery, "N1");

            Assert.Equal(110, taken);
            Assert.Equal(0, n.ReservedInventory[Plate]);
            Assert.Equal(30, n.Inventory[Plate]);
            Assert.Equal(0, n.Inventory[Grid]);
        }

        [Fact]
        public void BomInstall_PassedOnRoutableStockAlone_IsNotFree()
        {
            WorldModel world = BomWorld();
            SpatialNode n = Owned(world, "N1", "F");
            n.Inventory[Plate] = 100;
            n.Inventory[Grid] = 10;

            InstallMaterials.Consume(world, world.Tuning, "F", NodeCapabilityKind.Refinery, "N1");

            Assert.Equal(0, world.GetFactionInventoryByKey("F", Plate));
            Assert.Equal(0, world.GetFactionInventoryByKey("F", Grid));
        }

        [Fact]
        public void BomInstall_TakesRoutableStockAtTheInstallingStationFirst()
        {
            WorldModel world = BomWorld();
            SpatialNode other = Owned(world, "N1", "F");
            SpatialNode here = Owned(world, "N2", "F");
            other.Inventory[Plate] = 100;
            here.Inventory[Plate] = 80;
            here.Inventory[Grid] = 10;

            InstallMaterials.Consume(world, world.Tuning, "F", NodeCapabilityKind.Refinery, "N2");

            Assert.Equal(0, here.Inventory[Plate]);
            Assert.Equal(80, other.Inventory[Plate]);
        }

        [Fact]
        public void BomInstall_NeverTakesAnotherFactionsStock()
        {
            WorldModel world = BomWorld();
            SpatialNode mine = Owned(world, "N1", "F");
            SpatialNode theirs = Owned(world, "N2", "G");
            mine.Inventory[Plate] = 100;
            mine.Inventory[Grid] = 10;
            theirs.Inventory[Plate] = 500;

            InstallMaterials.Consume(world, world.Tuning, "F", NodeCapabilityKind.Refinery, "N2");

            Assert.Equal(500, theirs.Inventory[Plate]);
            Assert.Equal(0, mine.Inventory[Plate]);
        }

        [Fact]
        public void FlatCostInstall_SpendsTheGatedAmount()
        {
            WorldModel world = TestSupport.World();
            SpatialNode n = Owned(world, "N1", "F");
            n.Inventory["Ore:Iron"] = 450;
            long need = world.Tuning.InstallCostFor(NodeCapabilityKind.Refinery, ItemKind.Ore);
            Assert.True(need > 0);

            long taken = InstallMaterials.Consume(world, world.Tuning, "F", NodeCapabilityKind.Refinery, "N1");

            Assert.Equal(need, taken);
            Assert.Equal(450 - need, world.GetInventory("F", ItemKind.Ore));
        }
    }
}
