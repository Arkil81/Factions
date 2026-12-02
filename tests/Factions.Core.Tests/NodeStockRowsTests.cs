using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The station window's Stock rows (FAC-574, audit STN-17): the host used to cut the
    /// list to the 40 largest holdings, and the window counted its tab and its for-sale line from the
    /// cut list.</summary>
    public class NodeStockRowsTests
    {
        private static Dictionary<string, long> Holdings(int count, long first)
        {
            var d = new Dictionary<string, long>();
            for (int i = 0; i < count; i++) d["Comp:Item" + i.ToString("D3")] = first - i;
            return d;
        }

        /// <summary>The characteristic failure: a node holding more than forty keys lost the tail.
        /// At the bound the host passes, every key survives, so the client's counts are the node's.</summary>
        [Fact]
        public void A_long_tail_is_sent_whole_at_the_wire_bound()
        {
            var routable = Holdings(60, 1000);
            List<StockHolding> rows = NodeStockRows.Merge(routable, null, FactionsWire.MaxStockItemsPerNode);
            Assert.Equal(60, rows.Count);
            Assert.Equal("Comp:Item000", rows[0].Key);
            Assert.Equal("Comp:Item059", rows[59].Key);
        }

        /// <summary>Whatever the host sends must be readable: past the reader's bound the message is
        /// refused whole, so the cap the host passes is that bound and not a smaller head.</summary>
        [Fact]
        public void The_host_bound_is_the_readers_bound()
        {
            var routable = Holdings(FactionsWire.MaxStockItemsPerNode + 5, 100000);
            List<StockHolding> rows = NodeStockRows.Merge(routable, null, FactionsWire.MaxStockItemsPerNode);
            Assert.Equal(FactionsWire.MaxStockItemsPerNode, rows.Count);
        }

        [Fact]
        public void Reserved_merges_into_its_key_and_reserved_only_keys_are_listed()
        {
            var routable = new Dictionary<string, long> { { "Ingot:Iron", 50 }, { "Ore:Ice", 0 } };
            var reserved = new Dictionary<string, long> { { "Ingot:Iron", 30 }, { "Comp:Motor", 200 } };
            List<StockHolding> rows = NodeStockRows.Merge(routable, reserved, 1024);

            Assert.Equal(2, rows.Count);
            Assert.Equal("Comp:Motor", rows[0].Key);
            Assert.Equal(0, rows[0].Quantity);
            Assert.Equal(200, rows[0].Reserved);
            Assert.Equal("Ingot:Iron", rows[1].Key);
            Assert.Equal(50, rows[1].Quantity);
            Assert.Equal(30, rows[1].Reserved);
        }

        /// <summary>Equal holdings keep one order between snapshots, so the client's change check
        /// does not redraw an unchanged table.</summary>
        [Fact]
        public void Ties_order_by_key()
        {
            var routable = new Dictionary<string, long> { { "Ore:Iron", 10 }, { "Ore:Cobalt", 10 }, { "Ore:Gold", 10 } };
            List<StockHolding> rows = NodeStockRows.Merge(routable, null, 1024);
            Assert.Equal(new[] { "Ore:Cobalt", "Ore:Gold", "Ore:Iron" }, rows.ConvertAll(r => r.Key).ToArray());
        }
    }
}
