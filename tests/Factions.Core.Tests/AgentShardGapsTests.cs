using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-693: fauna and delivery waypoints read the agent's snapshot graph, and a client on
    /// a Nexus agent is granted feature rock by the agent that materialises it.</summary>
    public class AgentShardGapsTests
    {
        private static SpatialGraph Snapshot()
        {
            var g = new SpatialGraph();
            SpatialNode a = g.Add(new Vec3(10, 0, 0), 1, "N001");
            a.DisplayName = "Kessler Yard";
            a.StableStationId = 4242;
            g.Add(new Vec3(0, 30, 0), 1, "N002");
            return g;
        }

        [Fact]
        public void Deferred_ReadsTheAgentSnapshot_NotTheAbsentRuntime()
        {
            SpatialGraph agent = Snapshot();
            Assert.Same(agent, ShardNodeGraph.For(true, null, agent));
            var own = new SpatialGraph();
            Assert.Same(own, ShardNodeGraph.For(false, own, agent));
        }

        [Fact]
        public void AwayFromNodes_MatchesOnAnAgent_FromTheSnapshotGraph()
        {
            FaunaRule wolves = new FaunaRule { Animals = new List<string> { "Wolf" },
                                               Where = new FaunaArea { AwayFromNodesKm = 2 } };
            var recipe = new WorldRecipe { WorldSeed = 1, Planets = new List<RecipePlanet>
            {
                new RecipePlanet { Name = "Tellus", Definition = "Tellus", DiameterKm = 30,
                                   Fauna = new List<FaunaRule> { wolves } },
            } };
            FaunaPolicy policy; string why;
            Assert.True(FaunaPolicy.TryBuild(recipe, out policy, out why), why);
            FaunaPolicy.Entry body;
            Assert.True(policy.TryGetBody("Tellus", 0, out body));

            // An agent: no runtime, the authority's snapshot in hand.
            SpatialGraph graph = ShardNodeGraph.For(true, null, Snapshot());
            double? far = ShardNodeGraph.NearestNodeKm(graph, new Vec3(15, 0, 0));
            double? near = ShardNodeGraph.NearestNodeKm(graph, new Vec3(11, 0, 0));
            Assert.Equal(5.0, far.Value, 6);
            Assert.Equal(1.0, near.Value, 6);

            Assert.Same(wolves, FaunaPolicy.Match(body, new FaunaSite { NearestNodeKm = far }));
            Assert.Null(FaunaPolicy.Match(body, new FaunaSite { NearestNodeKm = near }));
            Assert.Null(ShardNodeGraph.NearestNodeKm(null, new Vec3(0, 0, 0)));
            Assert.Null(ShardNodeGraph.NearestNodeKm(new SpatialGraph(), new Vec3(0, 0, 0)));
        }

        [Fact]
        public void DeliveryWaypoint_NamesItsNode_FromTheSnapshotGraph()
        {
            SpatialGraph graph = ShardNodeGraph.For(true, null, Snapshot());
            Assert.Equal("Kessler Yard", PlayerScanner.NodeName(ShardNodeGraph.NodeByStation(graph, 4242)));
            Assert.Null(ShardNodeGraph.NodeByStation(graph, 7));
            Assert.Null(ShardNodeGraph.NodeByStation(graph, 0));
            Assert.Null(ShardNodeGraph.NodeByStation(null, 4242));
        }

        [Fact]
        public void ClientOnAnAgent_IsGrantedFeatureRock_ByTheAgent()
        {
            int protocol = FactionsWire.ProtocolVersion;
            WireFeatures authorityAdvertises = UplinkFeatureSets.AgentServed | WireFeatures.Diplomacy
                                             | WireFeatures.StatusPanel;

            WireFeatures agentFirst = UplinkFeatureSets.Grant(UplinkFeatureSets.AgentServed, false, protocol);
            Assert.NotEqual(WireFeatures.None, agentFirst & WireFeatures.FeatureRock);

            // The authority does not serve rock to a relayed client: it is not its rock.
            WireFeatures authority = UplinkFeatureSets.Grant(authorityAdvertises, true, protocol);
            Assert.Equal(WireFeatures.None, authority & WireFeatures.FeatureRock);
            Assert.NotEqual(WireFeatures.None, authority & WireFeatures.Diplomacy);

            WireFeatures merged = UplinkFeatureSets.MergeRelayed(agentFirst, authority, protocol);
            Assert.NotEqual(WireFeatures.None, merged & WireFeatures.FeatureRock);
            Assert.NotEqual(WireFeatures.None, merged & WireFeatures.Diplomacy);
            Assert.NotEqual(WireFeatures.None, merged & WireFeatures.StatusPanel);
        }

        [Fact]
        public void NothingIsWithheldRemotely_ThatTheAgentDoesNotServe()
        {
            Assert.Equal(WireFeatures.None, UplinkFeatureSets.RemoteWithheld & ~UplinkFeatureSets.AgentServed);
            Assert.Equal(UplinkFeatureSets.AgentLocal, UplinkFeatureSets.AgentServed & UplinkFeatureSets.AgentLocal);
        }
    }
}
