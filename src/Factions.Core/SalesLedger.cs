using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Where a credit paid into, or out of, a faction treasury came from at its stores.</summary>
    public enum SalesChannel : byte
    {
        /// <summary>A hull bought off the shelf at one of the faction's stores.</summary>
        Hulls = 0,
        /// <summary>Goods, fuel or ammunition a player bought at one of the faction's stores.</summary>
        Goods = 1,
        /// <summary>What the faction's stores paid players for goods they sold to it. Money out.</summary>
        GoodsBought = 2,
        /// <summary>Surplus the central bank bought off the faction's stations.</summary>
        Bank = 3,
    }

    /// <summary>One UTC day of store proceeds, in credits.</summary>
    public sealed class SalesDay
    {
        /// <summary>Days since 0001-01-01 UTC (<see cref="SalesLedger.DayOf"/>).</summary>
        public int Day;
        public long Hulls;
        public long Goods;
        public long GoodsBought;
        public long Bank;

        public long Get(SalesChannel channel)
        {
            switch (channel)
            {
                case SalesChannel.Hulls: return Hulls;
                case SalesChannel.Goods: return Goods;
                case SalesChannel.GoodsBought: return GoodsBought;
                default: return Bank;
            }
        }

        internal void Add(SalesChannel channel, long credits)
        {
            switch (channel)
            {
                case SalesChannel.Hulls: Hulls += credits; break;
                case SalesChannel.Goods: Goods += credits; break;
                case SalesChannel.GoodsBought: GoodsBought += credits; break;
                default: Bank += credits; break;
            }
        }

        public bool IsEmpty { get { return Hulls == 0 && Goods == 0 && GoodsBought == 0 && Bank == 0; } }
    }

    /// <summary>
    /// What a player faction's stores and the central bank paid into its treasury, per UTC day, for
    /// the last <see cref="MaxDays"/> days (FAC-575, STO-2).
    ///
    /// <para><b>Bounded by construction.</b> One row per day with any proceeds, never more than
    /// <see cref="MaxDays"/> of them, oldest dropped first. It is persisted in the faction's brain
    /// file, and an unbounded history would grow every save for as long as the faction trades.</para>
    ///
    /// <para><b>A record of credits the ledger already booked, never a second ledger.</b> Each
    /// <see cref="Record"/> call sits beside the <see cref="WorldModel.Earn"/> or
    /// <see cref="WorldModel.Spend"/> it describes; nothing reads this to decide anything.</para>
    /// </summary>
    public sealed class SalesLedger
    {
        public const int MaxDays = 14;

        /// <summary>Oldest first, one row per day, at most <see cref="MaxDays"/>.</summary>
        public readonly List<SalesDay> Days = new List<SalesDay>();

        public static int DayOf(DateTime utc)
        {
            return (int)(utc.Ticks / TimeSpan.TicksPerDay);
        }

        public bool IsEmpty { get { return Days.Count == 0; } }

        /// <summary>Adds <paramref name="credits"/> to the day <paramref name="utc"/> falls on. A
        /// non-positive amount, or a day already older than the window, records nothing.</summary>
        public void Record(DateTime utc, SalesChannel channel, long credits)
        {
            if (credits <= 0) return;
            int day = DayOf(utc);
            SalesDay row = RowFor(day);
            if (row == null) return;
            row.Add(channel, credits);
            Trim(day);
        }

        /// <summary>Restores one persisted row; empty and duplicate days fold together.</summary>
        public void Restore(SalesDay row)
        {
            if (row == null || row.IsEmpty) return;
            SalesDay into = RowFor(row.Day);
            if (into == null) return;
            into.Hulls += row.Hulls;
            into.Goods += row.Goods;
            into.GoodsBought += row.GoodsBought;
            into.Bank += row.Bank;
            Trim(row.Day);
        }

        /// <summary>The sum over the <paramref name="days"/> days ending on <paramref name="nowUtc"/>'s
        /// day, inclusive: 1 is today.</summary>
        public long Total(SalesChannel channel, DateTime nowUtc, int days)
        {
            if (days <= 0) return 0;
            int today = DayOf(nowUtc);
            int first = today - days + 1;
            long sum = 0;
            for (int i = 0; i < Days.Count; i++)
                if (Days[i].Day >= first && Days[i].Day <= today) sum += Days[i].Get(channel);
            return sum;
        }

        /// <summary>The row for <paramref name="day"/>, inserted in order when missing; null when
        /// the day is older than everything the window keeps.</summary>
        private SalesDay RowFor(int day)
        {
            int newest = Days.Count > 0 ? Days[Days.Count - 1].Day : int.MinValue;
            if (newest != int.MinValue && day <= newest - MaxDays) return null;
            for (int i = Days.Count - 1; i >= 0; i--)
            {
                if (Days[i].Day == day) return Days[i];
                if (Days[i].Day < day)
                {
                    var row = new SalesDay { Day = day };
                    Days.Insert(i + 1, row);
                    return row;
                }
            }
            var first = new SalesDay { Day = day };
            Days.Insert(0, first);
            return first;
        }

        /// <summary>Drops every row more than <see cref="MaxDays"/> days before the newest.</summary>
        private void Trim(int day)
        {
            int newest = Days.Count > 0 ? Math.Max(day, Days[Days.Count - 1].Day) : day;
            int keepFrom = newest - MaxDays + 1;
            int drop = 0;
            while (drop < Days.Count && Days[drop].Day < keepFrom) drop++;
            if (drop > 0) Days.RemoveRange(0, drop);
        }
    }
}
