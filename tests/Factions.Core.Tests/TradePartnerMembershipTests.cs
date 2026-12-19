using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// FAC-540: whether a faction is on another's trade-partner list depends on reach, relation and
    /// embargo. The resource-value score only orders the list. A player faction whose only station
    /// had zero resource value scored exactly 0, every NPC dropped it, and no NPC sell pass ever
    /// read its demand.
    ///
    /// <para>The NPC's list is COMPUTED here, never hand-written. The FAC-298 supply test hand-writes
    /// it, which is exactly why it could not see this.</para>
    /// </summary>
    public class TradePartnerMembershipTests
    {
        private static void ComputeTradePriority(FactionState s, IWorldView world, FactionTuning t)
        {
            MethodInfo m = typeof(FactionBrain).GetMethod("ComputeTradePriority",
                BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(m);
            TestSupport.KnowingAll(s, world);
            m.Invoke(null, new object[] { s, world, t, true });
        }

        private static FactionState Player(string tag)
        {
            FactionState st = TradeTest.State(tag);
            st.IsPlayerFaction = true;
            st.CentralBankRecentIncome = 1_000_000;
            return st;
        }

        [Fact]
        public void APartnerWhoseOnlyNodeHasNoResourceValue_IsStillListed()
        {
            FactionTuning tuning = TestSupport.Tuning();
            WorldModel world = TradeTest.World();
            world.Tuning = tuning;
            TradeTest.Node(world, "N1", "N");
            TradeTest.Node(world, "P1", "P", x: 10).ResourceValue = 0.0;   // the helper's default is 0.8
            FactionState npc = TradeTest.State("N");

            ComputeTradePriority(npc, world, tuning);

            TradePriorityEntry entry = Assert.Single(npc.TradePriority);
            Assert.Equal("P", entry.PartnerTag);
            Assert.Equal(0.0, entry.Score);
        }

        // The reach gate still holds: zero resource value does not make a partner out of reach
        // visible. Measured in this fixture, reach is exactly 0 by 50 km.
        [Fact]
        public void APartnerOutOfReach_IsStillNotListed()
        {
            FactionTuning tuning = TestSupport.Tuning();
            WorldModel world = TradeTest.World();
            world.Tuning = tuning;
            TradeTest.Node(world, "N1", "N");
            TradeTest.Node(world, "P1", "P", x: 200);
            FactionState npc = TradeTest.State("N");

            ComputeTradePriority(npc, world, tuning);

            Assert.Empty(npc.TradePriority);
        }

        // The score still orders: a partner with resource value ranks ahead of one without, so
        // the NPC-to-NPC rank order the sell and buy passes already read is unchanged.
        [Fact]
        public void AZeroScorePartner_RanksBehindAValuedOne()
        {
            FactionTuning tuning = TestSupport.Tuning();
            WorldModel world = TradeTest.World();
            world.Tuning = tuning;
            TradeTest.Node(world, "N1", "N");
            TradeTest.Node(world, "A1", "A", x: 10).ResourceValue = 0.0;   // zero value, nearer
            TradeTest.Node(world, "B1", "B", x: -12).ResourceValue = 1.0;
            FactionState npc = TradeTest.State("N");

            ComputeTradePriority(npc, world, tuning);

            Assert.Equal(new[] { "B", "A" }, npc.TradePriority.Select(e => e.PartnerTag).ToArray());
        }

        // Two zero-score partners are ordered by reach, nearer first, then by tag. The order no
        // longer depends on dictionary order.
        [Fact]
        public void ZeroScorePartners_AreOrderedByReachThenTag()
        {
            FactionTuning tuning = TestSupport.Tuning();
            WorldModel world = TradeTest.World();
            world.Tuning = tuning;
            TradeTest.Node(world, "N1", "N");
            TradeTest.Node(world, "Z1", "Z", x: 20).ResourceValue = 0.0;
            TradeTest.Node(world, "Y1", "Y", x: 10).ResourceValue = 0.0;
            TradeTest.Node(world, "X1", "X", x: -20).ResourceValue = 0.0;
            FactionState npc = TradeTest.State("N");

            ComputeTradePriority(npc, world, tuning);

            Assert.Equal(new[] { "Y", "X", "Z" }, npc.TradePriority.Select(e => e.PartnerTag).ToArray());
        }

        // The ticket's acceptance end to end: an opted-in player faction whose only node is worth
        // nothing posts a shortage, and an NPC whose partner list its own ranking computed sells to it.
        [Fact]
        public void AnNpcSupplies_APlayerFactionWhoseOnlyStationHasNoResourceValue()
        {
            FactionTuning tuning = TestSupport.Tuning();
            WorldModel world = TradeTest.World();
            world.Tuning = tuning;
            world.SetTreasury("P", 1_000_000);
            world.SetTreasury("N", 1_000_000);

            SpatialNode n1 = TradeTest.Node(world, "N1", "N");
            n1.Inventory["Iron"] = 5000;
            n1.ShipStock["Trade"] = 1;
            TradeTest.Node(world, "P1", "P", x: 10).ResourceValue = 0.0;   // the helper's default is 0.8

            var oracle = new TradeTest.NodeScarcityOracle()
                .Set("N1", ItemKind.Ore, 0.1)
                .Set("P1", ItemKind.Ore, 2.0);

            FactionState npc = TradeTest.State("N");
            npc.CentralBankRecentIncome = 1_000_000;
            FactionState player = Player("P");
            player.TradeBuyOptIn = true;
            TradeTest.Unserved(player, "P1", "Iron", 100);

            ComputeTradePriority(npc, world, tuning);
            Assert.Contains(npc.TradePriority, e => e.PartnerTag == "P");

            TradeTest.Manager(oracle).Tick(new List<FactionState> { npc, player }, world, tuning, new List<string>());

            PendingFleetAction fleet = Assert.Single(npc.PendingFleets.Where(f => f.Kind == ActionKind.Trade));
            Assert.Equal("P", fleet.TargetTag);
            Assert.Equal(100L, fleet.Cargo["Iron"]);
        }
    }
}
