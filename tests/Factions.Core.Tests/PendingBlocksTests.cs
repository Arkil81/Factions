using System.Collections.Generic;
using System.Linq;
using FactionsUI.Build;
using Xunit;

namespace Factions.Core.Tests
{
    public class PendingBlocksTests
    {
        private const long Grid = 100;
        private const long Other = 200;
        private const string Armor = "CubeBlock/LargeBlockArmorBlock";
        private const string Plate = "Component/SteelPlate";

        private static PendingRequestBlock Block(long id, int x, string material = Plate) =>
            new PendingRequestBlock { EntityId = id, Min = new BlockCell(x, 0, 0), Definition = Armor, Material = material };

        private static List<PendingRequestBlock> Req(params PendingRequestBlock[] b) => b.ToList();

        private static readonly List<PendingBlock> Admitted = new List<PendingBlock>();
        private readonly List<KeyValuePair<PendingBlock, PendingEnd>> _ended = new List<KeyValuePair<PendingBlock, PendingEnd>>();

        private static System.Func<string, double> Holding(double n) => _ => n;

        [Fact]
        public void One_component_three_clicks_admits_one()
        {
            var l = new PendingBlocks();
            Assert.Equal(AdmitResult.Admitted, l.Admit(Grid, Req(Block(1, 0)), 0, Holding(1), Admitted));
            Assert.Equal(AdmitResult.NoMaterials, l.Admit(Grid, Req(Block(2, 1)), 0.1, Holding(1), Admitted));
            Assert.Equal(AdmitResult.NoMaterials, l.Admit(Grid, Req(Block(3, 2)), 0.2, Holding(1), Admitted));
            Assert.Equal(1, l.Count);
            Assert.Equal(1, l.Committed(Plate));
        }

        [Fact]
        public void A_reply_for_a_shown_block_is_recognised_and_others_are_not()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, Holding(5), Admitted);
            Assert.True(l.AnyPending(Grid, new HashSet<long> { 1 }));
            Assert.True(l.AnyPending(Grid, new HashSet<long> { 9, 1 }));
            Assert.False(l.AnyPending(Grid, new HashSet<long> { 9 }));
            Assert.False(l.AnyPending(Other, new HashSet<long> { 1 }));
            l.OnBuilt(Grid, new HashSet<long> { 1 }, _ended);
            Assert.False(l.AnyPending(Grid, new HashSet<long> { 1 }));
        }

        [Fact]
        public void Symmetry_pair_needs_both_components()
        {
            var l = new PendingBlocks();
            Assert.Equal(AdmitResult.NoMaterials, l.Admit(Grid, Req(Block(1, 0), Block(2, 5)), 0, Holding(1), Admitted));
            Assert.Equal(AdmitResult.Admitted, l.Admit(Grid, Req(Block(1, 0), Block(2, 5)), 0, Holding(2), Admitted));
            Assert.Equal(2, Admitted.Count);
            Assert.Equal(Admitted[0].Seq, Admitted[1].Seq);
        }

        [Fact]
        public void Creative_request_is_not_material_gated()
        {
            var l = new PendingBlocks();
            for (int i = 0; i < 5; i++)
                Assert.Equal(AdmitResult.Admitted, l.Admit(Grid, Req(Block(i + 1, i, null)), 0, null, Admitted));
            Assert.Equal(5, l.Count);
        }

        [Fact]
        public void A_second_click_into_a_pending_cell_draws_nothing()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, Holding(10), Admitted);
            Assert.Equal(AdmitResult.Duplicate, l.Admit(Grid, Req(Block(2, 0)), 0.1, Holding(10), Admitted));
            Assert.Equal(AdmitResult.PartlyDuplicate, l.Admit(Grid, Req(Block(3, 0), Block(4, 1)), 0.2, Holding(10), Admitted));
            Assert.Single(Admitted);
            Assert.Equal(4, Admitted[0].EntityId);
            Assert.Equal(AdmitResult.Admitted, l.Admit(Other, Req(Block(5, 0)), 0.3, Holding(10), Admitted));
        }

        [Fact]
        public void Built_confirms_by_entity_id_and_supersedes_older_requests_on_that_grid_only()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, null, Admitted);   // dropped silently by the server
            l.Admit(Other, Req(Block(2, 0)), 0, null, Admitted);  // another grid: untouched
            l.Admit(Grid, Req(Block(3, 1)), 1, null, Admitted);   // built
            l.Admit(Grid, Req(Block(4, 2)), 2, null, Admitted);   // newer: still waiting

            l.OnBuilt(Grid, new HashSet<long> { 3 }, _ended);

            Assert.Contains(_ended, e => e.Key.EntityId == 3 && e.Value == PendingEnd.Confirmed);
            Assert.Contains(_ended, e => e.Key.EntityId == 1 && e.Value == PendingEnd.Superseded);
            Assert.Equal(2, _ended.Count);
            Assert.Equal(new long[] { 2, 4 }, l.Items.Select(p => p.EntityId).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void Built_for_part_of_a_request_ends_the_unbuilt_sibling()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0), Block(2, 5)), 0, null, Admitted);
            l.OnBuilt(Grid, new HashSet<long> { 1 }, _ended);
            Assert.Equal(PendingEnd.Confirmed, _ended.Single(e => e.Key.EntityId == 1).Value);
            Assert.Equal(PendingEnd.Superseded, _ended.Single(e => e.Key.EntityId == 2).Value);
            Assert.Equal(0, l.Count);
        }

        [Fact]
        public void Someone_elses_blocks_end_nothing()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, null, Admitted);
            l.OnBuilt(Grid, new HashSet<long> { 999 }, _ended);
            Assert.Empty(_ended);
            Assert.Equal(1, l.Count);
        }

        [Fact]
        public void Refused_ends_the_oldest_request_on_its_grid()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0), Block(2, 5)), 0, null, Admitted);
            l.Admit(Grid, Req(Block(3, 1)), 1, null, Admitted);
            l.Admit(Other, Req(Block(4, 0)), 0, null, Admitted);
            l.OnRefused(Grid, _ended);
            Assert.Equal(new long[] { 1, 2 }, _ended.Select(e => e.Key.EntityId).OrderBy(x => x).ToArray());
            Assert.All(_ended, e => Assert.Equal(PendingEnd.Refused, e.Value));
            Assert.Equal(new long[] { 3, 4 }, l.Items.Select(p => p.EntityId).OrderBy(x => x).ToArray());
        }

        [Fact]
        public void Silent_drop_then_refusal_then_build_leaves_nothing_behind()
        {
            // A dropped silently, B refused with a notice, C built. Plain FIFO on the notice would
            // end A and leave B; the next reply (C) still clears whatever is older.
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, null, Admitted);
            l.Admit(Grid, Req(Block(2, 1)), 1, null, Admitted);
            l.Admit(Grid, Req(Block(3, 2)), 2, null, Admitted);
            l.OnRefused(Grid, _ended);
            l.OnBuilt(Grid, new HashSet<long> { 3 }, _ended);
            Assert.Equal(0, l.Count);
            Assert.Equal(PendingEnd.Confirmed, _ended.Single(e => e.Key.EntityId == 3).Value);
        }

        [Fact]
        public void Cell_filled_by_its_own_definition_confirms_and_supersedes_older()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, null, Admitted);
            l.Admit(Grid, Req(Block(2, 1)), 1, null, Admitted);
            PendingBlock second = l.Items.Single(p => p.EntityId == 2);
            l.OnCellFilled(second, Armor, _ended);
            Assert.Equal(PendingEnd.Confirmed, _ended.Single(e => e.Key.EntityId == 2).Value);
            Assert.Equal(PendingEnd.Superseded, _ended.Single(e => e.Key.EntityId == 1).Value);
        }

        [Fact]
        public void Cell_filled_by_another_block_ends_only_that_entry()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, null, Admitted);
            l.Admit(Grid, Req(Block(2, 1)), 1, null, Admitted);
            l.OnCellFilled(l.Items.Single(p => p.EntityId == 2), "CubeBlock/LargeBlockArmorSlope", _ended);
            Assert.Equal(PendingEnd.CellTaken, _ended.Single().Value);
            Assert.Equal(1, l.Count);
        }

        [Fact]
        public void Times_out_at_thirty_seconds()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 10, null, Admitted);
            l.Expire(39.9, _ended);
            Assert.Empty(_ended);
            l.Expire(40.0, _ended);
            Assert.Equal(PendingEnd.TimedOut, _ended.Single().Value);
        }

        [Fact]
        public void An_ended_block_frees_its_material_for_the_next_click()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, Holding(1), Admitted);
            l.OnRefused(Grid, _ended);
            Assert.Equal(AdmitResult.Admitted, l.Admit(Grid, Req(Block(2, 1)), 1, Holding(1), Admitted));
        }

        [Fact]
        public void Grid_gone_and_clear_end_everything_they_cover()
        {
            var l = new PendingBlocks();
            l.Admit(Grid, Req(Block(1, 0)), 0, null, Admitted);
            l.Admit(Other, Req(Block(2, 0)), 0, null, Admitted);
            l.OnGridGone(Grid, _ended);
            Assert.Equal(1, l.Count);
            l.Clear(_ended);
            Assert.Equal(0, l.Count);
            Assert.All(_ended, e => Assert.Equal(PendingEnd.Gone, e.Value));
        }

        [Fact]
        public void Capacity_bounds_the_ledger()
        {
            var l = new PendingBlocks();
            for (int i = 0; i < PendingBlocks.Capacity; i++)
                Assert.Equal(AdmitResult.Admitted, l.Admit(Grid, Req(Block(i + 1, i, null)), 0, null, Admitted));
            Assert.Equal(AdmitResult.Full, l.Admit(Grid, Req(Block(99999, 99999, null)), 0, null, Admitted));
        }
    }
}
