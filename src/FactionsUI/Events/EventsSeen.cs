using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FactionsUI.Events;

/// <summary>
/// Where the Events tab was last read up to, per world and faction, so the next visit can mark what
/// happened since. The server keeps a count-capped ring with relative ages and no unread state; a
/// player back from a night away otherwise cannot tell the raid that happened while they slept from
/// the one they already answered.
///
/// <para>Client-side and SE-free: the store is one line per key, <c>key=utcTicks</c>, and the
/// caller owns the file. Nothing is marked on a key with no record -- a first visit has no "since"
/// to measure from, and marking the whole ring new would teach the player to ignore the mark.</para>
/// </summary>
internal sealed class EventsSeen
{
    private readonly Dictionary<string, long> _seen = new Dictionary<string, long>(StringComparer.Ordinal);

    /// <summary>The key one world and faction is filed under. Separators are stripped from the
    /// parts so a key can never break the line format.</summary>
    internal static string Key(string world, string factionTag)
    {
        return Clean(world) + "|" + Clean(factionTag);
    }

    private static string Clean(string part)
    {
        if (string.IsNullOrEmpty(part)) return "";
        return part.Replace("=", "").Replace("\r", "").Replace("\n", "").Replace("|", "");
    }

    /// <summary>The last read-up-to time for <paramref name="key"/>, or null when it was never read.</summary>
    internal DateTime? SeenUpTo(string key)
    {
        long ticks;
        if (key == null || !_seen.TryGetValue(key, out ticks) || ticks <= 0) return null;
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    /// <summary>Records that <paramref name="key"/> was read up to <paramref name="newestUtc"/>.
    /// Never moves backwards: the ring can lose its newest rows to a resync, and that is not the
    /// player un-reading them. True when the record changed and is worth writing.</summary>
    internal bool MarkRead(string key, DateTime newestUtc)
    {
        if (key == null || newestUtc == DateTime.MinValue) return false;
        long ticks = newestUtc.Ticks;
        long current;
        if (_seen.TryGetValue(key, out current) && current >= ticks) return false;
        _seen[key] = ticks;
        return true;
    }

    /// <summary>An event is new when it is later than the last visit read up to; with no visit on
    /// record, nothing is.</summary>
    internal static bool IsNew(DateTime eventUtc, DateTime? seenUpTo)
    {
        return seenUpTo.HasValue && eventUtc > seenUpTo.Value;
    }

    internal static EventsSeen Parse(string text)
    {
        var store = new EventsSeen();
        if (string.IsNullOrEmpty(text)) return store;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            int eq = line.LastIndexOf('=');
            if (eq <= 0) continue;
            long ticks;
            if (!long.TryParse(line.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks)
                || ticks <= 0) continue;
            store._seen[line.Substring(0, eq)] = ticks;
        }
        return store;
    }

    internal string Serialize()
    {
        var keys = new List<string>(_seen.Keys);
        keys.Sort(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (string key in keys)
            sb.Append(key).Append('=').Append(_seen[key].ToString(CultureInfo.InvariantCulture)).Append('\n');
        return sb.ToString();
    }
}
