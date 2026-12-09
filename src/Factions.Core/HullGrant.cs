using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Places granted combat hulls in a node's <see cref="SpatialNode.ShipStock"/>: the re-equip path
    /// shared by <see cref="Resurgence"/> (a landless resurgent faction's first node) and the shock
    /// engine's fleet windfall. A granted hull is an ordinary hull of the first combat-suitable prefab
    /// in the faction's pool; nothing marks it as granted.
    /// </summary>
    public static class HullGrant
    {
        /// <summary>The first prefab in <paramref name="pool"/> that is combat-suitable in
        /// <paramref name="catalogue"/>; null when none is, or the pool is null.</summary>
        public static string FirstCombatHull(IList<string> pool, IPrefabCatalogue catalogue)
        {
            if (pool == null) return null;
            for (int i = 0; i < pool.Count; i++)
                if (!string.IsNullOrEmpty(pool[i]) && ShipPool.IsCombatSuitable(catalogue, pool[i]))
                    return pool[i];
            return null;
        }

        /// <summary>Adds <paramref name="count"/> hulls of <paramref name="hull"/> to
        /// <paramref name="node"/>'s stock. Returns the hulls placed: <paramref name="count"/>, or 0 when
        /// there is no node, no hull or nothing to place.</summary>
        public static int Place(SpatialNode node, string hull, int count)
        {
            if (node == null || string.IsNullOrEmpty(hull) || count <= 0) return 0;
            int have;
            node.ShipStock.TryGetValue(hull, out have);
            node.ShipStock[hull] = have + count;
            return count;
        }

        /// <summary>Picks the first combat hull of <paramref name="pool"/> and places
        /// <paramref name="count"/> of it at <paramref name="node"/>. Returns the prefab placed, or null
        /// when the pool holds no combat hull; <paramref name="placed"/> is the hulls placed.</summary>
        public static string Grant(SpatialNode node, IList<string> pool, IPrefabCatalogue catalogue, int count, out int placed)
        {
            placed = 0;
            string hull = FirstCombatHull(pool, catalogue);
            if (hull != null) placed = Place(node, hull, count);
            return hull;
        }
    }
}
