using System;

namespace Factions.Core
{
    /// <summary>
    /// The one token bucket for the whole server: refills <see cref="FactionTuning.NewsPerHourMax"/>
    /// an hour up to <see cref="FactionTuning.NewsBurst"/>. Each broadcast takes a token. A major may
    /// borrow one token ahead, once an hour, taking the level below zero; the refill pays it back
    /// before anything else can publish.
    /// </summary>
    public sealed class NewsBudget
    {
        public double Level;
        public DateTime RefillUtc;
        public DateTime LastBorrowUtc;

        /// <summary>A fresh bucket starts full.</summary>
        public static NewsBudget Full(FactionTuning t, DateTime now)
        {
            return new NewsBudget { Level = Capacity(t), RefillUtc = now };
        }

        public static double Capacity(FactionTuning t)
        {
            return Math.Max(1.0, t.NewsBurst);
        }

        /// <summary>Adds what has accrued since the last refill. A clock that went backwards adds
        /// nothing and re-anchors.</summary>
        public void Refill(DateTime now, FactionTuning t)
        {
            if (RefillUtc == DateTime.MinValue || now < RefillUtc) { RefillUtc = now; return; }
            double hours = (now - RefillUtc).TotalHours;
            Level = Math.Min(Capacity(t), Level + hours * Math.Max(0.0, t.NewsPerHourMax));
            RefillUtc = now;
        }

        public bool HasToken { get { return Level >= 1.0 - 1e-9; } }

        public bool TryTake()
        {
            if (!HasToken) return false;
            Level -= 1.0;
            return true;
        }

        /// <summary>Whether a major may borrow now: no token, nothing already owed, and no borrow in
        /// the last hour.</summary>
        public bool CanBorrow(DateTime now)
        {
            if (HasToken || Level < -1e-9) return false;
            return LastBorrowUtc == DateTime.MinValue || (now - LastBorrowUtc).TotalHours >= 1.0;
        }

        public bool TryBorrow(DateTime now)
        {
            if (!CanBorrow(now)) return false;
            Level -= 1.0;
            LastBorrowUtc = now;
            return true;
        }
    }
}
