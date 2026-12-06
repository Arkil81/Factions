using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The money ledger behind the Events tab's Money view (FAC-609): every treasury movement lands
    /// in its faction's ledger with a cause, the ledger sums to the balance change, it stays bounded,
    /// and it survives the brain file. Plus the personal book and the wire.
    /// </summary>
    public class MoneyLedgerTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 10, 15, 0, DateTimeKind.Utc);

        private static List<FactionState> States(params string[] tags)
        {
            var states = new List<FactionState>();
            foreach (string tag in tags) states.Add(new FactionState { Tag = tag });
            return states;
        }

        private static long Sum(FactionState s)
        {
            return s.MoneyLedger.Sum(e => e.Amount);
        }

        [Fact]
        public void EveryTreasuryMovement_IsFiled_AndTheLedgerSumsToTheBalanceChange()
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            w.SetTreasury("A", 10000);   // a load: not a movement
            w.SetTreasury("B", 10000);

            w.Spend("A", 300, MoneyCause.Upkeep);
            w.Spend("A", 200, MoneyCause.Upkeep);
            w.Earn("A", 1000, MoneyCause.StoreSale, "N1");
            w.AddTreasury("A", -50);                         // nobody named a cause
            w.Spend("A", 400, MoneyCause.TradeSettlement, "N2", "B");
            w.Earn("B", 400, MoneyCause.TradeSettlement, "N2", "A");
            w.SetTreasury("A", 20000, MoneyCause.Adjustment);

            List<FactionState> states = States("A", "B");
            MoneyLedger.Drain(states, w, 200, 48);

            Assert.Empty(w.PendingMoney);
            Assert.Equal(20000 - 10000, Sum(states[0]));
            Assert.Equal(400, Sum(states[1]));

            MoneyEntry upkeep = states[0].MoneyLedger.Single(e => e.Cause == MoneyCause.Upkeep);
            Assert.Equal(-500, upkeep.Amount);
            Assert.Equal(2, upkeep.Count);
            Assert.Equal(new DateTime(2026, 1, 1, 10, 0, 0, DateTimeKind.Utc), upkeep.HourUtc);

            Assert.Equal(-50, states[0].MoneyLedger.Single(e => e.Cause == MoneyCause.Unattributed).Amount);
            MoneyEntry trade = states[0].MoneyLedger.Single(e => e.Cause == MoneyCause.TradeSettlement);
            Assert.Equal("N2", trade.NodeId);
            Assert.Equal("B", trade.OtherTag);
            Assert.True(states[0].MoneyRevision > 0);
        }

        [Fact]
        public void PlainSetTreasury_IsNotAMovement()
        {
            WorldModel w = TestSupport.World();
            w.SetTreasury("A", 5000);
            w.SetTreasury("A", 7000);
            Assert.Empty(w.PendingMoney);
        }

        [Fact]
        public void AMovementForAnUnregisteredFaction_IsDropped()
        {
            WorldModel w = TestSupport.World();
            w.Spend("GONE", 100, MoneyCause.Upkeep);
            List<FactionState> states = States("A");
            Assert.Equal(0, MoneyLedger.Drain(states, w, 200, 48));
            Assert.Empty(w.PendingMoney);
            Assert.Empty(states[0].MoneyLedger);
        }

        [Fact]
        public void TheSameCause_InAnotherHourOrAtAnotherNode_IsItsOwnRow()
        {
            var ledger = new List<MoneyEntry>();
            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0, Cause = MoneyCause.StoreSale, Amount = 10, NodeId = "N1" }, 200, 48, T0);
            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0, Cause = MoneyCause.StoreSale, Amount = 10, NodeId = "N2" }, 200, 48, T0);
            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0.AddHours(1), Cause = MoneyCause.StoreSale, Amount = 10, NodeId = "N1" }, 200, 48, T0.AddHours(1));
            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0.AddHours(1), Cause = MoneyCause.StoreSale, Amount = 5, NodeId = "N1" }, 200, 48, T0.AddHours(1));

            Assert.Equal(3, ledger.Count);
            Assert.Equal(15, ledger[2].Amount);
            Assert.Equal(2, ledger[2].Count);
            Assert.True(ledger[0].HourUtc <= ledger[1].HourUtc && ledger[1].HourUtc <= ledger[2].HourUtc);
        }

        [Fact]
        public void TheLedger_DropsRowsOlderThanItsWindow_ThenTheOldestPastTheCap()
        {
            var ledger = new List<MoneyEntry>();
            for (int h = 0; h < 10; h++)
                MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0.AddHours(h), Cause = MoneyCause.Upkeep, Amount = -1 }, 200, 4, T0.AddHours(h));
            // 4 hours back from the 10th, plus the open hour.
            Assert.Equal(5, ledger.Count);
            Assert.Equal(T0.AddHours(5).Hour, ledger[0].HourUtc.Hour);

            for (int i = 0; i < 6; i++)
                MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0.AddHours(9), Cause = MoneyCause.Upkeep, Amount = -1, NodeId = "N" + i }, 3, 48, T0.AddHours(9));
            Assert.Equal(3, ledger.Count);
            Assert.All(ledger, e => Assert.Equal(T0.AddHours(9).Hour, e.HourUtc.Hour));
        }

        /// <summary>EXP-shaped traffic: about 45 buckets an hour, nearly all of them trade with one
        /// counterparty at one node. At the shipped cap, 25 hours of it still sum exactly over the
        /// 24 h the Money view totals, money in and money out alike.</summary>
        [Fact]
        public void ABusyFactionsLedger_KeepsEveryAmountOfTheLast24Hours_AtTheShippedCap()
        {
            var tuning = new FactionTuning();
            var ledger = new List<MoneyEntry>();
            DateTime now = T0;
            long inside = 0, insideIn = 0, insideOut = 0;
            DateTime from = T0.AddHours(30).AddHours(-24);
            for (int h = 0; h <= 30; h++)
            {
                now = T0.AddHours(h);
                for (int i = 0; i < 45; i++)
                {
                    MoneyCause cause = i < 30 ? MoneyCause.TradeSettlement : i < 40 ? MoneyCause.Procurement : MoneyCause.BankPurchase;
                    long amount = (i % 7 == 3 ? -1 : 1) * (1000 + i * 13 + h);
                    if (cause == MoneyCause.Procurement) amount = -Math.Abs(amount);
                    MoneyLedger.Add(ledger, new MoneyEntry
                    {
                        HourUtc = now, Cause = cause, Amount = amount,
                        NodeId = "N" + (i % 9), OtherTag = cause == MoneyCause.BankPurchase ? null : "T" + i,
                    }, tuning.MoneyLedgerCap, tuning.MoneyLedgerHours, now);
                    if (MoneyLedger.HourOf(now).AddHours(1) > from)
                    {
                        inside += amount;
                        if (amount > 0) insideIn += amount; else insideOut -= amount;
                    }
                }
            }

            List<MoneyEntry> window = ledger.Where(e => e.HourUtc.AddHours(1) > from).ToList();
            Assert.True(ledger.Count <= tuning.MoneyLedgerCap);
            Assert.Equal(inside, window.Sum(e => e.Amount));
            Assert.Equal(insideIn, window.Where(e => e.Amount > 0).Sum(e => e.Amount));
            Assert.Equal(insideOut, -window.Where(e => e.Amount < 0).Sum(e => e.Amount));
            // The open hour keeps its places and counterparties.
            Assert.Equal(45, ledger.Count(e => e.HourUtc == MoneyLedger.HourOf(now)));
        }

        [Fact]
        public void AnHourIsCompactedToOneRowPerCauseAndDirection_OnlyWhenTheCapIsReached()
        {
            var ledger = new List<MoneyEntry>();
            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0, Cause = MoneyCause.TradeSettlement, Amount = 100, NodeId = "N1", OtherTag = "A" }, 4, 48, T0);
            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0, Cause = MoneyCause.TradeSettlement, Amount = 50, NodeId = "N2", OtherTag = "B" }, 4, 48, T0);
            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = T0, Cause = MoneyCause.TradeSettlement, Amount = -40, NodeId = "N3", OtherTag = "C" }, 4, 48, T0);
            DateTime next = T0.AddHours(1);
            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = next, Cause = MoneyCause.Upkeep, Amount = -5 }, 4, 48, next);
            Assert.Equal(4, ledger.Count);
            Assert.Equal(3, ledger.Count(e => e.NodeId != null));

            MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = next, Cause = MoneyCause.StoreSale, Amount = 7, NodeId = "N1" }, 4, 48, next);

            List<MoneyEntry> first = ledger.Where(e => e.HourUtc == MoneyLedger.HourOf(T0)).ToList();
            Assert.Equal(2, first.Count);
            Assert.All(first, e => { Assert.Null(e.NodeId); Assert.Null(e.OtherTag); });
            Assert.Equal(150, first.Single(e => e.Amount > 0).Amount);
            Assert.Equal(2, first.Single(e => e.Amount > 0).Count);
            Assert.Equal(-40, first.Single(e => e.Amount < 0).Amount);
            Assert.Contains(ledger, e => e.Cause == MoneyCause.StoreSale && e.NodeId == "N1");
        }

        [Fact]
        public void OnceEveryClosedHourIsCompact_TheOldestRowsGo()
        {
            var ledger = new List<MoneyEntry>();
            for (int h = 0; h < 6; h++)
            {
                DateTime now = T0.AddHours(h);
                MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = now, Cause = MoneyCause.Upkeep, Amount = -1, NodeId = "N1" }, 4, 48, now);
                MoneyLedger.Add(ledger, new MoneyEntry { HourUtc = now, Cause = MoneyCause.Upkeep, Amount = -1, NodeId = "N2" }, 4, 48, now);
            }
            Assert.Equal(4, ledger.Count);
            Assert.Equal(new[] { 13, 14, 15, 15 }, ledger.Select(e => e.HourUtc.Hour).ToArray());
            Assert.Equal(2, ledger.Count(e => e.NodeId != null));
        }

        [Fact]
        public void TheLedger_SurvivesABrainFileRoundTrip_AndAnEmptyOneIsOmitted()
        {
            var st = new FactionState { Tag = "A" };
            BrainDoc empty = FactionStore.ToBrainDoc(st, Enumerable.Empty<SpatialNode>(), FactionStore.DefaultLogCap);
            Assert.Null(empty.Money);

            MoneyLedger.Add(st.MoneyLedger, new MoneyEntry { HourUtc = T0, Cause = MoneyCause.DebtInterest, Amount = -77 }, 200, 48, T0);
            MoneyLedger.Add(st.MoneyLedger, new MoneyEntry { HourUtc = T0, Cause = MoneyCause.MiningFee, Amount = 40, Count = 3, NodeId = "N9", OtherTag = "RVN" }, 200, 48, T0);

            BrainDoc doc = FactionStore.ToBrainDoc(st, Enumerable.Empty<SpatialNode>(), FactionStore.DefaultLogCap);
            FactionState reloaded = FactionStore.ApplyBrainDoc(doc, new SpatialGraph());

            Assert.Equal(2, reloaded.MoneyLedger.Count);
            MoneyEntry fee = reloaded.MoneyLedger.Single(e => e.Cause == MoneyCause.MiningFee);
            Assert.Equal(40, fee.Amount);
            Assert.Equal(3, fee.Count);
            Assert.Equal("N9", fee.NodeId);
            Assert.Equal("RVN", fee.OtherTag);
            Assert.Equal(DateTimeKind.Utc, fee.HourUtc.Kind);
            Assert.Equal(1, reloaded.MoneyLedger.Single(e => e.Cause == MoneyCause.DebtInterest).Count);
        }

        [Fact]
        public void ACauseThisBuildDoesNotKnow_LoadsAsUnattributed()
        {
            List<MoneyEntry> rows = MoneyEntryDoc.To(new List<MoneyEntryDoc>
            {
                new MoneyEntryDoc { H = T0, C = "SomethingLater", A = 5 },
                new MoneyEntryDoc { H = T0, C = "250", A = 5 },
            });
            Assert.All(rows, r => Assert.Equal(MoneyCause.Unattributed, r.Cause));
        }

        [Fact]
        public void IncomePass_FilesInterestAndRepaymentWithTheirCauses()
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            SpatialNode n = w.Graph.Add(new Vec3(0, 0, 0), 0.5, "N1");
            n.OwnerFactionTag = "A";
            w.Tuning.DebtInterestRate = 0.01;
            w.SetTreasury("A", 1000000);
            w.SetDebt("A", 10000);
            List<FactionState> states = States("A");
            long before = w.GetTreasury("A");

            w.AccrueIncome(states);
            MoneyLedger.Drain(states, w, 200, 48);

            Assert.Equal(w.GetTreasury("A") - before, Sum(states[0]));
            Assert.DoesNotContain(states[0].MoneyLedger, e => e.Cause == MoneyCause.DebtInterest);
            Assert.Contains(states[0].MoneyLedger, e => e.Cause == MoneyCause.DebtRepayment && e.Amount == -10100);
            Assert.DoesNotContain(states[0].MoneyLedger, e => e.Cause == MoneyCause.Unattributed);
        }

        [Fact]
        public void IncomePass_InterestCompoundsIntoTheDebt_AndLeavesTheTreasuryAlone()
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            SpatialNode n = w.Graph.Add(new Vec3(0, 0, 0), 0.5, "N1");
            n.OwnerFactionTag = "A";
            w.Tuning.DebtInterestRate = 0.01;
            w.Tuning.InsolvencyFloor = 0;
            w.Tuning.CentralBankMaxAdjustmentFractionPerTick = 0;
            w.Tuning.CentralBankGrantAmount = 0;
            w.Tuning.CentralBankSupportTreasuryBuffer = 0;
            w.Tuning.CentralBankSupportRunwayTicks = 0;
            w.SetTreasury("A", 0);
            w.SetDebt("A", 10000);
            List<FactionState> states = States("A");

            w.AccrueIncome(states);
            MoneyLedger.Drain(states, w, 200, 48);

            Assert.Equal(10100, w.GetDebt("A"));
            Assert.Equal(0, w.GetTreasury("A"));
            Assert.DoesNotContain(states[0].MoneyLedger, e => e.Cause == MoneyCause.DebtInterest);
        }

        // ---- Personal book ----------------------------------------------------------------------

        [Fact]
        public void PersonalBook_FoldsByHourAndBumpsTheRevision_AndRoundTrips()
        {
            var book = new PlayerMoneyBook();
            book.Record(42, T0, MoneyCause.Refuel, -100, "N1", "RVN");
            book.Record(42, T0.AddMinutes(10), MoneyCause.Refuel, -50, "N1", "RVN");
            book.Record(42, T0, MoneyCause.Salvage, 300, "N1", "RVN");
            book.Record(0, T0, MoneyCause.Refuel, -1);    // no identity: nothing
            book.Record(42, T0, MoneyCause.Refuel, 0);    // no amount: nothing

            Assert.Equal(3, book.Revision(42));
            Assert.True(book.Dirty);
            Assert.Equal(2, book.Entries(42).Count);
            Assert.Equal(-150, book.Entries(42).Single(e => e.Cause == MoneyCause.Refuel).Amount);
            Assert.Empty(book.Entries(7));

            var reloaded = new PlayerMoneyBook();
            reloaded.Load(book.ToDoc(T0), T0);
            Assert.False(reloaded.Dirty);
            Assert.Equal(2, reloaded.Entries(42).Count);
            Assert.Equal(300, reloaded.Entries(42).Single(e => e.Cause == MoneyCause.Salvage).Amount);
        }

        [Fact]
        public void PersonalBook_ForgetsRowsOlderThanItsWindowOnLoad()
        {
            var book = new PlayerMoneyBook { Hours = 2 };
            book.Record(42, T0, MoneyCause.Repair, -10);
            var reloaded = new PlayerMoneyBook { Hours = 2 };
            reloaded.Load(book.ToDoc(T0), T0.AddHours(5));
            Assert.Empty(reloaded.Entries(42));
        }

        // ---- Player aggression -------------------------------------------------------------------

        [Fact]
        public void PlayerAggression_IsFiledForTheVictim_OncePerAttack()
        {
            WorldModel w = TestSupport.World();
            SpatialNode n = w.Graph.Add(new Vec3(0, 0, 0), 0.5, "N1");
            n.OwnerFactionTag = "A";
            double dmg = w.Tuning.PlayerAggressionMinDamage + 1;

            Assert.True(w.RegisterPlayerAggression("N1", dmg));
            w.UtcNow = w.UtcNow.AddSeconds(5);
            Assert.True(w.RegisterPlayerAggression("N1", dmg));   // the same attack
            w.UtcNow = w.UtcNow.AddSeconds(w.Tuning.PlayerAggressionEventGapSeconds + 1);
            Assert.True(w.RegisterPlayerAggression("N1", dmg));   // a new one

            List<FactionState> states = States("A");
            FactionEventLog.Drain(states, w, 60);
            Assert.Equal(2, states[0].RecentEvents.Count(e => e.Kind == FactionEventKind.PlayerAggression));
            Assert.All(states[0].RecentEvents, e => Assert.Null(e.ActorTag));
        }

        [Fact]
        public void PlayerAggression_SurvivesABrainFileRoundTrip()
        {
            var st = new FactionState { Tag = "A" };
            FactionEventLog.Append(st, new FactionEvent
            {
                Utc = T0, Kind = FactionEventKind.PlayerAggression, OtherTag = "A", NodeId = "N1",
            }, 60);
            BrainDoc doc = FactionStore.ToBrainDoc(st, Enumerable.Empty<SpatialNode>(), FactionStore.DefaultLogCap);
            FactionState reloaded = FactionStore.ApplyBrainDoc(doc, new SpatialGraph());
            Assert.Equal(FactionEventKind.PlayerAggression, reloaded.RecentEvents.Single().Kind);
        }

        // ---- Wire and wording --------------------------------------------------------------------

        [Fact]
        public void MoneySnapshot_RoundTrips()
        {
            var header = new WireMoneyHeader { FactionTag = "EXP", Treasury = 123456, Debt = 789 };
            var faction = new List<WireMoneyEntry>
            {
                new WireMoneyEntry { HourTicks = T0.Ticks, Cause = 1, Amount = -500, Count = 4, NodeId = "N1", NodeName = "Depot", OtherTag = "" },
            };
            var personal = new List<WireMoneyEntry>
            {
                new WireMoneyEntry { HourTicks = T0.Ticks, Cause = 14, Amount = -90, Count = 1, NodeId = null, OtherTag = "RVN" },
            };

            byte[] data = FactionsWire.WriteMoneySnapshot(header, faction, personal);
            WireMoneyHeader h;
            List<WireMoneyEntry> f, p;
            Assert.True(FactionsWire.TryReadMoneySnapshot(data, out h, out f, out p));
            Assert.Equal("EXP", h.FactionTag);
            Assert.Equal(123456, h.Treasury);
            Assert.Equal(789, h.Debt);
            WireMoneyEntry fe = Assert.Single(f);
            Assert.Equal(T0.Ticks, fe.HourTicks);
            Assert.Equal(1, fe.Cause);
            Assert.Equal(-500, fe.Amount);
            Assert.Equal(4, fe.Count);
            Assert.Equal("Depot", fe.NodeName);
            WireMoneyEntry pe = Assert.Single(p);
            Assert.Equal("", pe.NodeId);
            Assert.Equal("RVN", pe.OtherTag);

            bool stream;
            Assert.True(FactionsWire.TryReadMoneyRequest(FactionsWire.WriteMoneyRequest(true), out stream));
            Assert.True(stream);
        }

        [Fact]
        public void EveryCause_HasWording_AndTheWireMirrorKnowsExactlyTheEnum()
        {
            byte[] values = Enum.GetValues(typeof(MoneyCause)).Cast<MoneyCause>().Select(c => (byte)c).ToArray();
            Assert.Equal(values.Length, MoneyText.CauseCount);
            foreach (byte v in values)
            {
                Assert.True(MoneyText.IsKnown(v));
                Assert.NotEqual("Unrecognised", MoneyText.Name(v));
                Assert.DoesNotContain("does not recognise", MoneyText.Explain(v, false));
            }
            Assert.False(MoneyText.IsKnown(MoneyText.CauseCount));
        }
    }
}
