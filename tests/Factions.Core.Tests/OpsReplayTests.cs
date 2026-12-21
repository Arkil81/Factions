using System;
using System.Collections.Generic;
using Factions.Core;
using Factions.Sim;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The ops-replay scenario's read-set capture and window survival (FAC-714): it names
    /// the field a staged Operations commit guard would have refused on, and the window length a
    /// cycle can have before the measured writes make a commit unlikely.</summary>
    public class OpsReplayTests
    {
        private static WorldModel World(out FactionState state)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            SpatialNode a = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "A");
            a.OwnerFactionTag = "F";
            SpatialNode b = world.Graph.Add(new Vec3(10, 0, 0), 1.0, "B");
            b.OwnerFactionTag = "F";
            state = new FactionState { Tag = "F" };
            return world;
        }

        private static DemandEntry Row(WorldModel world, int expiresMinutes)
        {
            return new DemandEntry
            {
                FactionTag = "F", Kind = "Item:Ore", NodeId = "A", Quantity = 40,
                ExpiresUtc = world.UtcNow.AddMinutes(expiresMinutes),
            };
        }

        [Fact]
        public void NoWrite_NoDifference()
        {
            FactionState st;
            WorldModel world = World(out st);
            world.Demand.Post(Row(world, 5));
            OpsReadSet before = OpsReadSet.Capture(st, world);
            OpsReadSet after = OpsReadSet.Capture(st, world);
            Assert.Null(before.FirstDifference(after));
            Assert.Empty(before.Changed(after));
            Assert.Equal(2, before.Nodes);
            Assert.Equal(1, before.DemandRows);
        }

        [Fact]
        public void AnInventoryWrite_IsNamedAsThatNodesInventory()
        {
            FactionState st;
            WorldModel world = World(out st);
            OpsReadSet before = OpsReadSet.Capture(st, world);
            world.AddNodeInventory("B", "Ore", 1);
            OpsReadSet after = OpsReadSet.Capture(st, world);
            Assert.Equal("node:B.inventory", before.FirstDifference(after));
            Assert.Equal(new List<string> { "node:B.inventory" }, before.Changed(after));
        }

        [Fact]
        public void ARowRepostedWithALaterExpiry_IsNamedAsItsExpiry()
        {
            FactionState st;
            WorldModel world = World(out st);
            world.Demand.Post(Row(world, 5));
            OpsReadSet before = OpsReadSet.Capture(st, world);
            world.Demand.Post(Row(world, 6));
            OpsReadSet after = OpsReadSet.Capture(st, world);
            Assert.Equal("demand:Item:Ore@A>.expires", before.FirstDifference(after));
        }

        [Fact]
        public void AnAddedRow_IsTheDemandSet()
        {
            FactionState st;
            WorldModel world = World(out st);
            OpsReadSet before = OpsReadSet.Capture(st, world);
            world.Demand.Post(Row(world, 5));
            OpsReadSet after = OpsReadSet.Capture(st, world);
            Assert.Equal("demands", before.FirstDifference(after));
        }

        [Fact]
        public void TheStructuralFilter_PassesOverAnInventoryWrite()
        {
            FactionState st;
            WorldModel world = World(out st);
            OpsReadSet before = OpsReadSet.Capture(st, world);
            world.AddNodeInventory("A", "Ore", 1);
            world.Graph.Nodes["A"].Capabilities[NodeCapabilityKind.Shipyard] = 1;
            OpsReadSet after = OpsReadSet.Capture(st, world);
            Assert.Equal("node:A.inventory", before.FirstDifference(after));
            Assert.Equal("node:A.capabilities", before.FirstDifference(after, OpsReadSet.IsStructural));
        }

        [Fact]
        public void ALostNode_IsTheNodeSet()
        {
            FactionState st;
            WorldModel world = World(out st);
            OpsReadSet before = OpsReadSet.Capture(st, world);
            world.Graph.Nodes["B"].OwnerFactionTag = "G";
            OpsReadSet after = OpsReadSet.Capture(st, world);
            Assert.Equal("nodes", before.FirstDifference(after, OpsReadSet.IsStructural));
        }

        [Fact]
        public void FieldClass_DropsTheIdentity()
        {
            Assert.Equal("node.inventory", OpsReadSet.FieldClass("node:N123.inventory"));
            Assert.Equal("demand.expires", OpsReadSet.FieldClass("demand:Item:Ore@N1>.expires"));
            Assert.Equal("fleet.stops", OpsReadSet.FieldClass("fleet:abc.stops"));
            Assert.Equal("demands", OpsReadSet.FieldClass("demands"));
            Assert.Equal("none", OpsReadSet.FieldClass(null));
        }

        [Fact]
        public void PeriodicWrites_HalveAWindowOfHalfThePeriod()
        {
            var times = new List<double>();
            for (int i = 1; i <= 10; i++) times.Add(i * 10.0);
            double half = WriteWindowSurvival.Survival(times, 0, 100, 5, 1);
            Assert.InRange(half, 0.45, 0.55);
            Assert.Equal(0.0, WriteWindowSurvival.Survival(times, 0, 100, 10, 1));
            Assert.InRange(WriteWindowSurvival.WindowAt(times, 0, 100, 0.5, 1, 1, 50), 5, 6);
        }

        [Fact]
        public void NoWrites_EveryWindowSurvives()
        {
            var none = new List<double>();
            Assert.Equal(1.0, WriteWindowSurvival.Survival(none, 0, 100, 30, 1));
            Assert.Equal(50, WriteWindowSurvival.WindowAt(none, 0, 100, 0.5, 1, 1, 50));
            Assert.True(double.IsNaN(WriteWindowSurvival.Survival(none, 0, 10, 30, 1)));
        }
    }
}
