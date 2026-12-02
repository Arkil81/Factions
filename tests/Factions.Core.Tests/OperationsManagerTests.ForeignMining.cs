using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Mining a deposit another faction owns: who may, what reaches the hold, and what the
    /// owner is paid (ForeignMining).</summary>
    public partial class OperationsManagerTests
    {
        private sealed class FlatOrePrices : IItemPriceCatalogue
        {
            private readonly long _price;
            public FlatOrePrices(long price) { _price = price; }
            public long BasePrice(string subTypeId) { return _price; }
        }

        /// <summary>F mines from its own node "Base", where its drill is parked; "Deposit" belongs to
        /// OWN, which has a drill of its own parked on it.</summary>
        private static List<FactionState> ForeignDepositWorld(out WorldModel world, out FactionState miner,
            out FactionState owner)
        {
            world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            miner = MakeState("F");
            owner = MakeState("OWN");
            SpatialNode deposit = AddOreFieldNode(world, "Deposit", new Vec3(0, 0, 0), tag: "OWN");
            StockMineShip(deposit);
            SpatialNode baseNode = AddNodeAt(world, "Base", new Vec3(20, 0, 0));
            StockMineShip(baseNode);
            world.SetTreasury("F", 1000000000);
            world.SetTreasury("OWN", 0);
            return new List<FactionState> { miner, owner };
        }

        private static PlayerMineResult TriggerForeign(WorldModel world, FactionState miner, List<FactionState> roster,
            List<string> log, out MineDispatchOutcome outcome)
        {
            return new OperationsManager(itemVolumes: MineTestVolumes)
                .TriggerPlayerMine(world, world.Tuning, miner, "Deposit", "Base", null, log, out outcome, roster);
        }

        /// <summary>Resolves the single Mine fleet until its dwell has settled at the deposit.</summary>
        private static void ResolveThroughDwell(WorldModel world, List<FactionState> roster, FactionState miner,
            List<string> log, long orePrice = 10)
        {
            for (int i = 0; i < 4; i++)
            {
                if (log.Any(l => l.Contains("MINE_EXTRACTED") || l.Contains("MINE_EXTRACT_REFUSED"))) return;
                PendingFleetAction f = miner.PendingFleets.Single(x => x.Kind == ActionKind.Mine);
                world.UtcNow = f.EstimatedArrivalUtc.AddSeconds(1);
                PendingFleetResolver.ResolveArrivals(roster, world, world.Tuning, new SeededRandom(1), log,
                    prices: new FlatOrePrices(orePrice), itemVolumes: MineTestVolumes);
            }
        }

        [Fact]
        public void ForeignMineFee_FallsLinearlyFromHostileToAlly()
        {
            FactionTuning t = TestSupport.Tuning();
            var owner = MakeState("OWN");

            owner.Relations["F"] = t.HostileRelationThreshold;
            Assert.Equal(t.ForeignMineFeeAtHostile, ForeignMining.FeeRate(owner, "F", t), 6);
            owner.Relations["F"] = t.AllyRelationThreshold;
            Assert.Equal(t.ForeignMineFeeAtAlly, ForeignMining.FeeRate(owner, "F", t), 6);
            owner.Relations["F"] = 1.0;
            Assert.Equal(t.ForeignMineFeeAtAlly, ForeignMining.FeeRate(owner, "F", t), 6);

            // Neutral on the shipped curve: 0.5 at -0.3, 0.1 at +0.4.
            owner.Relations.Remove("F");
            double expected = 0.5 + (0.1 - 0.5) * (0.3 / 0.7);
            Assert.Equal(expected, ForeignMining.FeeRate(owner, "F", t), 6);
        }

        [Fact]
        public void TriggerPlayerMine_ForeignDeposit_FliesInFromAnOwnNode_AndLeavesTheOwnersHullAlone()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);

            var log = new List<string>();
            MineDispatchOutcome outcome;
            PlayerMineResult result = TriggerForeign(world, miner, roster, log, out outcome);

            Assert.Equal(PlayerMineResult.Ok, result);
            Assert.Equal(MineDispatchOutcome.Dispatched, outcome);
            PendingFleetAction mine = miner.PendingFleets.Single(f => f.Kind == ActionKind.Mine);
            Assert.Equal("Base", mine.OriginNodeId);
            Assert.Equal(1, world.Graph.Nodes["Deposit"].ShipStock["Miner"]);
            Assert.Equal(0, world.Graph.Nodes["Base"].ShipStock["Miner"]);
        }

        [Fact]
        public void TriggerPlayerMine_ForeignDeposit_RefusedWhenTheOwnerIsHostileOrEmbargoes()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            MineDispatchOutcome outcome;

            owner.Relations["F"] = -0.5;
            Assert.Equal(PlayerMineResult.SourceClosed, TriggerForeign(world, miner, roster, new List<string>(), out outcome));

            owner.Relations.Remove("F");
            owner.Embargoes.Add("F");
            Assert.Equal(PlayerMineResult.SourceClosed, TriggerForeign(world, miner, roster, new List<string>(), out outcome));

            // The miner's own hostility closes it as well: the bar is symmetric.
            owner.Embargoes.Clear();
            miner.Relations["OWN"] = -0.5;
            Assert.Equal(PlayerMineResult.SourceClosed, TriggerForeign(world, miner, roster, new List<string>(), out outcome));
            Assert.Empty(miner.PendingFleets);
        }

        [Fact]
        public void TriggerPlayerMine_ForeignDeposit_RefusedWhileSwitchedOff()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            world.ForeignMiningOn = false;

            MineDispatchOutcome outcome;
            Assert.Equal(PlayerMineResult.SourceNotOwned, TriggerForeign(world, miner, roster, new List<string>(), out outcome));
            Assert.Empty(miner.PendingFleets);
        }

        [Fact]
        public void ForeignExtraction_PaysTheOwnerItsShareOfWhatWasLoaded()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            var log = new List<string>();
            MineDispatchOutcome outcome;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, log, out outcome));

            ResolveThroughDwell(world, roster, miner, log);

            PendingFleetAction mine = miner.PendingFleets.Single(f => f.Kind == ActionKind.Mine);
            long loaded = mine.Cargo.Values.Sum();   // the deposit gives up stone beside its iron
            Assert.True(mine.Cargo["Ore:Iron"] > 0);
            long value = loaded * 10;
            double rate = ForeignMining.FeeRate(owner, "F", world.Tuning);
            long fee = ForeignMining.Fee(value, rate);
            Assert.True(fee > 0);

            Assert.Equal(fee, world.GetTreasury("OWN"));
            Assert.Equal(1000000000 - fee, world.GetTreasury("F"));
            Assert.Contains(log, l => l.Contains("MINE_FEE") && l.Contains("owner=OWN")
                && l.Contains("value=" + value + " ") && l.EndsWith("fee=" + fee));
            // The ore went aboard; none of it was left in the owner's stock.
            Assert.Equal(0, world.GetNodeInventory("Deposit", "Ore:Iron"));
            Assert.Equal(0, world.GetNodeInventory("Deposit", "Ore:Stone"));
            Assert.True(world.Graph.Nodes["Deposit"].MineCooldownUntilUtc > world.UtcNow);
        }

        [Fact]
        public void ForeignExtraction_ExtractsNothing_WhenTheOwnerWorkedTheDepositMeanwhile()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            var log = new List<string>();
            MineDispatchOutcome outcome;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, log, out outcome));

            // The owner's own dwell resolved while the foreign drill was on its way.
            DateTime ownersRest = miner.PendingFleets.Single().EstimatedArrivalUtc.AddHours(10);
            world.Graph.Nodes["Deposit"].MineCooldownUntilUtc = ownersRest;

            ResolveThroughDwell(world, roster, miner, log);

            Assert.Contains(log, l => l.Contains("MINE_EXTRACT_REFUSED") && l.Contains("reason=depleted"));
            Assert.DoesNotContain(log, l => l.Contains("MINE_FEE"));
            PendingFleetAction mine = miner.PendingFleets.Single(f => f.Kind == ActionKind.Mine);
            Assert.True(mine.Cargo == null || mine.Cargo.Values.Sum() == 0);
            Assert.Equal(0, world.GetTreasury("OWN"));
            Assert.Equal(ownersRest, world.Graph.Nodes["Deposit"].MineCooldownUntilUtc);
        }

        [Fact]
        public void ForeignExtraction_ExtractsNothing_WhenTheOwnerTurnsHostileInFlight()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            var log = new List<string>();
            MineDispatchOutcome outcome;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, log, out outcome));

            owner.Embargoes.Add("F");
            ResolveThroughDwell(world, roster, miner, log);

            Assert.Contains(log, l => l.Contains("MINE_EXTRACT_REFUSED") && l.Contains("reason=closed"));
            Assert.Equal(0, world.GetTreasury("OWN"));
            Assert.Equal(default(DateTime), world.Graph.Nodes["Deposit"].MineCooldownUntilUtc);
        }

        [Fact]
        public void ForeignExtraction_IsCutToWhatTheMinerCanPay()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            var log = new List<string>();
            MineDispatchOutcome outcome;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, log, out outcome));

            // Fifty credits above the insolvency floor.
            world.SetTreasury("F", world.Tuning.InsolvencyFloor + 50);
            ResolveThroughDwell(world, roster, miner, log);

            PendingFleetAction mine = miner.PendingFleets.Single(f => f.Kind == ActionKind.Mine);
            long loaded = mine.Cargo.Values.Sum();
            Assert.True(loaded > 0);
            Assert.True(world.GetTreasury("OWN") <= 50);
            Assert.True(world.GetTreasury("OWN") > 0);
            Assert.True(world.GetTreasury("F") >= world.Tuning.InsolvencyFloor);
            // At 10 credits a unit and about a third of value, fifty credits buys a few units, not a hold.
            Assert.True(loaded * 10 * ForeignMining.FeeRate(owner, "F", world.Tuning) <= 51);
        }

        [Fact]
        public void ForeignExtraction_RefusedOutright_WhenTheMinerIsAtItsFloor()
        {
            WorldModel world; FactionState miner, owner;
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            var log = new List<string>();
            MineDispatchOutcome outcome;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, log, out outcome));

            world.SetTreasury("F", world.Tuning.InsolvencyFloor);
            ResolveThroughDwell(world, roster, miner, log);

            Assert.Contains(log, l => l.Contains("MINE_EXTRACT_REFUSED") && l.Contains("reason=unaffordable"));
            Assert.Equal(0, world.GetTreasury("OWN"));
        }

        [Fact]
        public void OwnExtraction_PaysNoFee()
        {
            var world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            var st = MakeState("F");
            var ore = AddOreFieldNode(world, "OreField1", new Vec3(0, 0, 0));
            StockMineShip(ore);
            AddNode(world, "Dest");
            world.SetTreasury("F", 1000);
            var roster = new List<FactionState> { st };
            var log = new List<string>();
            MineDispatchOutcome outcome;
            new OperationsManager(itemVolumes: MineTestVolumes)
                .TriggerPlayerMine(world, world.Tuning, st, "OreField1", "Dest", null, log, out outcome, roster);

            ResolveThroughDwell(world, roster, st, log);

            Assert.Contains(log, l => l.Contains("MINE_EXTRACTED"));
            Assert.DoesNotContain(log, l => l.Contains("MINE_FEE"));
            Assert.Equal(1000, world.GetTreasury("F"));
        }

        [Fact]
        public void StandingMineOrder_WorksForeignDepositsOnlyAfterItsOwn()
        {
            var world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            var st = MakeState("F");
            st.IsPlayerFaction = true;
            var owner = MakeState("OWN");
            var roster = new List<FactionState> { st, owner };

            SpatialNode hub = AddNodeAt(world, "Hub", new Vec3(0, 0, 0));
            StockMineShip(hub, count: 2);
            SpatialNode own = AddOreFieldNode(world, "OwnOre", new Vec3(30, 0, 0));
            own.Richness = 0.5;
            AddOreFieldNode(world, "ForOre", new Vec3(10, 0, 0), tag: "OWN");   // richer and nearer
            StandingOrderFixtures.AddMineOrder(st, "Hub", 60, world.UtcNow);

            var log = new List<string>();
            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, log);

            string scan = Assert.Single(log, l => l.Contains("MINE_AUTO_SCAN"));
            Assert.Contains("catchment=2", scan);
            int ownAt = scan.IndexOf("OwnOre:dispatched", StringComparison.Ordinal);
            int foreignAt = scan.IndexOf("ForOre:dispatched", StringComparison.Ordinal);
            Assert.True(ownAt >= 0 && foreignAt > ownAt, scan);
        }

        [Fact]
        public void StandingMineOrder_LeavesAClosedForeignDepositOutOfTheCatchment()
        {
            var world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            var st = MakeState("F");
            st.IsPlayerFaction = true;
            var owner = MakeState("OWN");
            owner.Embargoes.Add("F");
            var roster = new List<FactionState> { st, owner };

            SpatialNode hub = AddNodeAt(world, "Hub", new Vec3(0, 0, 0));
            StockMineShip(hub);
            AddOreFieldNode(world, "ForOre", new Vec3(10, 0, 0), tag: "OWN");

            Assert.Empty(OperationsManager.ForeignMineableNodes(roster, st, world, world.Tuning));
            owner.Embargoes.Clear();
            List<SpatialNode> open = OperationsManager.ForeignMineableNodes(roster, st, world, world.Tuning);
            Assert.Equal("ForOre", Assert.Single(open).Id);
            Assert.True(OperationsManager.HasMineCatchment(hub, new List<SpatialNode> { hub }, world.Tuning, null, open));
            Assert.False(OperationsManager.HasMineCatchment(hub, new List<SpatialNode> { hub }, world.Tuning));
        }

        [Fact]
        public void ExtractionOrder_NpcWithNoGroundOfItsOwn_MinesAForeignDeposit_AndNeverBootstraps()
        {
            var world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            var st = MakeState("F");
            var owner = MakeState("OWN");
            var roster = new List<FactionState> { st, owner };

            AddNodeAt(world, "Need", new Vec3(0, 0, 0));
            ConsumeOre(world, "Need", "Ore:Iron");
            AddOreFieldNode(world, "ForOre", new Vec3(10, 0, 0), tag: "OWN");

            // No drill anywhere: the foreign deposit stages a Ship:Mine demand and mints nothing.
            var log = new List<string>();
            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, log);
            Assert.DoesNotContain(log, l => l.Contains("MINE_BOOTSTRAP"));
            Assert.Equal(0, world.GetNodeInventory("Need", "Ore:Iron"));

            // With a drill at home, the trip flies.
            StockMineShip(world.Graph.Nodes["Need"]);
            log = new List<string>();
            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, log);
            PendingFleetAction mine = st.PendingFleets.Single(f => f.Kind == ActionKind.Mine);
            Assert.Equal("Need", mine.OriginNodeId);
            Assert.Equal("ForOre", mine.TargetNodeId);
        }
    }
}
