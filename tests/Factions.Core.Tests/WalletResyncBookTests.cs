using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class WalletResyncBookTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 5, 15, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void An_account_changed_within_the_window_is_resent()
        {
            var book = new WalletResyncBook(TimeSpan.FromMinutes(10));
            book.Record(263437434673842544, T0);
            var into = new List<long>();
            book.Recent(T0.AddMinutes(9), into);
            Assert.Equal(new[] { 263437434673842544L }, into);
        }

        [Fact]
        public void An_account_that_last_changed_before_the_window_is_dropped()
        {
            var book = new WalletResyncBook(TimeSpan.FromMinutes(10));
            book.Record(1, T0);
            book.Record(2, T0.AddMinutes(5));
            var into = new List<long>();
            book.Recent(T0.AddMinutes(11), into);
            Assert.Equal(new[] { 2L }, into);
            Assert.Equal(1, book.Count);
        }

        [Fact]
        public void A_later_change_keeps_the_account_in_the_window()
        {
            var book = new WalletResyncBook(TimeSpan.FromMinutes(10));
            book.Record(1, T0);
            book.Record(1, T0.AddMinutes(8));
            var into = new List<long>();
            book.Recent(T0.AddMinutes(15), into);
            Assert.Equal(new[] { 1L }, into);
        }

        [Fact]
        public void Accounts_come_back_oldest_change_first_once_each()
        {
            var book = new WalletResyncBook(TimeSpan.FromMinutes(10));
            book.Record(3, T0.AddSeconds(30));
            book.Record(1, T0);
            book.Record(2, T0.AddSeconds(10));
            book.Record(3, T0.AddSeconds(40));
            var into = new List<long>();
            book.Recent(T0.AddMinutes(1), into);
            Assert.Equal(new[] { 1L, 2L, 3L }, into);
        }

        [Fact]
        public void Identifier_zero_is_not_an_account()
        {
            var book = new WalletResyncBook(TimeSpan.FromMinutes(10));
            book.Record(0, T0);
            Assert.Equal(0, book.Count);
        }

        [Fact]
        public void The_list_is_cleared_before_it_is_filled()
        {
            var book = new WalletResyncBook(TimeSpan.FromMinutes(10));
            var into = new List<long> { 99 };
            book.Recent(T0, into);
            Assert.Empty(into);
        }
    }
}
