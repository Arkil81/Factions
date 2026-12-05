using System;
using System.Collections.Generic;
using Factions.Wire;
using FactionsUI.Events;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The Money view's client-side totals (FAC-609): the numbers the detail panel prints
    /// as "where did it go".</summary>
    public class MoneyWorldTests
    {
        private static readonly DateTime Now = new DateTime(2026, 1, 2, 12, 30, 0, DateTimeKind.Utc);

        private static WireMoneyEntry Row(int hoursAgo, byte cause, long amount)
        {
            DateTime hour = new DateTime(Now.Year, Now.Month, Now.Day, Now.Hour, 0, 0, DateTimeKind.Utc).AddHours(-hoursAgo);
            return new WireMoneyEntry { HourTicks = hour.Ticks, Cause = cause, Amount = amount, Count = 1 };
        }

        [Fact]
        public void Sum_SeparatesTheAccounts_AndKeepsOnlyTheWindow()
        {
            var world = new MoneyWorld();
            world.Apply(new WireMoneyHeader { FactionTag = "EXP", Treasury = 1000, Debt = 0 },
                new List<WireMoneyEntry>
                {
                    Row(0, 1, -300),     // upkeep, this hour
                    Row(3, 1, -200),     // upkeep
                    Row(2, 9, 1000),     // store sale
                    Row(30, 9, 99999),   // outside 24 h
                },
                new List<WireMoneyEntry> { Row(1, 14, -50) });

            MoneyWorld.Totals faction = world.Sum(false, 24, Now);
            Assert.Equal(1000, faction.In);
            Assert.Equal(500, faction.Out);
            Assert.Equal(500, faction.Net);
            Assert.Equal(9, faction.ByCause[0].Key);    // largest movement first
            Assert.Equal(-500, faction.ByCause[1].Value);

            MoneyWorld.Totals personal = world.Sum(true, 24, Now);
            Assert.Equal(0, personal.In);
            Assert.Equal(50, personal.Out);
            Assert.Single(personal.ByCause);
        }

        [Fact]
        public void Apply_OrdersNewestFirst_AndKeysSurviveASnapshot()
        {
            var world = new MoneyWorld();
            var faction = new List<WireMoneyEntry> { Row(5, 1, -1), Row(0, 9, 5) };
            world.Apply(new WireMoneyHeader { FactionTag = "EXP" }, faction, new List<WireMoneyEntry> { Row(2, 14, -3) });

            Assert.Equal(3, world.Rows.Count);
            Assert.True(world.Rows[0].HourUtc >= world.Rows[1].HourUtc && world.Rows[1].HourUtc >= world.Rows[2].HourUtc);
            string key = world.Rows[0].Key;
            int revision = world.Revision;

            world.Apply(new WireMoneyHeader { FactionTag = "EXP" }, new List<WireMoneyEntry> { Row(5, 1, -1), Row(0, 9, 50) }, null);
            Assert.Equal(key, world.Rows[0].Key);
            Assert.True(world.Revision > revision);
        }
    }
}
