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

        /// <summary>An item a Stock order keeps here gets a row even with none held, after the holdings,
        /// by key; a wanted key that is held is not listed twice.</summary>
        [Fact]
        public void A_wanted_key_held_nowhere_gets_a_zero_row_after_the_holdings()
        {
            var routable = new Dictionary<string, long> { { "Comp:SteelPlate", 500 }, { "Ore:Iron", 90 } };
            List<StockHolding> rows = NodeStockRows.Merge(routable, null,
                new[] { "Ore:Iron", "Metal:Nickel", "Comp:Motor" }, FactionsWire.MaxStockItemsPerNode);

            Assert.Equal(4, rows.Count);
            Assert.Equal("Comp:SteelPlate", rows[0].Key);
            Assert.Equal("Ore:Iron", rows[1].Key);
            Assert.Equal(90L, rows[1].Quantity);
            Assert.Equal("Comp:Motor", rows[2].Key);
            Assert.Equal(0L, rows[2].Quantity);
            Assert.Equal(0L, rows[2].Reserved);
            Assert.Equal("Metal:Nickel", rows[3].Key);
        }

        /// <summary>At the bound, the smallest holdings give way: the row the player sets a want on is
        /// never the one cut.</summary>
        [Fact]
        public void At_the_bound_holdings_give_way_to_wanted_rows()
        {
            var routable = Holdings(FactionsWire.MaxStockItemsPerNode, 100000);
            List<StockHolding> rows = NodeStockRows.Merge(routable, null, new[] { "Comp:Wanted" },
                FactionsWire.MaxStockItemsPerNode);

            Assert.Equal(FactionsWire.MaxStockItemsPerNode, rows.Count);
            Assert.Equal("Comp:Wanted", rows[rows.Count - 1].Key);
            Assert.Equal("Comp:Item000", rows[0].Key);
        }

        [Fact]
        public void With_nothing_wanted_the_rows_are_the_holdings()
        {
            var routable = Holdings(3, 10);
            Assert.Equal(3, NodeStockRows.Merge(routable, null, new string[0], 40).Count);
            Assert.Equal(3, NodeStockRows.Merge(routable, null, null, 40).Count);
        }
    }
}
