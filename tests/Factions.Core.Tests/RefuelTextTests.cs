using System;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The Refuel quote and result state litres and tank level, and claim full tanks only
    /// when every tank the plan could reach was filled.</summary>
    public class RefuelTextTests
    {
        // The FAC-567 purchase: four 1,000,000 L tanks at about half, a wallet that covered 92,526 L.
        private const double Held = 1989006;
        private const double Capacity = 4000000;

        [Fact]
        public void FundsLimitedQuote_StatesLitresAndLevel_AndClaimsNoFilledTank()
        {
            string q = RefuelText.Quote("Brokkr", "hydrogen", 92526, 74575, Held, Capacity, fillsAll: false);

            Assert.StartsWith("Add 92,526 L of hydrogen to Brokkr for 74,575 cr?", q);
            Assert.Contains("Hydrogen in your tanks: 1,989,006 L to 2,081,532 L of 4,000,000 L (49% to 52%).", q);
            Assert.DoesNotContain("Fill", q, StringComparison.Ordinal);
        }

        [Fact]
        public void FundsLimitedResult_StatesWhatArrived_AndWhereTheTanksStand()
        {
            string r = RefuelText.Result("Brokkr", "hydrogen", 92526, Held, Capacity, fillsAll: false);

            Assert.StartsWith("Added 92,526 L of hydrogen to Brokkr.", r);
            Assert.EndsWith("Hydrogen in your tanks: 2,081,532 L of 4,000,000 L (52%).", r);
            Assert.DoesNotContain("Filled", r, StringComparison.Ordinal);
        }

        [Fact]
        public void CompleteFill_SaysFilled_AndReadsFull()
        {
            string q = RefuelText.Quote("Brokkr", "oxygen", 2010994, 1600000, Held, Capacity, fillsAll: true);
            string r = RefuelText.Result("Brokkr", "oxygen", 2010994, Held, Capacity, fillsAll: true);

            Assert.StartsWith("Fill the oxygen tanks on Brokkr with 2,010,994 L for 1,600,000 cr?", q);
            Assert.Contains("to 4,000,000 L of 4,000,000 L (49% to 100%).", q);
            Assert.StartsWith("Filled the oxygen tanks on Brokkr with 2,010,994 L.", r);
            Assert.EndsWith("Oxygen in your tanks: 4,000,000 L of 4,000,000 L (100%).", r);
        }

        [Fact]
        public void Percent_NeverRoundsAPartialFillUpToFull()
        {
            Assert.Equal("99%", RefuelText.Percent(3999999, Capacity, full: false));
            Assert.Equal("100%", RefuelText.Percent(3999999, Capacity, full: true));
            Assert.Equal("0%", RefuelText.Percent(0, 0, full: false));
        }
    }

    /// <summary>The suit guard's arithmetic: a purchase fits only when all of its litres do.</summary>
    public class GasStoreUnitsFitsTests
    {
        [Fact]
        public void OneStoreUnit_DoesNotFitAnEmptyVanillaSuit()
        {
            Assert.False(GasStoreUnits.Fits(1, 30));    // oxygen
            Assert.False(GasStoreUnits.Fits(1, 125));   // hydrogen
            Assert.False(GasStoreUnits.Fits(1999, 30)); // the FAC-568 purchase
        }

        [Fact]
        public void Fits_WhenEveryLitreHasRoom()
        {
            Assert.True(GasStoreUnits.Fits(1, 1000));
            Assert.True(GasStoreUnits.Fits(2, 2500));
            Assert.False(GasStoreUnits.Fits(3, 2999.9));
        }
    }
}
