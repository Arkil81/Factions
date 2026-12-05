using System;
using System.Collections.Generic;
using Factions.Wire;

namespace FactionsUI.Events;

/// <summary>
/// The client's copy of the viewer's money (FAC-609): their faction's treasury, debt and hourly
/// ledger, and their own personal book. SE-free, so the totals the Money view prints are tested
/// without a game.
/// </summary>
internal sealed class MoneyWorld
{
    /// <summary>Faction rows and personal rows together, newest hour first.</summary>
    public readonly List<MoneyRow> Rows = new List<MoneyRow>();

    /// <summary>Empty for a player in no registered faction: there are then no faction rows.</summary>
    public string FactionTag = "";
    public long Treasury;
    public long Debt;

    public bool HasSnapshot { get; private set; }
    public DateTime LastSnapshotUtc { get; private set; }
    public int Revision { get; private set; }

    public void Apply(WireMoneyHeader header, List<WireMoneyEntry> faction, List<WireMoneyEntry> personal)
    {
        FactionTag = header.FactionTag ?? "";
        Treasury = header.Treasury;
        Debt = header.Debt;

        Rows.Clear();
        if (faction != null) foreach (WireMoneyEntry e in faction) Rows.Add(new MoneyRow(e, false));
        if (personal != null) foreach (WireMoneyEntry e in personal) Rows.Add(new MoneyRow(e, true));
        Rows.Sort((a, b) => b.HourUtc.CompareTo(a.HourUtc));

        HasSnapshot = true;
        LastSnapshotUtc = DateTime.UtcNow;
        Revision++;
    }

    public void Clear()
    {
        Rows.Clear();
        FactionTag = "";
        Treasury = 0;
        Debt = 0;
        HasSnapshot = false;
        Revision++;
    }

    /// <summary>
    /// Money in and out of one account over the <paramref name="hours"/> before
    /// <paramref name="nowUtc"/>, by cause, largest movement first. A bucket counts when its hour
    /// started inside the window, so the current, still-open hour is included.
    /// </summary>
    public Totals Sum(bool personal, int hours, DateTime nowUtc)
    {
        var t = new Totals();
        DateTime from = nowUtc.AddHours(-hours);
        var byCause = new Dictionary<byte, long>();
        foreach (MoneyRow r in Rows)
        {
            if (r.Personal != personal || r.HourUtc.AddHours(1) <= from) continue;
            if (r.Amount > 0) t.In += r.Amount; else t.Out -= r.Amount;
            long v;
            byCause.TryGetValue(r.Cause, out v);
            byCause[r.Cause] = v + r.Amount;
        }
        foreach (KeyValuePair<byte, long> kv in byCause)
            if (kv.Value != 0) t.ByCause.Add(new KeyValuePair<byte, long>(kv.Key, kv.Value));
        t.ByCause.Sort((a, b) => Math.Abs(b.Value).CompareTo(Math.Abs(a.Value)));
        return t;
    }

    internal sealed class Totals
    {
        public long In;
        public long Out;
        public long Net => In - Out;
        /// <summary>Net per cause, largest magnitude first; causes that netted to zero are left out.</summary>
        public readonly List<KeyValuePair<byte, long>> ByCause = new List<KeyValuePair<byte, long>>();
    }

    internal sealed class MoneyRow
    {
        public readonly DateTime HourUtc;
        public readonly byte Cause;
        public readonly long Amount;
        public readonly int Count;
        public readonly string NodeId;
        public readonly string NodeName;
        public readonly string OtherTag;
        /// <summary>True for the viewer's own wallet, false for their faction's treasury.</summary>
        public readonly bool Personal;

        /// <summary>Stable across snapshots, so the selection survives an amount growing.</summary>
        public readonly string Key;

        public MoneyRow(WireMoneyEntry w, bool personal)
        {
            HourUtc = new DateTime(w.HourTicks, DateTimeKind.Utc);
            Cause = w.Cause;
            Amount = w.Amount;
            Count = w.Count > 0 ? w.Count : 1;
            NodeId = w.NodeId ?? "";
            NodeName = string.IsNullOrEmpty(w.NodeName) ? NodeId : w.NodeName;
            OtherTag = w.OtherTag ?? "";
            Personal = personal;
            Key = (personal ? "p:" : "f:") + w.HourTicks + ":" + w.Cause + ":" + NodeId + ":" + OtherTag;
        }
    }
}
