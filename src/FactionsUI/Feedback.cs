using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FactionsUI;

// SE-free on purpose: the test project compiles this file directly (tests/Factions.Core.Tests), so
// the rules that decide what a window's status line says can be checked without a game. The half
// that touches SE controls is StatusWriter.

/// <summary>
/// What one window's status label says this frame. FAC-571.
///
/// <para><b>The failure this replaces.</b> Several windows wrote a refusal or a validation message
/// into their status label and then, on the very next frame, overwrote it with their idle line
/// ("updated 3s ago"), because the per-frame refresh did not know a message was standing. The player
/// pressed a button and saw nothing. Every source of text now goes through one rule:</para>
///
/// <list type="number">
/// <item>the newest <i>fresh</i> message wins, whether the window raised it itself (a
/// <see cref="Flash"/>, such as "type a target first") or the server sent it (a command reply);</item>
/// <item>otherwise the reason the window cannot work, when there is one ("not in a faction");</item>
/// <item>otherwise the idle line.</item>
/// </list>
/// </summary>
internal sealed class StatusLine
{
    /// <summary>How long a message the window raised itself stays up. Shorter than a server reply's
    /// 12 s: it answers a click the player has just made, and is read at once or not at all.</summary>
    internal const double FlashSeconds = 8.0;

    private string _flash;
    private DateTime _flashUtc;
    private double _flashSeconds;

    /// <summary>Shows <paramref name="text"/> for <see cref="FlashSeconds"/>, ahead of anything
    /// older.</summary>
    internal void Flash(string text, DateTime nowUtc)
    {
        Flash(text, nowUtc, FlashSeconds);
    }

    internal void Flash(string text, DateTime nowUtc, double seconds)
    {
        _flash = text;
        _flashUtc = nowUtc;
        _flashSeconds = seconds;
    }

    internal void ClearFlash()
    {
        _flash = null;
    }

    /// <summary>Applied to a server reply before it is shown: the plugin sets it to
    /// <c>PlaceNames.InText</c>, so a node id this client can name is named. A hook rather than a
    /// call because this file is linked into the SE-free unit tests.</summary>
    internal static Func<string, string> NameReplies;

    /// <summary>The text for this frame. <paramref name="reply"/> is the server's last answer and
    /// <paramref name="replyUtc"/> when it arrived; <paramref name="blocked"/> is why the window
    /// cannot work, or null; <paramref name="idle"/> is what it says when nothing else applies.</summary>
    internal string Pick(DateTime nowUtc, string reply, DateTime replyUtc, double replySeconds,
                         string blocked, string idle)
    {
        bool flash = StatusText.Fresh(_flash, _flashUtc, _flashSeconds, nowUtc);
        bool fresh = StatusText.Fresh(reply, replyUtc, replySeconds, nowUtc);
        if (flash && (!fresh || _flashUtc >= replyUtc)) return _flash;
        if (fresh) return NameReplies != null ? NameReplies(reply) : reply;
        if (!string.IsNullOrEmpty(blocked)) return blocked;
        return idle ?? "";
    }
}

/// <summary>Text shaping for a one-line status label whose message may be several lines long.</summary>
internal static class StatusText
{
    /// <summary>Appended to the label when part of the message is only in its tooltip.</summary>
    internal const string MoreMarker = "  (more: hover)";

    /// <summary>Where a tooltip line is broken. SE tooltips never wrap on their own
    /// (<c>MyToolTips.RecalculateSize</c> measures each text as one line), so a long chat reply would
    /// otherwise run off the screen.</summary>
    internal const int TooltipColumns = 90;

    /// <summary>What a status label shows while a window waits for its first snapshot.</summary>
    internal const string Waiting = "Waiting for the server...";

    /// <summary>The label's text for a frame: <see cref="Waiting"/> until <paramref name="answered"/>, then
    /// empty in place of <see cref="Waiting"/>, and anything else left as it is.</summary>
    internal static string AfterWait(string shown, bool answered)
    {
        if (!answered) return Waiting;
        return string.Equals(shown, Waiting, StringComparison.Ordinal) ? "" : shown ?? "";
    }

    internal static bool Fresh(string text, DateTime utc, double seconds, DateTime nowUtc)
    {
        return !string.IsNullOrEmpty(text) && (nowUtc - utc).TotalSeconds < seconds;
    }

    /// <summary>The first non-blank line of <paramref name="text"/>, trimmed;
    /// <paramref name="more"/> says whether any other non-blank line follows it.</summary>
    internal static string FirstLine(string text, out bool more)
    {
        more = false;
        if (string.IsNullOrEmpty(text)) return "";
        string[] lines = text.Replace("\r", "").Split('\n');
        string first = null;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (first == null) first = line;
            else { more = true; break; }
        }
        return first ?? "";
    }

    /// <summary><paramref name="line"/> cut to <paramref name="length"/> characters with "..." at
    /// the cut, at a word boundary when one is near.</summary>
    internal static string Clip(string line, int length)
    {
        if (line == null) return "";
        if (length < 4) length = 4;
        if (line.Length <= length) return line;
        int cut = length - 3;
        int space = line.LastIndexOf(' ', cut);
        if (space > cut / 2) cut = space;
        return line.Substring(0, cut).TrimEnd() + "...";
    }

    /// <summary>Word-wraps every line of <paramref name="text"/> at <paramref name="columns"/>,
    /// keeping the line breaks it already has. A word longer than a line is left whole.</summary>
    internal static string Wrap(string text, int columns)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder();
        string[] lines = text.Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) sb.Append('\n');
            string line = lines[i].TrimEnd();
            int start = 0;
            while (line.Length - start > columns)
            {
                int cut = line.LastIndexOf(' ', start + columns, columns);
                if (cut <= start) cut = line.IndexOf(' ', start + columns);
                if (cut < 0) break;
                sb.Append(line, start, cut - start).Append('\n');
                start = cut + 1;
            }
            sb.Append(line, start, line.Length - start);
        }
        return sb.ToString();
    }

    /// <summary>The label's tooltip: the whole message when the label could not show all of it, and
    /// the reply history when there is one. Null when there is nothing the label does not already
    /// say.</summary>
    internal static string Tooltip(string message, bool cut, string history)
    {
        bool hasHistory = !string.IsNullOrEmpty(history);
        if (!cut && !hasHistory) return null;
        var sb = new StringBuilder();
        if (cut && !string.IsNullOrEmpty(message)) sb.Append(Wrap(message.Trim(), TooltipColumns));
        if (hasHistory)
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append(history);
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    /// <summary>The reason a server feature is missing: an unlinked client and a server that
    /// withholds the feature are different answers, and only one of them waits.</summary>
    internal static string NotOffered(bool linked, string what)
    {
        return linked
            ? "This server does not offer " + what + " to the client."
            : "Not linked to a Factions server.";
    }
}

/// <summary>
/// The server's replies to one window family, newest last, so a refusal that has left the status
/// line can still be read. FAC-571 (audit STN-24): replies used to live for 12 s in a single-line
/// label, and a multi-line reply (the budget readbacks) was flattened into it.
/// </summary>
internal sealed class ReplyLog
{
    internal const int Capacity = 8;

    private readonly List<KeyValuePair<DateTime, string>> _entries = new List<KeyValuePair<DateTime, string>>();

    /// <summary>Bumped on every change, so a writer can tell whether its tooltip is stale without
    /// rebuilding it.</summary>
    internal int Version { get; private set; }

    internal int Count { get { return _entries.Count; } }

    internal void Add(string text, DateTime utc)
    {
        if (string.IsNullOrEmpty(text) || text.Trim().Length == 0) return;
        _entries.Add(new KeyValuePair<DateTime, string>(utc, text.Trim()));
        if (_entries.Count > Capacity) _entries.RemoveAt(0);
        Version++;
    }

    internal void Clear()
    {
        if (_entries.Count == 0) return;
        _entries.Clear();
        Version++;
    }

    /// <summary>Every kept reply, newest first, each stamped with the client's local clock time and
    /// wrapped for a tooltip; continuation lines are indented under the stamp. Empty when there is
    /// nothing to show.</summary>
    internal string Describe()
    {
        if (_entries.Count == 0) return "";
        var sb = new StringBuilder("Replies from the server, newest first:");
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            string stamp = _entries[i].Key.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            string[] lines = StatusText.Wrap(_entries[i].Value, StatusText.TooltipColumns - 10).Split('\n');
            bool first = true;
            for (int j = 0; j < lines.Length; j++)
            {
                if (lines[j].Trim().Length == 0) continue;
                sb.Append('\n').Append(first ? stamp + "  " : "          ").Append(lines[j].Trim());
                first = false;
            }
        }
        return sb.ToString();
    }
}

/// <summary>
/// Requests sent and not yet answered, by kind. FAC-571 (audit SVC-17): Refuel, Rearm, Scan, Send and
/// Pull answer with a dialog when the reply arrives, and a reply lost on the way meant nothing ever
/// appeared. This lets the caller say so once the wait is clearly too long.
/// </summary>
internal sealed class PendingReplies
{
    /// <summary>How long a request may go unanswered before the player is told. Matches the store and
    /// transfer backstops (15 s).</summary>
    internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, DateTime> _sent = new Dictionary<string, DateTime>(StringComparer.Ordinal);

    internal bool Any { get { return _sent.Count > 0; } }

    internal void Begin(string kind, DateTime nowUtc)
    {
        if (!string.IsNullOrEmpty(kind)) _sent[kind] = nowUtc;
    }

    internal void End(string kind)
    {
        if (!string.IsNullOrEmpty(kind)) _sent.Remove(kind);
    }

    internal bool IsPending(string kind)
    {
        return !string.IsNullOrEmpty(kind) && _sent.ContainsKey(kind);
    }

    /// <summary>The kinds that have waited at least <paramref name="timeout"/>, removed from the set
    /// so each is reported once. Null when none has.</summary>
    internal List<string> TakeExpired(DateTime nowUtc, TimeSpan timeout)
    {
        List<string> expired = null;
        foreach (KeyValuePair<string, DateTime> entry in _sent)
        {
            if (nowUtc - entry.Value < timeout) continue;
            if (expired == null) expired = new List<string>();
            expired.Add(entry.Key);
        }
        if (expired != null)
            for (int i = 0; i < expired.Count; i++) _sent.Remove(expired[i]);
        return expired;
    }

    /// <summary>What the player is told when <paramref name="what"/> went unanswered.</summary>
    internal static string NoAnswer(string what)
    {
        return "The station did not answer your " + what + " within "
               + (int)Timeout.TotalSeconds + " seconds. The request may not have reached the server. "
               + "Check the ship and your balance before trying again.";
    }
}

/// <summary>The words for a multi-chunk trade or transfer that stopped part-way. FAC-571.</summary>
internal static class PartialText
{
    /// <summary>A "Ship inventory" store trade that failed after some chunks had traded (audit
    /// STO-5). Vanilla's own error box reports only the failure and drops the count, so this is the
    /// one place the player learns that goods and money did move.</summary>
    internal static string ShipTrade(bool selling, int moved, int requested, string reason)
    {
        string verb = selling ? "Sold " : "Bought ";
        var sb = new StringBuilder(verb).Append(moved).Append(" of ").Append(requested).Append('.');
        if (!string.IsNullOrEmpty(reason))
            sb.Append(" The rest was refused: ").Append(reason.Trim());
        return sb.ToString();
    }

    /// <summary>A "Ship inventory" store trade whose next chunk got no reply (audit STO-6). Vanilla's
    /// timeout text is "the store list was not up to date", which says nothing about a reply that
    /// never came, nor about the chunks that did trade before it.</summary>
    internal static string ShipTradeTimeout(bool selling, int moved, int requested, int seconds)
    {
        string done = selling ? "sold" : "bought";
        return "The store did not answer for " + seconds + " seconds, so the trade was stopped after "
               + moved + " of " + requested + " " + done + ". The store list has been reloaded; "
               + "check your cargo and balance before trying again.";
    }

    /// <summary>A station-stock transfer's summary line (audit STO-14). <paramref name="lastReason"/>
    /// is the server's own words on the last leg that came up short ("the inventory filled up"), kept
    /// because it is the only reason a shortfall ever has.</summary>
    internal static string Transfer(bool deposit, long moved, long asked, string key, string lastReason,
                                    string itemName = null)
    {
        // The item by name, never its inventory key: the client passes SE's own name, and
        // UiText's spelling of the key stands in where it has none.
        string name = string.IsNullOrEmpty(itemName) ? Factions.Wire.UiText.Item(key) : itemName;
        string verb = deposit ? "Deposited " : "Withdrew ";
        string head = verb + Factions.Wire.UiText.Number(moved) + " of " + Factions.Wire.UiText.Number(asked) + " " + name;
        if (moved >= asked) return head + ".";
        string reason = ShortfallReason(lastReason);
        if (string.IsNullOrEmpty(reason))
            reason = deposit ? "that was all the source inventories held" : "there was no more room";
        return head + "; " + reason + ".";
    }

    /// <summary>The server's leg reply without the running count, which the summary already gives:
    /// "Moved 40 of 100; the inventory filled up." becomes "the inventory filled up". A reply that is
    /// only a count ("Moved 40 SteelPlate.") has no reason in it and gives null.</summary>
    internal static string ShortfallReason(string legReply)
    {
        if (string.IsNullOrEmpty(legReply)) return null;
        string text = legReply.Trim();
        int semi = text.IndexOf(';');
        if (semi >= 0) text = text.Substring(semi + 1).Trim();
        else if (text.StartsWith("Moved ", StringComparison.Ordinal)
                 || text.StartsWith("Stored ", StringComparison.Ordinal)) return null;
        text = text.TrimEnd('.', ' ');
        if (text.Length == 0) return null;
        return char.ToLowerInvariant(text[0]) + text.Substring(1);
    }
}
