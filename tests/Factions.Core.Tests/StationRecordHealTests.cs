using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-556: production Main lost EXP's record for N570 to Nexus's save sync, and the
    /// materialiser refused the node from then on: "faction EXP has no station #871441292257844438
    /// (0 station(s) on record)".</summary>
    public class StationRecordHealTests
    {
        private static SpatialNode Node(SpatialGraph g, string id, string owner, long station, string prefab = "Economy_SpaceStation_14")
        {
            SpatialNode n = g.Add(new Vec3(0, 0, 0), 0.5, id);
            n.OwnerFactionTag = owner;
            n.StableStationId = station;
            n.StationPrefabId = prefab;
            return n;
        }

        // The production case, with the one neighbour each exclusion protects paired in, so the
        // selector cannot pass by returning everything or nothing.
        [Fact]
        public void APlayerNodeWhoseStationNobodyHolds_IsSelected_AndNothingElse()
        {
            var g = new SpatialGraph();
            Node(g, "N570", "EXP", 871441292257844438);              // lost: selected
            Node(g, "N571", "EXP", 900000000000000001);              // held: left alone
            Node(g, "N602", "UNGD", 900000000000000002);             // NPC, lost: a purge's business
            Node(g, "N603", "EXP", 0);                               // never founded
            Node(g, "N604", "EXP", 900000000000000003, prefab: null); // no design to rebuild from
            var held = new HashSet<long> { 900000000000000001 };

            List<SpatialNode> missing = StationRecordHeal.MissingPlayerRecords(g.Nodes.Values,
                tag => tag == "EXP", held.Contains);

            Assert.Equal(new[] { "N570" }, missing.Select(n => n.Id).ToArray());
        }

        // Held anywhere counts as held: a record under another faction is the mirror's and the
        // alignment pass's to move, and building a second one would give the station two owners.
        [Fact]
        public void AStationHeldUnderAnotherFaction_IsNotRebuilt()
        {
            var g = new SpatialGraph();
            Node(g, "N570", "EXP", 871441292257844438);
            var heldByAnyone = new HashSet<long> { 871441292257844438 };

            Assert.Empty(StationRecordHeal.MissingPlayerRecords(g.Nodes.Values, tag => true, heldByAnyone.Contains));
        }
    }
}
