using System;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    public class NodeStockRelayTests
    {
        private const long StoreGrid = 112233445566778899;

        private static string Read(byte[] request, out long stationId)
        {
            string nodeId;
            Assert.True(FactionsWire.TryReadNodeStockRequest(request, out stationId, out nodeId));
            return nodeId;
        }

        [Fact]
        public void AStoreAskingByAGridThisServerStands_NamesItsNode_AndKeepsTheId()
        {
            byte[] sent = FactionsWire.WriteNodeStockRequest(StoreGrid, "");

            byte[] forwarded = NodeStockRelay.NameNode(sent, id => id == StoreGrid ? "N570" : null);

            long stationId;
            Assert.Equal("N570", Read(forwarded, out stationId));
            Assert.Equal(StoreGrid, stationId);
        }

        [Fact]
        public void AnIdThisServerDoesNotStand_GoesOnUnchanged()
        {
            byte[] sent = FactionsWire.WriteNodeStockRequest(871441292257844438, "");

            Assert.Same(sent, NodeStockRelay.NameNode(sent, id => null));
        }

        [Fact]
        public void TheNodeWindowsRequest_IsNeverRenamed()
        {
            byte[] sent = FactionsWire.WriteNodeStockRequest(0L, "N096");
            Func<long, string> lookup = id => { throw new InvalidOperationException("no lookup for a named node"); };

            Assert.Same(sent, NodeStockRelay.NameNode(sent, lookup));
        }

        [Fact]
        public void AnUnreadableRequest_GoesOnUnchanged_ForTheAuthorityToRefuse()
        {
            var sent = new byte[] { 1, 2, 3 };

            Assert.Same(sent, NodeStockRelay.NameNode(sent, id => "N570"));
        }
    }
}
