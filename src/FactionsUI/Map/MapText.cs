using System;
using System.Globalization;
using Factions.Wire;

namespace FactionsUI.Map;

/// <summary>
/// The map's words: the status line, the controls hint, and the panel lines that do not need the
/// game to compute. SE-free, so the test project compiles it by source include and the strings a
/// player reads on the map are under test rather than only in game.
///
/// <para>ASCII only. SE's fonts drop a glyph they do not have, so a dash or a bullet would silently
/// vanish from the line it was meant to separate.</para>
/// </summary>
internal static class MapText
{
    /// <summary>The controls, three short lines at the bottom right. The map has no other place
    /// that says how to drive it (FAC-570, MAP-2).</summary>
    internal static readonly string[] ControlsHint =
    {
        "North is up   Left-drag: orbit   Right-drag: pan   Wheel: zoom",
        "Click: select   Double-click: go to   Enter: open node",
        "H: you   F: fit all   N: nearest station   J: next fight   L: legend   M or Esc: close",
    };

    /// <summary>The status line. Counts only what is drawn, so the number agrees with the screen
    /// (MAP-11): hidden empty nodes are named as hidden, and player grids are counted apart from
    /// the sim's fleets.</summary>
    internal static string StatusLine(bool available, bool awaitingWorld, int shownPlaces, int hiddenEmpty,
                                      int fleets, int grids, double viewDistanceM)
    {
        if (!available) return "No map uplink to this server";
        if (awaitingWorld) return "Waiting for the world...";
        string line = shownPlaces + (shownPlaces == 1 ? " place, " : " places, ")
                      + fleets + (fleets == 1 ? " fleet, " : " fleets, ")
                      + grids + (grids == 1 ? " ship" : " ships");
        if (hiddenEmpty > 0) line += "  (+" + hiddenEmpty + " empty hidden)";
        return line + "   |   view " + FormatDistance(viewDistanceM);
    }

    /// <summary>The second status line, or null for none: a near-empty map explained (MAP-7), then
    /// the fights the player may not be looking at (MAP-15).</summary>
    internal static string NoticeLine(bool available, bool awaitingWorld, int knownPlaces, int fights)
    {
        if (!available || awaitingWorld) return null;
        if (knownPlaces == 0)
            return "Nothing found yet. The map shows only what your sensors, and your faction's, have "
                   + "found: fly near a station to add it.";
        if (fights > 0)
            return "! " + fights + (fights == 1 ? " fight" : " fights") + " on the map: press J to go to "
                   + (fights == 1 ? "it" : "the next");
        return null;
    }

    /// <summary>"Owner: TAG  (relation)", or "Owner: unclaimed" for a node nobody holds (MAP-22: it
    /// read "Owner: unclaimed  (unclaimed)").</summary>
    internal static string OwnerLine(string ownerTag, byte relation)
    {
        if (string.IsNullOrEmpty(ownerTag)) return "Owner: unclaimed";
        return "Owner: " + ownerTag + "  (" + RelationName(relation) + ")";
    }

    /// <summary>The line a remembered node adds under its owner (MAP-8): the faded marker in words.
    /// The owner printed above it is what the viewer last saw, not necessarily what is true.</summary>
    internal const string RememberedLine = "Remembered, not in sensor range: owner may have changed";

    /// <summary>The defence line, or null for none. A station whose defence was never read says so
    /// (MAP-23): zero pips on the marker means either "undefended" or "not scanned", and only this
    /// line tells the two apart.</summary>
    internal static string DefenceLine(byte band, bool hasStation)
    {
        return DefenceLine(band, hasStation, 0);
    }

    /// <summary>The defence line with how old the reading is ("Defence: light (1/3), 3 h ago"), so a
    /// remembered band is not read as today's.</summary>
    internal static string DefenceLine(byte band, bool hasStation, int ageSeconds)
    {
        string defence = NodeLabels.Defence(band, ageSeconds);
        if (defence != null) return "Defence: " + defence;
        return hasStation ? "Defence: not scanned yet (fly closer)" : null;
    }

    /// <summary>A sim fleet's first line (MAP-9): its mission word, which the marker's silhouette
    /// only hints at, and its hull count. "Unidentified contact" below Class tier.</summary>
    internal static string FleetHeadline(bool classed, byte kind, int convoySize)
    {
        if (!classed) return "Unidentified contact";
        return FleetIcons.Label(kind) + "  x" + Math.Max(1, convoySize);
    }

    /// <summary>Where a fleet is going, by the name of the node at the end of its leg, or null when
    /// that is not a node this map knows.</summary>
    internal static string DestinationLine(string destinationName, bool engaging, bool holding)
    {
        if (string.IsNullOrEmpty(destinationName)) return null;
        if (engaging) return "Fighting at: " + destinationName;
        if (holding) return "Holding at: " + destinationName;
        return "Heading to: " + destinationName;
    }

    /// <summary>The "Open node" button's caption. A node with no station opens the same window,
    /// which is where a claimed field is founded; "node" fits both, so the caption is one word for
    /// one window (MAP-20, FAC-572).</summary>
    internal static string OpenButtonText(bool hasStation)
    {
        return "Open node";
    }

    internal static string RelationName(byte relation)
    {
        switch (relation)
        {
            case (byte)WireRelation.Own: return "own";
            case (byte)WireRelation.Neutral: return "neutral";
            case (byte)WireRelation.Enemy: return "hostile";
            case (byte)WireRelation.Friendly: return "friendly";
            default: return "unclaimed";
        }
    }

    internal static string FormatDistance(double metres)
    {
        return Factions.Wire.UiText.Distance(metres);
    }
}
