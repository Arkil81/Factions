using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using Sandbox.Graphics.GUI;

namespace FactionsUI;

/// <summary>
/// Rebuilding a <see cref="MyGuiControlTable"/> without losing the player's place in it.
///
/// <para><see cref="MyGuiControlTable.Clear"/> drops the selection and every <c>Add</c> re-runs the
/// table's scrollbar layout, which leaves it at the top. A screen that rebuilds its rows on every
/// server snapshot therefore throws the player back to row 0 each time one lands, and a row below
/// the fold can never be kept in view long enough to act on. Two rules avoid that: rebuild only when
/// the content actually changed (<see cref="Changed"/>), and when it did, put the scroll position
/// back (<see cref="PreservingScroll"/>).</para>
/// </summary>
internal static class TableRows
{
    /// <summary>True when <paramref name="signature"/> differs from <paramref name="drawn"/>, which is
    /// then updated to it. The signature is whatever text identifies the rows as drawn: keys, the
    /// numbers shown, their order.</summary>
    internal static bool Changed(ref string drawn, string signature)
    {
        if (string.Equals(drawn, signature, StringComparison.Ordinal)) return false;
        drawn = signature;
        return true;
    }

    /// <summary>Runs <paramref name="rebuild"/> and restores the scroll offset it had before. The
    /// scrollbar clamps the value to the new row count, so a shorter list lands on its last page
    /// rather than past the end.</summary>
    internal static void PreservingScroll(MyGuiControlTable table, Action rebuild)
    {
        float offset = table != null && table.ScrollBar != null ? table.ScrollBar.Value : 0f;
        rebuild();
        if (table != null && table.ScrollBar != null && offset > 0f)
            table.ScrollBar.Value = offset;
    }

    /// <summary>Replaces a table's rows when their keys, texts or tooltips differ from what is drawn,
    /// keeping the scroll position and the column last sorted by. The selection is the caller's to
    /// put back (<see cref="Reselect"/>).</summary>
    internal static void Fill(MyGuiControlTable table, List<MyGuiControlTable.Row> rows, ref string drawn)
    {
        var signature = new StringBuilder("rows");
        foreach (MyGuiControlTable.Row row in rows)
        {
            signature.Append('\n').Append(row.UserData as string);
            for (int i = 0; i < row.CellCount; i++)
            {
                MyGuiControlTable.Cell cell = row.GetCell(i);
                signature.Append('\t').Append(cell.Text);
                if (cell.ToolTip == null) continue;
                foreach (MyColoredText line in cell.ToolTip.ToolTips) signature.Append('\v').Append(line.Text);
            }
        }
        if (!Changed(ref drawn, signature.ToString())) return;
        PreservingScroll(table, () =>
        {
            table.Clear();
            foreach (MyGuiControlTable.Row row in rows) table.Add(row);
            // A no-op until a header is clicked, so the order the rows came in is the default.
            table.Sort(switchSort: false);
        });
    }

    /// <summary>Puts a table's selection on the row with this key. False, with nothing selected, when
    /// it has no such row.</summary>
    internal static bool Reselect(MyGuiControlTable table, string key)
    {
        if (key != null)
            for (int i = 0; i < table.RowsCount; i++)
                if (string.Equals(table.GetRow(i).UserData as string, key, StringComparison.Ordinal))
                {
                    table.SelectedRowIndex = i;
                    return true;
                }
        table.SelectedRowIndex = null;
        return false;
    }

    private static readonly MethodInfo TextScaleSetter = AccessTools.PropertySetter(typeof(MyGuiControlTable), "TextScale");
    private static bool _textScaleFailed;

    /// <summary>Draws <paramref name="table"/>'s header and rows at <paramref name="scale"/> instead of
    /// SE's 0.8. The setter is private, so it is reached by reflection; where it cannot be, the table
    /// keeps the default and the failure is logged once. SE resets the scale only when the table's
    /// visual style is set, which happens in its constructor, so call this after construction.</summary>
    internal static void SetTextScale(MyGuiControlTable table, float scale)
    {
        if (table == null || _textScaleFailed) return;
        try
        {
            if (TextScaleSetter == null) throw new MissingMethodException("MyGuiControlTable.TextScale setter");
            TextScaleSetter.Invoke(table, new object[] { scale });
        }
        catch (Exception ex)
        {
            _textScaleFailed = true;
            Plugin.Log("table text scale unavailable, using the default: " + ex.Message);
        }
    }
}
