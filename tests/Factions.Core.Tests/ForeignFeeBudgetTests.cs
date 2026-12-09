using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A player faction's foreign-fee budget and stockpile limit (ForeignFeeBudget, FAC-622).</summary>
    public class ForeignFeeBudgetTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 9, 12, 30, 0, DateTimeKind.Utc);

        private static void Row(FactionState st, int hoursAgo, MoneyCause cause, long amount)
        {
            st.MoneyLedger.Add(new MoneyEntry
            {
                HourUtc = MoneyLedger.HourOf(Now).AddHours(-hoursAgo),
                Cause = cause,
                Amount = amount,
                Count = 1,
            });
        }

        private static FactionState Player()
        {
            return new FactionState { Tag = "PLY", IsPlayerFaction = true };
        }

        [Fact]
        public void Remaining_IsTheShareOfEarnedIncome_LessFeesPaid_LessFeesStillOwed()
        {
            FactionTuning t = TestSupport.Tuning();
            FactionState st = Player();
            Row(st, 0, MoneyCause.TradeSettlement, 60000000);
            Row(st, 2, MoneyCause.BankPurchase, 40000000);
            Row(st, 1, MoneyCause.MiningFee, -20000000);

            Assert.Equal(0.5, t.ForeignFeeIncomeFraction, 9);
            // 0.5 x 100M earned - 20M paid - 10M owed by trips in flight.
            Assert.Equal(20000000, ForeignFeeBudget.Remaining(st, Now, 10000000, t));
            Assert.Equal(-5000000, ForeignFeeBudget.Remaining(st, Now, 35000000, t));
        }

        [Fact]
        public void RescueMoneyAndMembersMoney_AreNotEarnedIncome_AndABuyersSpendIsNotNegativeIncome()
        {
            FactionTuning t = TestSupport.Tuning();
            FactionState st = Player();
            Row(st, 0, MoneyCause.BankGrant, 500000000);
            Row(st, 0, MoneyCause.BankLoan, 250000000);
            Row(st, 0, MoneyCause.InsolvencyFloor, 50000);
            Row(st, 0, MoneyCause.MemberDeposit, 200000000);
            Row(st, 0, MoneyCause.Restoration, 3000000);
            Row(st, 0, MoneyCause.Adjustment, 7000000);
            Row(st, 0, MoneyCause.Gift, 1000000);

            Assert.Equal(0, ForeignFeeBudget.EarnedSince(st.MoneyLedger, ForeignFeeBudget.WindowStart(Now, t)));
            Assert.Equal(0, ForeignFeeBudget.Remaining(st, Now, 0, t));

            // A Trade bucket that was a purchase does not cancel one that was a sale.
            Row(st, 0, MoneyCause.TradeSettlement, 30000000);
            Row(st, 1, MoneyCause.TradeSettlement, -30000000);
            Assert.Equal(30000000, ForeignFeeBudget.EarnedSince(st.MoneyLedger, ForeignFeeBudget.WindowStart(Now, t)));
        }

        [Fact]
        public void TheWindow_IsTheLastSixWholeHours_IncludingTheCurrentOne()
        {
            FactionTuning t = TestSupport.Tuning();
            FactionState st = Player();
            Row(st, 5, MoneyCause.TradeSettlement, 10000000);
            Row(st, 6, MoneyCause.TradeSettlement, 99000000);
            Row(st, 6, MoneyCause.MiningFee, -99000000);

            DateTime from = ForeignFeeBudget.WindowStart(Now, t);
            Assert.Equal(10000000, ForeignFeeBudget.EarnedSince(st.MoneyLedger, from));
            Assert.Equal(0, ForeignFeeBudget.FeesPaidSince(st.MoneyLedger, from));
        }

        [Fact]
        public void TheLeadersShare_ReplacesTheWorldDefault_AndDefaultRestoresIt()
        {
            FactionTuning t = TestSupport.Tuning();
            FactionState st = Player();
            Row(st, 0, MoneyCause.StoreSale, 80000000);

            Assert.Equal(40000000, ForeignFeeBudget.Remaining(st, Now, 0, t));
            st.ForeignFeeIncomeFraction = 1.25;
            Assert.Equal(100000000, ForeignFeeBudget.Remaining(st, Now, 0, t));
            st.ForeignFeeIncomeFraction = 0;
            Assert.Equal(0, ForeignFeeBudget.Remaining(st, Now, 0, t));
            st.ForeignFeeIncomeFraction = null;
            Assert.Equal(40000000, ForeignFeeBudget.Remaining(st, Now, 0, t));
        }

        [Fact]
        public void Stockpiled_IsOffWithNoLimit_AndRefusesOnlyWhenMostOfTheLoadIsOverItsLimit()
        {
            FactionState st = Player();
            var hub = new SpatialNode { Id = "Hub" };
            hub.Inventory["Ore:Ice"] = 150000000;
            hub.Inventory["Ore:Stone"] = 1000;
            var iceOnly = new Dictionary<string, double> { { "Ore:Ice", 1.0 } };
            var mostlyStone = new Dictionary<string, double> { { "Ore:Ice", 0.3 }, { "Ore:Stone", 0.7 } };
            var halfIce = new Dictionary<string, double> { { "Ore:Ice", 0.5 }, { "Ore:Stone", 0.5 } };

            Assert.False(ForeignFeeBudget.Stockpiled(st, hub, iceOnly));

            st.ForeignStockpileLimits["Ore:Ice"] = 100000000;
            Assert.True(ForeignFeeBudget.Stockpiled(st, hub, iceOnly));
            Assert.False(ForeignFeeBudget.Stockpiled(st, hub, mostlyStone));
            Assert.True(ForeignFeeBudget.Stockpiled(st, hub, halfIce));

            st.ForeignStockpileLimits["Ore:Ice"] = 200000000;
            Assert.False(ForeignFeeBudget.Stockpiled(st, hub, iceOnly));

            st.ForeignStockpileLimits.Clear();
            Assert.False(ForeignFeeBudget.Stockpiled(st, hub, halfIce));
        }

        [Fact]
        public void LeaderSettings_SurviveABrainRoundTrip_AndAreOmittedWhenUnset()
        {
            FactionState st = Player();
            st.ForeignFeeIncomeFraction = 0.25;
            st.ForeignStockpileLimits["Ore:Ice"] = 1000000;

            var graph = new SpatialGraph();
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "factions-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FactionStore(dir);
                store.SaveBrain(FactionStore.ToBrainDoc(st, graph.OwnedBy("PLY"), FactionStore.DefaultLogCap));
                FactionState back = FactionStore.ApplyBrainDoc(store.LoadBrain("PLY"), new SpatialGraph());
                Assert.Equal(0.25, back.ForeignFeeIncomeFraction.Value, 9);
                Assert.Equal(1000000, back.ForeignStockpileLimits["Ore:Ice"]);
            }
            finally
            {
                try { System.IO.Directory.Delete(dir, true); } catch { }
            }

            BrainDoc plain = FactionStore.ToBrainDoc(new FactionState { Tag = "Q" }, graph.OwnedBy("Q"), FactionStore.DefaultLogCap);
            Assert.Null(plain.ForeignFeeIncomeFraction);
            Assert.Null(plain.ForeignStockpileLimits);
        }
    }
}
