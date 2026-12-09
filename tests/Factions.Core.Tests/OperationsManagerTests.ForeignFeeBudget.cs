using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The player foreign-fee budget and stockpile limit at dispatch (FAC-622).</summary>
    public partial class OperationsManagerTests
    {
        private static void Earned(WorldModel world, FactionState st, long amount)
        {
            st.MoneyLedger.Add(new MoneyEntry
            {
                HourUtc = MoneyLedger.HourOf(world.UtcNow),
                Cause = MoneyCause.TradeSettlement,
                Amount = amount,
                Count = 1,
            });
        }

        [Fact]
        public void APlayersForeignTrip_IsRefusedPastItsFeeBudget_TheHullGoesBack_AndNothingIsStaged()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            miner.IsPlayerFaction = true;
            // Rich, but it has earned nothing: rescue money is not income.
            miner.MoneyLedger.Add(new MoneyEntry
            {
                HourUtc = MoneyLedger.HourOf(world.UtcNow), Cause = MoneyCause.BankGrant, Amount = 900000000, Count = 1,
            });
            var log = new List<string>();
            MineDispatchOutcome outcome;

            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, log, out outcome));

            Assert.Equal(MineDispatchOutcome.ForeignFeeBudget, outcome);
            Assert.DoesNotContain(miner.PendingFleets, f => f.Kind == ActionKind.Mine);
            Assert.Equal(1, world.Graph.Nodes["Base"].ShipStock["Miner"]);
            Assert.Contains(log, l => l.Contains("MINE_DISPATCH_BLOCKED") && l.Contains("reason=foreign_fee_budget"));
            Assert.DoesNotContain(log, l => l.Contains("Ship:Mine demand staged"));
        }

        [Fact]
        public void APlayersForeignTrip_FliesWithinItsBudget_AndTheLeadersShareMovesTheLine()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            miner.IsPlayerFaction = true;
            Earned(world, miner, 1000000000);
            MineDispatchOutcome outcome;

            miner.ForeignFeeIncomeFraction = 0;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, new List<string>(), out outcome));
            Assert.Equal(MineDispatchOutcome.ForeignFeeBudget, outcome);

            miner.ForeignFeeIncomeFraction = null;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, new List<string>(), out outcome));
            Assert.Equal(MineDispatchOutcome.Dispatched, outcome);
        }

        /// <summary>The fee of a trip in flight is spoken for: with a budget of exactly one trip's fee,
        /// the first trip flies and the second is refused.</summary>
        [Fact]
        public void ASecondForeignTrip_IsRefused_WhenTheFirstTripsFeeUsesUpTheBudget()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            miner.IsPlayerFaction = true;
            StockMineShip(world.Graph.Nodes["Base"], count: 2);
            Earned(world, miner, 1000000000);
            MineDispatchOutcome outcome;

            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, new List<string>(), out outcome));
            Assert.Equal(MineDispatchOutcome.Dispatched, outcome);
            FleetStop stop = miner.PendingFleets.Single(f => f.Kind == ActionKind.Mine)
                .RemainingStops.First(x => x.Kind == FleetStopKind.Mine);
            long fee = ForeignTripPolicy.TripFee(ForeignMining.FeeRate(owner, "F", world.Tuning), stop.MineWeights,
                stop.MineTargetLiters, world.Graph.Nodes["Deposit"], world, world.Tuning);
            Assert.True(fee > 0, "the first trip owes " + fee);

            // Earned income that buys exactly one trip at the default share.
            miner.MoneyLedger.Clear();
            Earned(world, miner, fee * 2);

            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, new List<string>(), out outcome));
            Assert.Equal(MineDispatchOutcome.ForeignFeeBudget, outcome);
            Assert.Single(miner.PendingFleets, f => f.Kind == ActionKind.Mine);
        }

        [Fact]
        public void AnNpcMiner_HasNoFeeBudget()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            Assert.False(miner.IsPlayerFaction);
            Assert.Empty(miner.MoneyLedger);
            MineDispatchOutcome outcome;

            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, new List<string>(), out outcome));
            Assert.Equal(MineDispatchOutcome.Dispatched, outcome);
        }

        [Fact]
        public void TheStockpileLimit_SkipsAForeignDeposit_OnlyWhileTheHubHoldsTheLimit()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            miner.IsPlayerFaction = true;
            Earned(world, miner, 1000000000);
            world.Graph.Nodes["Base"].Inventory["Ore:Iron"] = 5000;
            var log = new List<string>();
            MineDispatchOutcome outcome;

            miner.ForeignStockpileLimits["Ore:Iron"] = 5000;
            Assert.Equal(PlayerMineResult.ForeignStockpiled, TriggerForeign(world, miner, roster, log, out outcome));
            Assert.Contains(log, l => l.Contains("MINE_DISPATCH_BLOCKED") && l.Contains("reason=foreign_stockpiled"));
            Assert.Empty(miner.PendingFleets);

            miner.ForeignStockpileLimits["Ore:Iron"] = 5001;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, new List<string>(), out outcome));
            Assert.Equal(MineDispatchOutcome.Dispatched, outcome);
        }

        [Fact]
        public void TheStockpileLimit_NeverGatesAnOwnDeposit()
        {
            var world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            var st = MakeState("F");
            st.IsPlayerFaction = true;
            SpatialNode deposit = AddOreFieldNode(world, "Own", new Vec3(0, 0, 0), tag: "F");
            StockMineShip(deposit);
            SpatialNode hub = AddNodeAt(world, "Hub", new Vec3(20, 0, 0));
            hub.Inventory["Ore:Iron"] = 1000000;
            st.ForeignStockpileLimits["Ore:Iron"] = 1;
            MineDispatchOutcome outcome;

            PlayerMineResult result = new OperationsManager(itemVolumes: MineTestVolumes)
                .FireMineTrip(world, world.Tuning, st, "Own", "Hub", null, new List<string>(), out outcome,
                    new List<FactionState> { st });

            Assert.Equal(PlayerMineResult.Ok, result);
            Assert.Equal(MineDispatchOutcome.Dispatched, outcome);
        }

        /// <summary>A scan works its own deposit first; the foreign one it reaches next is refused as
        /// <c>foreign_fee_budget</c> and no trip goes there.</summary>
        [Fact]
        public void AScan_WorksTheOwnDeposit_AndNamesTheBudgetRefusalOfTheForeignOne()
        {
            var world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            var st = MakeState("F");
            st.IsPlayerFaction = true;
            var owner = MakeState("OWN");
            var roster = new List<FactionState> { st, owner };

            SpatialNode hub = AddNodeAt(world, "Hub", new Vec3(0, 0, 0));
            StockMineShip(hub, count: 2);
            AddOreFieldNode(world, "ForOre1", new Vec3(5, 0, 0), tag: "OWN");
            AddOreFieldNode(world, "OwnOre", new Vec3(15, 0, 0), tag: "F");
            StandingOrderFixtures.AddMineOrder(st, "Hub", 60, world.UtcNow);
            world.SetTreasury("F", 1000000000);

            var log = new List<string>();
            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, log);

            string scan = Assert.Single(log, l => l.Contains("MINE_AUTO_SCAN"));
            Assert.True(scan.Contains("ForOre1:foreign_fee_budget"), scan);
            Assert.Contains("OwnOre:dispatched", scan);
            Assert.DoesNotContain(st.PendingFleets, f => f.Kind == ActionKind.Mine
                && f.RemainingStops.Any(x => x.Kind == FleetStopKind.Mine && x.NodeId == "ForOre1"));
        }

        private static List<FactionState> TwoOwnerScanWorld(long earned, out WorldModel world, out FactionState st,
            out FactionState dear, out FactionState cheap)
        {
            world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            st = MakeState("F");
            st.IsPlayerFaction = true;
            dear = MakeState("DEAR");
            cheap = MakeState("CHEAP");
            dear.Relations["F"] = world.Tuning.HostileRelationThreshold + 0.01;
            cheap.Relations["F"] = world.Tuning.AllyRelationThreshold;
            SpatialNode hub = AddNodeAt(world, "Hub", new Vec3(0, 0, 0));
            StockMineShip(hub, count: 4);
            AddOreFieldNode(world, "Dear", new Vec3(5, 0, 0), tag: "DEAR");      // nearer: walked first
            AddOreFieldNode(world, "Cheap", new Vec3(15, 0, 0), tag: "CHEAP");
            StandingOrderFixtures.AddMineOrder(st, "Hub", 60, world.UtcNow);
            world.SetTreasury("F", 1000000000);
            if (earned > 0) Earned(world, st, earned);
            return new List<FactionState> { st, dear, cheap };
        }

        private static long FeeOfTripTo(WorldModel world, FactionState st, FactionState owner, string deposit)
        {
            FleetStop stop = st.PendingFleets.Where(f => f.Kind == ActionKind.Mine)
                .SelectMany(f => f.RemainingStops).First(x => x.Kind == FleetStopKind.Mine && x.NodeId == deposit);
            return ForeignTripPolicy.TripFee(ForeignMining.FeeRate(owner, "F", world.Tuning), stop.MineWeights,
                stop.MineTargetLiters, world.Graph.Nodes[deposit], world, world.Tuning);
        }

        /// <summary>A refused trip keeps the order's slot and the scan goes on: a budget that covers the
        /// friendly owner's fee but not the dearer one refuses the nearer deposit and flies the farther.</summary>
        [Fact]
        public void AScan_PassesOverADepositItCannotAfford_AndFliesTheCheaperOne()
        {
            WorldModel world; FactionState st, dear, cheap;
            List<FactionState> roster = TwoOwnerScanWorld(1000000000, out world, out st, out dear, out cheap);
            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, new List<string>());
            long dearFee = FeeOfTripTo(world, st, dear, "Dear");
            long cheapFee = FeeOfTripTo(world, st, cheap, "Cheap");
            Assert.True(dearFee > cheapFee * 2, "dear " + dearFee + ", cheap " + cheapFee);

            // Earned income whose half covers one cheap trip and no dear one.
            roster = TwoOwnerScanWorld(cheapFee * 2 + 2, out world, out st, out dear, out cheap);
            var log = new List<string>();
            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, log);

            string scan = Assert.Single(log, l => l.Contains("MINE_AUTO_SCAN"));
            Assert.True(scan.Contains("Dear:foreign_fee_budget") && scan.Contains("Cheap:dispatched"), scan);
            PendingFleetAction mine = Assert.Single(st.PendingFleets, f => f.Kind == ActionKind.Mine);
            Assert.Contains(mine.RemainingStops, x => x.Kind == FleetStopKind.Mine && x.NodeId == "Cheap");
        }
    }
}
