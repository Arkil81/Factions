using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class RestorationOwnerTests
    {
        [Fact]
        public void An_owner_paying_keeps_the_blocks()
        {
            Assert.Equal(7L, RestorationOwner.For(new long[] { 7 }, 7));
        }

        [Fact]
        public void A_co_owner_paying_keeps_the_blocks_even_when_not_first()
        {
            Assert.Equal(9L, RestorationOwner.For(new long[] { 7, 9 }, 9));
        }

        [Fact]
        public void A_payer_with_access_only_rebuilds_for_the_owner()
        {
            Assert.Equal(7L, RestorationOwner.For(new long[] { 7 }, 42));
        }

        [Fact]
        public void A_zero_leading_big_owner_is_skipped()
        {
            Assert.Equal(7L, RestorationOwner.For(new long[] { 0, 7 }, 42));
        }

        [Fact]
        public void A_ship_with_no_owner_is_rebuilt_for_the_payer()
        {
            Assert.Equal(42L, RestorationOwner.For(new long[0], 42));
            Assert.Equal(42L, RestorationOwner.For(null, 42));
            Assert.Equal(42L, RestorationOwner.For(new long[] { 0 }, 42));
        }
    }
}
