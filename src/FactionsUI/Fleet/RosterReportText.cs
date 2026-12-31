using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Wire;

namespace FactionsUI.Fleet;

// SE-free on purpose, with RosterText: the words the Fleet and History windows write about what a
// roster is doing and has done.

/// <summary>What <see cref="WireRosterReport"/> reads as: the fuel field, the status lines, and the
/// History table's cells. <c>itemName</c> names an inventory key and <c>amount</c> writes a number of its
/// units to fit a column.</summary>
internal static class RosterReportText
{
    /// <summary>Goods named in a table cell before the rest go to its tooltip.</summary>
    internal const int GoodsInCell = 2;

    private static string N(long n) { return n.ToString("N0", CultureInfo.InvariantCulture); }

    /// <summary>An amount and its item: a gas's own name ends in the unit its price is per, which the
    /// amount already carries.</summary>
    private static string Item(string key, long units, Func<string, string> itemName, Func<string, long, string> amount)
    {
        return itemName(key).Replace(" (gas, kL)", "") + " " + amount(key, units);
    }

    /// <summary>The fuel the home station holds for the roster's ships. Attention while a fuel is under
    /// what the station keeps back for its own departures, or out.</summary>
    internal static FieldText Fuel(WireRosterReport? report, string home, Func<string, string> itemName,
                                   Func<string, long, string> amount)
    {
        if (!report.HasValue) return new FieldText("...");
        WireRosterItem[] fuel = report.Value.Fuel ?? new WireRosterItem[0];
        if (fuel.Length == 0)
            return new FieldText("not counted", Tone.Plain,
                "Counted for a roster with a home station you own and ships that burn fuel.");
        var parts = new List<string>();
        var tip = new StringBuilder("Held at " + home + " for departing ships:");
        bool low = false;
        foreach (WireRosterItem f in fuel)
        {
            string held = Item(f.Key, f.Units, itemName, amount);
            parts.Add(held);
            tip.Append('\n').Append(held).Append(" held");
            if (f.Keep > 0) tip.Append(", ").Append(amount(f.Key, f.Keep)).Append(" wanted for the next departures");
            if (f.Units <= 0 || f.Units < f.Keep) low = true;
        }
        return new FieldText(string.Join(", ", parts.ToArray()), low ? Tone.Attention : Tone.Good, tip.ToString());
    }

    /// <summary>The status lines, one per line; empty before the server has answered.</summary>
    internal static List<string> Status(WireRosterReport? report)
    {
        var lines = new List<string>();
        if (!report.HasValue) return lines;
        if (!report.Value.Ok)
        {
            if (!string.IsNullOrEmpty(report.Value.Refusal)) lines.Add(report.Value.Refusal);
            return lines;
        }
        foreach (WireRosterStatusLine l in report.Value.Status ?? new WireRosterStatusLine[0]) lines.Add(l.Text);
        return lines;
    }

    /// <summary>The hour the trips ended in, in local time: "14:00", or "Tue 14:00" on another day.</summary>
    internal static string When(DateTime local, DateTime nowLocal)
    {
        return local.ToString(local.Date == nowLocal.Date ? "HH:00" : "ddd HH:00", CultureInfo.InvariantCulture);
    }

    internal static string Where(WireRosterTrip t)
    {
        string place = string.IsNullOrEmpty(t.NodeId) ? "" : UiText.Place(t.Place, t.NodeId);
        if (string.IsNullOrEmpty(t.OtherTag)) return place;
        return place.Length == 0 ? "[" + t.OtherTag + "]" : place + "  [" + t.OtherTag + "]";
    }

    internal static FieldText Ships(WireRosterTrip t)
    {
        if (t.Lost <= 0) return new FieldText(N(t.Ships));
        return new FieldText(N(t.Ships) + ", " + N(t.Lost) + " lost", Tone.Attention,
            N(t.Lost) + " of " + N(t.Ships) + " ships sent did not come home.");
    }

    internal static FieldText Goods(WireRosterTrip t, Func<string, string> itemName, Func<string, long, string> amount)
    {
        WireRosterItem[] items = t.Items ?? new WireRosterItem[0];
        if (items.Length == 0) return new FieldText("-");
        var cell = new List<string>();
        var tip = new StringBuilder();
        for (int i = 0; i < items.Length; i++)
        {
            string line = Item(items[i].Key, items[i].Units, itemName, amount);
            if (i < GoodsInCell) cell.Add(line);
            if (i > 0) tip.Append('\n');
            tip.Append(line);
        }
        string text = string.Join(", ", cell.ToArray());
        if (items.Length > GoodsInCell) text += ", +" + (items.Length - GoodsInCell) + " more";
        return new FieldText(text, Tone.Plain, tip.ToString());
    }

    internal static FieldText Money(long credits, string tip)
    {
        return credits == 0 ? new FieldText("-", Tone.Plain, tip) : new FieldText(UiText.Credits(credits), Tone.Plain, tip);
    }

    internal static FieldText FuelUsed(WireRosterTrip t, Func<string, long, string> amount)
    {
        var parts = new List<string>();
        if (t.GasLitres > 0) parts.Add(amount("Gas:Hydrogen", t.GasLitres));
        if (t.ReactorKg > 0) parts.Add(N(t.ReactorKg) + " kg");
        if (parts.Count == 0) return new FieldText("-");
        return new FieldText(string.Join(", ", parts.ToArray()), Tone.Plain,
            "Gas in litres and reactor fuel in kilograms, from your stock or bought on the way.");
    }

    internal static FieldText Fights(WireRosterTrip t)
    {
        return t.Fights <= 0 ? new FieldText("-") : new FieldText(N(t.Won) + " of " + N(t.Fights) + " won",
            t.Won < t.Fights ? Tone.Attention : Tone.Good);
    }

    internal static string Heading(string roster, int hours)
    {
        return roster + "  -  the last " + N(hours) + " hours";
    }

    /// <summary>What the History window says when it has no trips to list.</summary>
    internal static string Idle(WireRosterReport? report)
    {
        if (!report.HasValue) return StatusText.Waiting;
        if (!report.Value.Ok) return report.Value.Refusal ?? "";
        return (report.Value.Rows ?? new WireRosterTrip[0]).Length == 0
            ? "No trip of this roster has ended in the last " + N(report.Value.Hours) + " hours."
            : "Trips are listed when they end. A Keep for any work roster lists those of free ships of its designs.";
    }
}
