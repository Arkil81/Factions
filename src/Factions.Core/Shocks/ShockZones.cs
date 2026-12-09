namespace Factions.Core
{
    /// <summary>
    /// What a <see cref="ShockScopeKind.Zone"/> scope names (docs/world-shocks.md, Natural): either
    /// <see cref="Open"/>, open space away from every body, or one body's id
    /// (<see cref="PlanetRecord.Id"/>), the space near that body: its surface, its gravity well and the
    /// orbit band authored around it. Every place is in exactly one zone.
    ///
    /// <para>A node's zone is read off its classified fields (<see cref="Of"/>); a point's off the world's
    /// geometry (<see cref="At"/>), by the same precedence that places a node there, so a route sample
    /// beside a node falls in the node's zone.</para>
    /// </summary>
    public static class ShockZones
    {
        /// <summary>The open-space zone's name. No body id is this string.</summary>
        public const string Open = "open";

        /// <summary>The zone <paramref name="n"/> stands in: its body when it stands on, in the well of
        /// or in the orbit band of one (<see cref="SpatialNode.PlanetId"/> with a zone other than deep
        /// space), otherwise <see cref="Open"/>. Null for a null node.</summary>
        public static string Of(SpatialNode n)
        {
            if (n == null) return null;
            if (n.Zone == NodeZone.DeepSpace || string.IsNullOrEmpty(n.PlanetId)) return Open;
            return n.PlanetId;
        }

        /// <summary>The zone the point <paramref name="posKm"/> lies in: the nearest body when the world
        /// places it on a surface or in an orbit band (<see cref="WorldModel.PlaceableZoneAt"/>), otherwise
        /// <see cref="Open"/>. Costs one feature lookup, one gravity read and one nearest-body read.</summary>
        public static string At(WorldModel world, Vec3 posKm)
        {
            if (world == null) return Open;
            if (world.PlaceableZoneAt(posKm) == NodeZone.DeepSpace) return Open;
            string id = world.NearestPlanetId(posKm);
            return string.IsNullOrEmpty(id) ? Open : id;
        }

        /// <summary>True when <paramref name="n"/> lies inside <paramref name="scope"/>: owned by the
        /// faction, on the body, in the zone, or the node itself. False for a world, pair or item scope.</summary>
        public static bool Contains(ShockScope scope, SpatialNode n)
        {
            if (n == null || scope.A == null) return false;
            switch (scope.Kind)
            {
                case ShockScopeKind.Faction: return string.Equals(n.OwnerFactionTag, scope.A, System.StringComparison.Ordinal);
                case ShockScopeKind.Body: return string.Equals(n.PlanetId, scope.A, System.StringComparison.Ordinal);
                case ShockScopeKind.Zone: return string.Equals(Of(n), scope.A, System.StringComparison.Ordinal);
                case ShockScopeKind.Node: return string.Equals(n.Id, scope.A, System.StringComparison.Ordinal);
                default: return false;
            }
        }
    }
}
