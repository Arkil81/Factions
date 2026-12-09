using System;
using System.Collections.Generic;
using Factions.Wire;

namespace FactionsUI.Events;

/// <summary>
/// The client's copy of the news wire, newest first: the desk's broadcasts as the server sent them.
/// SE-free, so how a broadcast is listed and described is tested without a game.
/// </summary>
internal sealed class NewsWorld
{
    public readonly List<NewsRow> Items = new List<NewsRow>();

    public bool HasSnapshot { get; private set; }
    public DateTime LastSnapshotUtc { get; private set; }

    /// <summary>Bumped on every change; the page polls it, as it polls <see cref="EventsWorld.Revision"/>.</summary>
    public int Revision { get; private set; }

    public int Count => Items.Count;

    public void Apply(List<WireNewsItem> items)
    {
        Items.Clear();
        if (items != null)
            for (int i = 0; i < items.Count; i++) Items.Add(new NewsRow(items[i]));
        Items.Sort((a, b) => b.Utc.CompareTo(a.Utc));
        HasSnapshot = true;
        LastSnapshotUtc = DateTime.UtcNow;
        Revision++;
    }

    public void Clear()
    {
        Items.Clear();
        HasSnapshot = false;
        Revision++;
    }

    /// <summary>One broadcast. The headline is the server's text; nothing here words it again.</summary>
    internal sealed class NewsRow
    {
        public readonly long Id;
        public readonly DateTime Utc;
        public readonly byte Archetype;
        public readonly byte Stage;
        public readonly bool Major;
        public readonly bool Claim;
        /// <summary>The speaking faction's tag; empty for the wire.</summary>
        public readonly string SourceTag;
        /// <summary>The outlet's name; empty for the wire.</summary>
        public readonly string SourceName;
        public readonly string Headline;
        public readonly string[] Subjects;

        /// <summary>Stable across snapshots, and never equal to an event row's key.</summary>
        public readonly string Key;

        public NewsRow(WireNewsItem w)
        {
            Id = w.Id;
            Utc = new DateTime(w.UtcTicks, DateTimeKind.Utc);
            Archetype = w.Archetype;
            Stage = w.Stage;
            Major = w.IsMajor;
            Claim = w.IsClaim;
            SourceTag = w.SourceTag ?? "";
            SourceName = w.SourceName ?? "";
            Headline = w.Headline ?? "";
            Subjects = w.SubjectTags ?? new string[0];
            Key = "news:" + w.Id;
        }
    }
}

/// <summary>How a broadcast is shown in the Events tab: its row, its source and its detail.</summary>
internal static class NewsLabels
{
    /// <summary>The source of a broadcast nobody in particular speaks for.</summary>
    public const string WireName = "Wire";

    /// <summary>The mark a major broadcast carries where <c>NEW</c> goes.</summary>
    public const string MajorMark = "NEWS";

    /// <summary>The mark an unread row carries (<see cref="EventsSeen"/>); the event rows use the same.</summary>
    public const string NewMark = "NEW";

    /// <summary>The outlet's name, else the speaking faction's tag, else <see cref="WireName"/>.</summary>
    public static string Source(NewsWorld.NewsRow n)
    {
        if (!string.IsNullOrEmpty(n.SourceName)) return n.SourceName;
        if (!string.IsNullOrEmpty(n.SourceTag)) return n.SourceTag;
        return WireName;
    }

    /// <summary>The row's text: the whole headline, after the marks.</summary>
    public static string RowText(NewsWorld.NewsRow n, bool isNew)
    {
        string text = n.Headline;
        if (n.Major) text = MajorMark + "  " + text;
        if (isNew) text = NewMark + "  " + text;
        return text;
    }

    /// <summary>The one fixed line a claim carries; null for the wire's own report.</summary>
    public static string ClaimLine(NewsWorld.NewsRow n)
    {
        return n.Claim ? "Statement by " + Source(n) + "." : null;
    }

    /// <summary>The detail panel's lines: the headline, the source, the age and, for a claim, whose
    /// statement it is. <paramref name="when"/> is the formatted time and age.</summary>
    public static List<string> DetailLines(NewsWorld.NewsRow n, string when)
    {
        var lines = new List<string> { n.Headline, "", "Source: " + Source(n), "When: " + when };
        string claim = ClaimLine(n);
        if (claim != null)
        {
            lines.Add("");
            lines.Add(claim);
        }
        return lines;
    }
}
