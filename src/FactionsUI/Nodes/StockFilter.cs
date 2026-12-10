using System;

namespace FactionsUI.Nodes;

/// <summary>
/// The node window's Stock filter: which rows a typed text keeps, and the line under the table that
/// says how many it kept. SE-free, so the rule is tested without a client.
/// </summary>
internal static class StockFilter
{
    internal const int MaxLength = 40;

    /// <summary>The filter as matched: trimmed, empty for null.</summary>
    internal static string Normal(string filter)
    {
        return filter == null ? "" : filter.Trim();
    }

    /// <summary>True when a row passes: a blank filter keeps every row, otherwise the text must occur in
    /// the item's display name or its inventory key, ignoring case. The key lets "ingot" or "ore" narrow
    /// the list to a kind.</summary>
    internal static bool Keeps(string filter, string name, string key)
    {
        string f = Normal(filter);
        if (f.Length == 0) return true;
        return Contains(name, f) || Contains(key, f);
    }

    /// <summary>The note under the table while a filter is set; null when none is, so the usual note
    /// shows. A filter that hides every row says so, so the table does not read as an empty station.</summary>
    internal static string Note(string filter, int shown, int total)
    {
        string f = Normal(filter);
        if (f.Length == 0) return null;
        if (shown == 0)
            return "No item here matches \"" + f + "\". Clear the filter to see all " + total + ".";
        return shown + " of " + total + " items match \"" + f + "\". Click a header to sort.";
    }

    private static bool Contains(string field, string filter)
    {
        return !string.IsNullOrEmpty(field) && field.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
