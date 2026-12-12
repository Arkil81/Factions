using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Removes the prototech tier from every node of a faction that does not build Factorum
    /// hulls, once per faction, at load.
    ///
    /// <para>The tier is demand-driven: a faction gets <see cref="NodeCapabilityKind.PrototechForge"/>
    /// or <see cref="NodeCapabilityKind.PrototechRefinery"/> through an investment request, and only a
    /// faction whose livery is mandatory (<see cref="PrefabFactionHint.LiveryIsMandatory"/>) builds the
    /// hulls that ask for one. Installs made by the brain's exploratory Develop pass before the pair
    /// left <see cref="FactionTuning.AllCapabilities"/>, and nodes captured with such an install, are
    /// what this removes (FAC-661).</para>
    ///
    /// <para>Runs while <see cref="FactionState.PrototechSwept"/> is false and sets it true, so an
    /// install made later through an investment request is never removed. Every capability removed
    /// writes one <c>PROTOTECH_SWEPT</c> line.</para></summary>
    public static class PrototechSweep
    {
        private static readonly NodeCapabilityKind[] Tier =
        {
            NodeCapabilityKind.PrototechForge,
            NodeCapabilityKind.PrototechRefinery,
        };

        /// <summary>Sweeps <paramref name="st"/>'s nodes in <paramref name="world"/> if it has not been
        /// swept; returns how many capabilities were removed.</summary>
        public static int Apply(FactionState st, WorldModel world, List<string> log)
        {
            if (st == null || world == null || st.PrototechSwept) return 0;
            st.PrototechSwept = true;
            if (PrefabFactionHint.LiveryIsMandatory(st.PersonalityId)) return 0;

            var owned = new List<SpatialNode>();
            foreach (SpatialNode n in world.Graph.Nodes.Values)
                if (string.Equals(n.OwnerFactionTag, st.Tag, StringComparison.Ordinal)) owned.Add(n);
            owned.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));

            int removed = 0;
            foreach (SpatialNode n in owned)
            {
                foreach (NodeCapabilityKind cap in Tier)
                {
                    int level;
                    if (!n.Capabilities.TryGetValue(cap, out level) || level <= 0) continue;
                    world.DismantleCapability(st.Tag, n.Id, cap);
                    removed++;
                    if (log != null)
                        log.Add("PROTOTECH_SWEPT " + st.Tag + " node=" + n.Id + " cap=" + cap + " level=" + level);
                }
            }
            return removed;
        }
    }
}
