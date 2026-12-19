using System;

namespace Factions.Core
{
    /// <summary>
    /// The node graph a process reads when a player-facing feature asks about nodes. The simulating
    /// server reads its own world; a Nexus agent has no runtime and reads the authority's latest
    /// snapshot instead (<c>AgentHands.Graph</c>). A feature that reads only the runtime silently
    /// does nothing on an agent, which is the gap FAC-693 closed for fauna and delivery waypoints.
    /// </summary>
    public static class ShardNodeGraph
    {
        /// <summary>The graph to read: <paramref name="agentSnapshot"/> while the simulation is
        /// deferred, <paramref name="simulated"/> otherwise. Null when the chosen one is absent.</summary>
        public static SpatialGraph For(bool deferred, SpatialGraph simulated, SpatialGraph agentSnapshot)
        {
            return deferred ? agentSnapshot : simulated;
        }

        /// <summary>Distance in km from <paramref name="hereKm"/> to the nearest node, or null when
        /// there is no graph or it has no nodes.</summary>
        public static double? NearestNodeKm(SpatialGraph graph, Vec3 hereKm)
        {
            if (graph == null || graph.Nodes == null) return null;
            double best = double.MaxValue;
            foreach (SpatialNode n in graph.Nodes.Values)
            {
                if (n == null) continue;
                double d2 = n.Position.DistanceSquaredTo(hereKm);
                if (d2 < best) best = d2;
            }
            return best == double.MaxValue ? (double?)null : Math.Sqrt(best);
        }

        /// <summary>The node whose standing station is SE station <paramref name="stationId"/>, or
        /// null.</summary>
        public static SpatialNode NodeByStation(SpatialGraph graph, long stationId)
        {
            if (graph == null || graph.Nodes == null || stationId == 0) return null;
            foreach (SpatialNode n in graph.Nodes.Values)
                if (n != null && n.StableStationId == stationId) return n;
            return null;
        }
    }
}
