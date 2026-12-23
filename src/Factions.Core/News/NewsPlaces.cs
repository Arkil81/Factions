namespace Factions.Core
{
    /// <summary>How a headline names a station: its display name and the region it stands in, such as
    /// <c>Blackwake Haven in the Cauldron Ring</c>. Never a node id or a position.</summary>
    public static class NewsPlaces
    {
        /// <summary>The station's name and region; null when the node is unknown or has no name of its
        /// own, so the caller words around it. A station in a <see cref="WorldFeature.Domain"/> region is
        /// named without the region: players discover those for themselves.</summary>
        public static string Station(WorldModel world, string nodeId)
        {
            SpatialNode node;
            if (world == null || world.Graph == null || string.IsNullOrEmpty(nodeId)
                || !world.Graph.Nodes.TryGetValue(nodeId, out node)) return null;
            string name = PlayerScanner.NodeName(node);
            if (name == null) return null;
            string region = Region(world, node);
            return region == null ? name : name + " " + region;
        }

        /// <summary><c>in the Cauldron Ring</c>, <c>in Agni Orbit</c>, <c>on Tellus</c>, <c>in orbit of
        /// Tellus</c> or <c>in deep space</c>; null when the region is not for telling or not known.</summary>
        public static string Region(WorldModel world, SpatialNode node)
        {
            if (!string.IsNullOrEmpty(node.FeatureKey))
            {
                if (world.Features != null && world.Features.IsDomain(node.FeatureKey)) return null;
                bool orbit = node.FeatureKey.EndsWith(" Orbit", System.StringComparison.OrdinalIgnoreCase);
                return (orbit ? "in " : "in the ") + node.FeatureKey;
            }
            if (node.Zone == NodeZone.DeepSpace) return "in deep space";
            string body = Body(world, node.PlanetId);
            if (body == null) return null;
            return (node.Zone == NodeZone.Surface ? "on " : "in orbit of ") + body;
        }

        /// <summary>A body's name. Most worlds leave SE's default name, <c>Planet</c>, on every body; the
        /// generator is the name players know there.</summary>
        private static string Body(WorldModel world, string planetId)
        {
            if (string.IsNullOrEmpty(planetId) || world.Planets == null) return null;
            foreach (PlanetRecord p in world.Planets.Planets)
            {
                if (p == null || p.Id != planetId) continue;
                bool named = !string.IsNullOrEmpty(p.Name) && p.Name != "Planet";
                string body = named ? p.Name : p.Generator;
                return string.IsNullOrEmpty(body) ? null : body;
            }
            return null;
        }
    }
}
