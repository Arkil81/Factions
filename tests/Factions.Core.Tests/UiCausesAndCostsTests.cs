using System;
using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The causes and costs the station window shows before a player commits: the node detail's
    /// treasury and budget window, each build's time to abandonment, each develop row's whole bill
    /// and each idle production bank's reason -- the wire block that carries them, the Core rules
    /// that produce them, and the words <see cref="CostText"/> makes of them.
    /// </summary>
    public class UiCausesAndCostsTests
    {
        private static WireNodeDetail OwnedDetail()
        {
            return new WireNodeDetail
            {
                Exists = true, Id = "N1", DisplayName = "Kepler Yard", OwnerTag = "EXP",
                Relation = (byte)WireRelation.Own, HasStation = true, Owned = true,
            };
        }

        [Fact]
        public void NodeDetail_CausesBlock_RoundTripsEveryField()
        {
            WireNodeDetail sent = OwnedDetail();
            sent.DemandWindowSeconds = 1800;
            sent.Treasury = 123456;
            sent.BudgetWindowSeconds = 30;
            sent.Builds = new[]
            {
                new WireNodeBuild { Id = "Trade:001", Role = "Trade", AbandonInSeconds = 5400.5, Working = true },
                new WireNodeBuild { Id = "Mine:002", Role = "Mine", AbandonInSeconds = -1 },
            };
            sent.Develop = new[]
            {
                new WireNodeCapabilityOption
                {
                    Cap = "Refinery", Level = 0, MaxLevel = 3,
                    Bill = new[]
                    {
                        new WireBillLine { Key = "Comp:SteelPlate", Need = 200, Have = 80 },
                        new WireBillLine { Key = "Comp:Motor", Need = 10, Have = 12 },
                    },
                },
                new WireNodeCapabilityOption { Cap = "Shipyard", Level = 1, MaxLevel = 1 },
            };
            sent.IdleBanks = new[]
            {
                new WireNodeIdleBank { Cap = "Refinery", Reason = (byte)WireIdleReason.NoInput, Key = "Ore:Iron", IdleSeconds = 720 },
                new WireNodeIdleBank { Cap = "Manufactory", Reason = (byte)WireIdleReason.NoDemand, Key = "", IdleSeconds = 61 },
            };

            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(FactionsWire.WriteNodeDetailSnapshot(sent), out read));

            Assert.Equal(1800, read.DemandWindowSeconds);
            Assert.Equal(123456L, read.Treasury);
            Assert.Equal(30, read.BudgetWindowSeconds);
            Assert.Equal(5400.5, read.Builds[0].AbandonInSeconds);
            Assert.Equal(-1.0, read.Builds[1].AbandonInSeconds);
            Assert.Equal("Mine:002", read.Builds[1].Id);
            Assert.Equal(2, read.Develop[0].Bill.Length);
            Assert.Equal("Comp:Motor", read.Develop[0].Bill[1].Key);
            Assert.Equal(10L, read.Develop[0].Bill[1].Need);
            Assert.Equal(12L, read.Develop[0].Bill[1].Have);
            Assert.Empty(read.Develop[1].Bill);
            Assert.Equal(2, read.IdleBanks.Length);
            Assert.Equal("Refinery", read.IdleBanks[0].Cap);
            Assert.Equal((byte)WireIdleReason.NoInput, read.IdleBanks[0].Reason);
            Assert.Equal("Ore:Iron", read.IdleBanks[0].Key);
            Assert.Equal(720, read.IdleBanks[0].IdleSeconds);
            Assert.Equal("Manufactory", read.IdleBanks[1].Cap);
            Assert.Equal(61, read.IdleBanks[1].IdleSeconds);
        }

        [Fact]
        public void NodeDetail_CausesBlock_IsWithheldFromANonOwner()
        {
            WireNodeDetail sent = OwnedDetail();
            sent.Treasury = 999;
            sent.IdleBanks = new[] { new WireNodeIdleBank { Cap = "Refinery" } };
            sent.Owned = false;
            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(FactionsWire.WriteNodeDetailSnapshot(sent), out read));
            Assert.Equal(0L, read.Treasury);
            Assert.Empty(read.IdleBanks);
        }

        [Fact]
        public void WireIdleReason_MirrorsCoreBankIdleReason()
        {
            foreach (ProductionManager.BankIdleReason r in Enum.GetValues(typeof(ProductionManager.BankIdleReason)))
                Assert.Equal(r.ToString(), ((WireIdleReason)(byte)r).ToString());
            Assert.Equal(Enum.GetValues(typeof(ProductionManager.BankIdleReason)).Length,
                Enum.GetValues(typeof(WireIdleReason)).Length);
        }

        [Fact]
        public void ClassifyIdle_TakesTheFurthestGateReached()
        {
            Assert.Equal(ProductionManager.BankIdleReason.NoDemand, ProductionManager.ClassifyIdle(4, 0, 0));
            Assert.Equal(ProductionManager.BankIdleReason.NoDemand, ProductionManager.ClassifyIdle(0, 0, 0));
            Assert.Equal(ProductionManager.BankIdleReason.Oversupplied, ProductionManager.ClassifyIdle(4, 2, 0));
            Assert.Equal(ProductionManager.BankIdleReason.NoInput, ProductionManager.ClassifyIdle(4, 2, 1));
        }

        [Fact]
        public void SecondsToAbandon_IsTheStallAllowanceLeft_OrMinusOneWhenOff()
        {
            var t = new FactionTuning { BuildNoProgressHours = 2 };
            var e = new BuildQueueEntry { StalledSeconds = 1800 };
            Assert.Equal(5400.0, ShipyardManager.SecondsToAbandon(e, t));
            e.StalledSeconds = 9000;
            Assert.Equal(0.0, ShipyardManager.SecondsToAbandon(e, t));
            t.BuildNoProgressHours = 0;
            Assert.Equal(-1.0, ShipyardManager.SecondsToAbandon(e, t));
        }

        [Fact]
        public void DevelopBill_ListsEveryBomLine_WithStockAndReserveCounted()
        {
            WorldModel world = TestSupport.World();
            SpatialNode node = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "N1");
            node.OwnerFactionTag = "F";
            node.StableStationId = 1;
            node.Inventory["Comp:SteelPlate"] = 50;
            node.ReservedInventory["Comp:SteelPlate"] = 30;
            node.Inventory["Comp:Motor"] = 12;
            world.Tuning.InstallBoms[NodeCapabilityKind.Refinery] = new Dictionary<string, long>
            {
                { "Comp:SteelPlate", 200 }, { "Comp:Motor", 10 },
            };
            world.SetTreasury("F", world.Tuning.DevelopCost * 10);

            List<DevelopBillLine> bill = DevelopStationValidator.Bill(world, world.Tuning, "F", NodeCapabilityKind.Refinery, null);
            Assert.Equal(2, bill.Count);
            Assert.Equal("Comp:Motor", bill[0].Key);
            Assert.Equal(12L, bill[0].Have);
            Assert.Equal("Comp:SteelPlate", bill[1].Key);
            Assert.Equal(80L, bill[1].Have);
            Assert.Equal(200L, bill[1].Need);

            // The menu row carries the same bill, beside the one short line the gate names.
            DevelopOption row = DevelopStationPreview.For(world, world.Tuning, "F", "N1")
                .Find(o => o.Capability == NodeCapabilityKind.Refinery);
            Assert.Equal(DevelopStationResult.InsufficientItemStock, row.Result);
            Assert.Equal("Comp:SteelPlate", row.BlockKey);
            Assert.Equal(2, row.Bill.Count);
        }

        [Fact]
        public void BillLines_PutWhatIsShortFirst()
        {
            var bill = new[]
            {
                new WireBillLine { Key = "Comp:Motor", Need = 10, Have = 12 },
                new WireBillLine { Key = "Comp:SteelPlate", Need = 200, Have = 80 },
            };
            List<string> lines = CostText.BillLines(bill, null);
            Assert.Equal("Steel Plate (component): 80 of 200, 120 short", lines[0]);
            Assert.Equal("Motor (component): 12 of 10, covered", lines[1]);
            Assert.Equal("Needs 2 items, 1 short", CostText.BillSummary(bill));
            Assert.Equal("", CostText.BillSummary(null));
        }

        [Fact]
        public void IdleLine_SaysWhichGateStoppedTheBank()
        {
            var bank = new WireNodeIdleBank { Cap = "Refinery", Reason = (byte)WireIdleReason.NoInput, Key = "Ore:Iron", IdleSeconds = 720 };
            Assert.Equal("Refinery: not producing for 12 min - what it would make is wanted, but it is short of Iron (ore) at this station.",
                CostText.IdleLine(bank, "Refinery", null));
            bank.Reason = (byte)WireIdleReason.Oversupplied;
            Assert.Contains("already stocked", CostText.IdleLine(bank, "Refinery", null));
            bank.Reason = (byte)WireIdleReason.NoDemand;
            bank.IdleSeconds = 10;
            Assert.Equal("Refinery: not producing - nothing it can make is wanted by your faction right now.",
                CostText.IdleLine(bank, "Refinery", null));
        }

        [Fact]
        public void AbandonLine_CountsDownOnlyWhileWorking_AndSaysWhenItIsOff()
        {
            Assert.Equal("If nothing lands for another 1 h 30 min of working time, it is abandoned and what it collected goes back to this station.",
                CostText.AbandonLine(5400, working: true));
            Assert.StartsWith("Waiting for a slot does not count against it.", CostText.AbandonLine(5400, working: false));
            Assert.StartsWith("Abandonment is off", CostText.AbandonLine(-1, working: true));
        }

        [Fact]
        public void BudgetWindowLine_NamesTheWindow()
        {
            Assert.Equal("A window is 30 s: each budget refills that often.", CostText.BudgetWindowLine(30));
            Assert.Equal("Spend budgets are uncapped on this server.", CostText.BudgetWindowLine(0));
        }

        [Fact]
        public void ServicesTerminalLines_StateCostPayerAndBalance()
        {
            Assert.Equal("Paid from your own wallet, not the faction account: you have 1,200 cr, 800 cr short.",
                CostText.WalletLine(2000, 1200));
            Assert.Equal("Paid from your own wallet, not the faction account.", CostText.WalletLine(2000, -1));

            var terms = new WireSupplyTerms { Balance = 5000, StationName = "Hub Alpha", SellerTag = "ABC", DiscountPermille = 75, ListCredits = 2000 };
            Assert.Equal("Sold by Hub Alpha [ABC].", CostText.SellerLine(terms));
            Assert.Equal("Your friendly standing with [ABC] takes 7.5% off: 150 cr saved.", CostText.DiscountLine(terms, 1850));
            Assert.Equal("", CostText.SellerLine(WireSupplyTerms.None));
            Assert.Equal("", CostText.DiscountLine(WireSupplyTerms.None, 100));

            Assert.Equal("Retrieval here takes about 8 min; Expedite skips the wait for 480,000 cr from your wallet. "
                         + "Factions charges nothing for the withdrawal.", CostText.RetrievalLine(480, 480000));
            Assert.Equal("ready at once", CostText.RetrievalCell(0));

            Assert.Equal("Scanning is free. On this server a design may have at most 12,000 blocks.",
                CostText.ScanCapLine(12000, false));
            Assert.Contains("the default cap", CostText.ScanCapLine(0, true));

            Assert.Equal("Your wallet: 1,000 cr, 500 cr short of the total.", CostText.RepairWalletLine(1000, 1500));
            Assert.Equal("", CostText.RepairWalletLine(-1, 1500));
        }
    }
}
