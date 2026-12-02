using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A cut and paste on a standing station is adopted, not spawned over (FAC-581).</summary>
    public class StationReplacementTests
    {
        private static ReplacementCandidate Copy(long id, int blocks = 1318)
        {
            return new ReplacementCandidate { EntityId = id, Blocks = blocks, SameGridSize = true, Static = true };
        }

        private static long Pick(params ReplacementCandidate[] candidates)
        {
            return StationReplacement.Pick(1318, new List<ReplacementCandidate>(candidates));
        }

        [Fact]
        public void The_pasted_copy_is_the_station()
        {
            Assert.Equal(2459534119026001892, Pick(Copy(2459534119026001892)));
        }

        [Fact]
        public void Nothing_standing_there_is_no_replacement()
        {
            Assert.Equal(0, Pick());
            Assert.Equal(0, StationReplacement.Pick(1318, null));
        }

        [Fact]
        public void A_fragment_at_the_same_origin_is_not_the_station()
        {
            Assert.Equal(0, Pick(Copy(1, 3), Copy(2, 1)));
            Assert.Equal(3, Pick(Copy(1, 3), Copy(3)));
        }

        [Fact]
        public void A_station_damaged_before_the_paste_is_still_found()
        {
            Assert.Equal(1, Pick(Copy(1, 1200)));
        }

        [Fact]
        public void Of_two_copies_the_larger_is_taken()
        {
            Assert.Equal(2, Pick(Copy(1, 1300), Copy(2, 1318)));
        }

        [Fact]
        public void A_grid_somewhere_else_is_not_it()
        {
            ReplacementCandidate c = Copy(1);
            c.DistanceM = 5;
            Assert.Equal(0, Pick(c));
        }

        [Fact]
        public void A_ship_a_small_grid_and_another_station_are_not_it()
        {
            ReplacementCandidate ship = Copy(1); ship.Static = false;
            ReplacementCandidate small = Copy(2); small.SameGridSize = false;
            ReplacementCandidate other = Copy(3); other.Tracked = true;
            Assert.Equal(0, Pick(ship, small, other));
        }

        [Fact]
        public void A_vanished_grid_is_waited_for_and_then_given_up()
        {
            Assert.True(StationReplacement.Waiting(0.3));
            Assert.False(StationReplacement.Waiting(StationReplacement.WaitSeconds));
        }
    }
}
