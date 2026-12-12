using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The prototech tier is removed once, at load, from every faction that does not build
    /// Factorum hulls (FAC-661).</summary>
    public class PrototechSweepTests
    {
        private static WorldModel World()
        {
            return new WorldModel(new SeededRandom(7)) { Tuning = TestSupport.Tuning() };
        }

        private static SpatialNode Held(WorldModel w, string id, string owner, params NodeCapabilityKind[] caps)
        {
            SpatialNode n = w.Graph.Add(new Vec3(0, 0, 0), 0.5, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 1.0;
            n.StableStationId = 1;
            foreach (NodeCapabilityKind cap in caps) n.Capabilities[cap] = 1;
            return n;
        }

        private static FactionState Unswept(string tag, string personality)
        {
            return new FactionState { Tag = tag, PersonalityId = personality, PrototechSwept = false };
        }

        [Fact]
        public void AnUnsweptFaction_LosesThePrototechTier_AndKeepsEverythingElse()
        {
            WorldModel w = World();
            SpatialNode a = Held(w, "N103", "UVCO", NodeCapabilityKind.ManufactoryII,
                NodeCapabilityKind.RefineryII, NodeCapabilityKind.PrototechForge);
            a.Capabilities[NodeCapabilityKind.ManufactoryII] = 5;
            SpatialNode b = Held(w, "N200", "UVCO", NodeCapabilityKind.PrototechRefinery);
            FactionState st = Unswept("UVCO", "mercantile");
            var log = new List<string>();

            int removed = PrototechSweep.Apply(st, w, log);

            Assert.Equal(2, removed);
            Assert.False(a.Capabilities.ContainsKey(NodeCapabilityKind.PrototechForge));
            Assert.False(b.Capabilities.ContainsKey(NodeCapabilityKind.PrototechRefinery));
            Assert.Equal(5, a.Capabilities[NodeCapabilityKind.ManufactoryII]);
            Assert.Equal(1, a.Capabilities[NodeCapabilityKind.RefineryII]);
            Assert.Equal(new[]
            {
                "PROTOTECH_SWEPT UVCO node=N103 cap=PrototechForge level=1",
                "PROTOTECH_SWEPT UVCO node=N200 cap=PrototechRefinery level=1",
            }, log);
            Assert.True(st.PrototechSwept);
        }

        [Fact]
        public void TheFactorum_KeepsItsTier()
        {
            WorldModel w = World();
            SpatialNode n = Held(w, "N036", "FCTM", NodeCapabilityKind.PrototechForge, NodeCapabilityKind.PrototechRefinery);
            FactionState st = Unswept("FCTM", "factorum");

            int removed = PrototechSweep.Apply(st, w, new List<string>());

            Assert.Equal(0, removed);
            Assert.True(n.Capabilities.ContainsKey(NodeCapabilityKind.PrototechForge));
            Assert.True(n.Capabilities.ContainsKey(NodeCapabilityKind.PrototechRefinery));
            Assert.True(st.PrototechSwept);
        }

        [Fact]
        public void OnlyTheSweptFactionsNodes_AreTouched()
        {
            WorldModel w = World();
            Held(w, "N1", "UVCO", NodeCapabilityKind.PrototechForge);
            SpatialNode other = Held(w, "N2", "IMPR", NodeCapabilityKind.PrototechForge);

            PrototechSweep.Apply(Unswept("UVCO", "mercantile"), w, new List<string>());

            Assert.True(other.Capabilities.ContainsKey(NodeCapabilityKind.PrototechForge));
        }

        [Fact]
        public void ASweptFaction_IsNeverSweptAgain()
        {
            WorldModel w = World();
            FactionState st = Unswept("UVCO", "mercantile");
            PrototechSweep.Apply(st, w, new List<string>());
            // An install made afterwards, through an investment request.
            SpatialNode n = Held(w, "N1", "UVCO", NodeCapabilityKind.PrototechForge);

            int removed = PrototechSweep.Apply(st, w, new List<string>());

            Assert.Equal(0, removed);
            Assert.True(n.Capabilities.ContainsKey(NodeCapabilityKind.PrototechForge));
        }

        [Fact]
        public void AFactionCreatedInMemory_StartsSwept()
        {
            Assert.True(new FactionState { Tag = "NEW" }.PrototechSwept);
        }

        [Fact]
        public void ABrainWrittenBeforeTheField_LoadsUnswept_AndASweptOneRoundTrips()
        {
            var graph = new SpatialGraph();
            var st = new FactionState { Tag = "UVCO", PersonalityId = "mercantile" };

            BrainDoc doc = FactionStore.ToBrainDoc(st, new List<SpatialNode>(), FactionStore.DefaultLogCap);
            Assert.True(doc.PrototechSwept);
            Assert.True(FactionStore.ApplyBrainDoc(doc, graph).PrototechSwept);

            doc.PrototechSwept = null;
            Assert.False(FactionStore.ApplyBrainDoc(doc, graph).PrototechSwept);
        }
    }
}
