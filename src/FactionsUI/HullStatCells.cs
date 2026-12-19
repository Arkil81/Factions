using System;
using System.Collections.Generic;
using System.Globalization;
using Factions.Wire;
using Sandbox.Graphics.GUI;

namespace FactionsUI;

/// <summary>
/// A hull's stat columns — roles, size, thrust, cargo, damage, drill and bill — as the Build dialog
/// (<see cref="HullPicker"/>) and the roster editor (<see cref="Fleet.RosterEditScreen"/>) both draw
/// them, so a hull reads the same in either. Every cell carries its raw value as UserData, so a
/// column sorts on the number rather than its formatted text (<see cref="Compare"/>).
/// </summary>
internal static class HullStatCells
{
    internal const int Count = 7;

    /// <summary>The columns by position, for a table that shows only some of them
    /// (<see cref="AddOne"/>).</summary>
    internal const int Roles = 0, Size = 1, Propulsion = 2, Cargo = 3, Damage = 4, Drill = 5, Bill = 6;

    internal static readonly string[] Titles = { "Roles", "Size", "Thrust", "Cargo (L)", "Damage/s", "Drill", "Bill (units)" };

    /// <summary>Appends the seven stat cells for <paramref name="p"/>. <paramref name="roles"/> is
    /// what the Roles column lists; null lists every role the hull fits.</summary>
    internal static void Add(MyGuiControlTable.Row row, WireBuildPrefab p, IList<string> roles)
    {
        for (int i = 0; i < Count; i++) AddOne(row, p, i, roles);
    }

    /// <summary>Appends the one stat cell at <paramref name="column"/>.</summary>
    internal static void AddOne(MyGuiControlTable.Row row, WireBuildPrefab p, int column, IList<string> roles = null)
    {
        switch (column)
        {
            case Roles:
                var shown = new List<string>();
                foreach (string r in roles ?? (IList<string>)p.Roles ?? new string[0])
                    if (!string.IsNullOrEmpty(r)) shown.Add(UiText.Role(r));
                string roleWords = string.Join(", ", shown.ToArray());
                row.AddCell(Text(roleWords, roleWords));
                break;
            case Size:
                row.AddCell(Text(SizeLetter(p.GridSize), p.GridSize ?? ""));
                break;
            case Propulsion:
                string thrust = Thrust(p);
                row.AddCell(Text(thrust, thrust));
                break;
            case Cargo:
                row.AddCell(CountCell(p.CargoLiters, " L"));
                break;
            case Damage:
                row.AddCell(CountCell((long)Math.Round(p.Dps), " dps"));
                break;
            case Drill:
                row.AddCell(Number(p.DrillYieldScore,
                    p.DrillYieldScore > 0 ? p.DrillYieldScore.ToString("N1", CultureInfo.InvariantCulture) : "-", null));
                break;
            default:
                string billSummary = CostText.BillSummary(p.Bill);
                row.AddCell(Number(p.BomUnits, Quantities.Count(p.BomUnits),
                    Quantities.Exact(p.BomUnits) + " units" + (billSummary.Length > 0 ? " - " + billSummary : "")));
                break;
        }
    }

    /// <summary>Seven blank cells, for a design the server sent no numbers for.</summary>
    internal static void AddBlank(MyGuiControlTable.Row row)
    {
        for (int i = 0; i < Count; i++) row.AddCell(Text("", null));
    }

    internal static string Thrust(WireBuildPrefab p)
    {
        return string.IsNullOrEmpty(p.Propulsion) ? "none" : p.Propulsion;
    }

    internal static string SizeLetter(string gridSize)
    {
        return (gridSize ?? "").Length > 0 ? gridSize.Substring(0, 1).ToUpperInvariant() : "?";
    }

    /// <summary>Text plus the same text as its tooltip: a hull name or a thrust list can be wider
    /// than its column, and the table clips rather than wraps.</summary>
    internal static MyGuiControlTable.Cell Text(string text, string tooltip)
    {
        return new MyGuiControlTable.Cell(text, text, tooltip);
    }

    internal static MyGuiControlTable.Cell Number(double value, string text, string tooltip)
    {
        return new MyGuiControlTable.Cell(text, value, tooltip);
    }

    /// <summary>k/M/G past four digits, because the columns hold about six characters; the exact
    /// figure is the tooltip, and the raw value is what the column sorts on.</summary>
    internal static MyGuiControlTable.Cell CountCell(long value, string unit)
    {
        return Number(value, Quantities.Count(value), Quantities.Exact(value) + unit);
    }

    /// <summary>Numbers as numbers, everything else as text, case ignored.</summary>
    internal static int Compare(MyGuiControlTable.Cell a, MyGuiControlTable.Cell b)
    {
        object x = a != null ? a.UserData : null;
        object y = b != null ? b.UserData : null;
        if (x is double && y is double) return ((double)x).CompareTo((double)y);
        return string.Compare(x as string ?? "", y as string ?? "", StringComparison.OrdinalIgnoreCase);
    }
}
