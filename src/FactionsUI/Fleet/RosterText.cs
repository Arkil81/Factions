using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Wire;

namespace FactionsUI.Fleet;

// SE-free on purpose, with RosterFigures: the words the Fleet window writes about a roster.

/// <summary>What a value's colour says. <see cref="RosterText"/> cannot name a colour, having no SE
/// types; <see cref="FieldLabel"/> maps it onto <see cref="Palette"/>.</summary>
internal enum Tone
{
    Plain,
    Good,
    Attention,
    Muted,
}

/// <summary>One field's value as the player reads it.</summary>
internal struct FieldText
{
    internal string Value;
    internal Tone Tone;
    internal string Tip;

    internal FieldText(string value, Tone tone = Tone.Plain, string tip = null)
    {
        Value = value;
        Tone = tone;
        Tip = tip;
    }
}

/// <summary>The Fleet window's sentences about one roster: its fields, its notes, and which rosters a
/// filter keeps.</summary>
internal static class RosterText
{
    internal const int PlacesInTip = 8;

    // ---- Naming -------------------------------------------------------------------------------

    internal static string NameOf(WireRoster r)
    {
        return string.IsNullOrEmpty(r.Name) ? "Roster " + r.Id : r.Name;
    }

    /// <summary>The station the roster's task names: its target for the tasks bound there, else its
    /// home. A Keep roster names none: its ships work anywhere.</summary>
    internal static string StationText(WireRoster r, out string stationId)
    {
        RosterTasks.Task task = RosterTasks.For(r.Duty);
        if (RosterTasks.IsKeep(r.Duty)) { stationId = null; return "any"; }
        bool target = task.UsesTarget && !string.IsNullOrEmpty(r.TargetNodeId);
        stationId = target ? r.TargetNodeId : r.HomeNodeId;
        if (string.IsNullOrEmpty(stationId)) return task.Duty == "Raid" ? "any" : "none";
        return UiText.Place(target ? r.TargetLabel : r.HomeLabel, stationId);
    }

    internal static string DesignName(WireRosters s, string prefabId)
    {
        if (s.DesignInfo != null)
            foreach (WireRosterDesign d in s.DesignInfo)
                if (string.Equals(d.PrefabId, prefabId, StringComparison.Ordinal)) return UiText.Design(d.Label, prefabId);
        return UiText.Design(null, prefabId);
    }

    internal static WireRoster? FindRoster(WireRosters s, string id)
    {
        if (s.Rosters != null)
            foreach (WireRoster r in s.Rosters)
                if (string.Equals(r.Id, id, StringComparison.Ordinal)) return r;
        return null;
    }

    private static string N(long value)
    {
        return UiText.Number(value);
    }

    // ---- The list -----------------------------------------------------------------------------

    /// <summary>"4 of 512 rosters  -  311 ships, 71 free for any work", or "2 of 4 rosters shown ..."
    /// while a filter hides some.</summary>
    internal static string Heading(int shown, int rosters, int cap, FleetFigures fleet)
    {
        string head = shown < rosters
            ? N(shown) + " of " + N(rosters) + " rosters shown"
            : N(rosters) + " of " + N(cap) + " rosters";
        return head + "  -  " + N(fleet.Ships) + (fleet.Ships == 1 ? " ship, " : " ships, ")
               + N(fleet.Unassigned) + " free for any work";
    }

    /// <summary>Whether a roster's name, task, station or any design in it contains
    /// <paramref name="filter"/>, case ignored. An empty filter keeps everything.</summary>
    internal static bool Matches(WireRoster r, RosterFigures figures, string filter)
    {
        filter = (filter ?? "").Trim();
        if (filter.Length == 0) return true;
        if (Contains(NameOf(r), filter) || Contains(RosterTasks.For(r.Duty).Label, filter)
            || Contains(StationText(r, out _), filter)) return true;
        if (figures != null)
            foreach (RosterFigures.Design d in figures.Designs)
                if (Contains(UiText.Design(d.Label, d.PrefabId), filter)) return true;
        return false;
    }

    internal static bool Contains(string text, string filter)
    {
        return !string.IsNullOrEmpty(text) && text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // ---- Fields -------------------------------------------------------------------------------

    internal static FieldText Squadrons(RosterFigures f)
    {
        if (f.Keep) return new FieldText(N(f.Squadrons));
        return new FieldText(N(f.CompleteSquadrons) + " of " + N(f.Squadrons) + " complete",
            f.CompleteSquadrons >= f.Squadrons ? Tone.Good : Tone.Attention,
            "A squadron is complete when the roster holds every ship of its make-up. Complete squadrons: "
            + "the lowest, over the designs, of ships held divided by ships per squadron.");
    }

    internal static FieldText Ships(RosterFigures f)
    {
        return new FieldText(N(f.Held) + " of " + N(f.Wanted) + (f.Keep ? " free" : " held"),
            f.Wanted == 0 && f.Short == 0 ? Tone.Plain : f.Short == 0 ? Tone.Good : Tone.Attention,
            f.Keep ? "Ships of these designs in no roster, free for any job." : null);
    }

    /// <summary>"200 parked at home, 12 parked elsewhere, 20 flying, 8 in repair", zero parts left
    /// out; the tooltip names the places the ones elsewhere are at.</summary>
    internal static FieldText Where(RosterFigures f)
    {
        var parts = new List<string>();
        if (f.HasStation)
        {
            if (f.ParkedHome > 0) parts.Add(N(f.ParkedHome) + " parked at home");
            if (f.ParkedElsewhere > 0) parts.Add(N(f.ParkedElsewhere) + " parked elsewhere");
        }
        else if (f.ParkedElsewhere > 0) parts.Add(N(f.ParkedElsewhere) + " parked");
        if (f.Flying > 0) parts.Add(N(f.Flying) + " flying");
        if (f.InRepair > 0) parts.Add(N(f.InRepair) + " in repair");
        if (parts.Count == 0) return new FieldText("none yet");
        return new FieldText(string.Join(", ", parts.ToArray()), Tone.Plain, PlacesTip(f));
    }

    private static string PlacesTip(RosterFigures f)
    {
        if (f.Elsewhere.Count == 0) return null;
        var sb = new StringBuilder(f.HasStation ? "Parked elsewhere:" : "Parked:");
        int shown = Math.Min(f.Elsewhere.Count, PlacesInTip);
        for (int i = 0; i < shown; i++)
            sb.Append('\n').Append(N(f.Elsewhere[i].Value)).Append(" at ").Append(f.Elsewhere[i].Key);
        if (f.Elsewhere.Count > shown)
            sb.Append("\nand ").Append(f.Elsewhere.Count - shown).Append(" more places");
        return sb.ToString();
    }

    internal static FieldText Shortfall(RosterFigures f)
    {
        if (f.Short <= 0) return new FieldText("none");
        string units = f.ShortUnits > 0 ? " (about " + N(f.ShortUnits) + " units to build)" : "";
        return new FieldText(N(f.Short) + units, Tone.Attention, f.Keep
            ? "Your shipyards build the rest."
            : "Ships of these designs in no roster are taken first, then your shipyards build the rest.");
    }

    /// <summary>A sum over the ships, now and at full strength. <paramref name="count"/> writes a
    /// number to fit a column.</summary>
    internal static FieldText Sum(RosterFigures f, double now, double full, string unit, string tip, Func<long, string> count)
    {
        if (f.Designs.Count == 0) return new FieldText("none");
        string missing = f.StatsComplete ? "" : "\nA design the server sent no numbers for is not counted.";
        if (!f.StatsComplete && full <= 0) return new FieldText("not known", Tone.Plain, tip + missing);
        if (full <= 0 && now <= 0) return new FieldText("none", Tone.Plain, tip);
        string Show(double v) { return count((long)Math.Round(v)) + unit; }
        string text = f.Short > 0 || f.Replacing
            ? Show(now) + " now, " + Show(full) + " at full strength"
            : Show(now) + " in all";
        return new FieldText(text, Tone.Plain, tip + missing);
    }

    internal static FieldText Ammunition(WireRoster r)
    {
        if (!r.HasArmament)
            return new FieldText("not counted", Tone.Plain,
                "Counted for a roster with a home station you own and parked ships whose guns load from magazines.");
        bool all = r.Armable >= r.ArmShips;
        string ships = r.ArmShips == 1 ? " parked ship armed" : " parked ships armed";
        return new FieldText(all ? "all " + N(r.ArmShips) + ships : N(r.Armable) + " of " + N(r.ArmShips) + ships,
            all ? Tone.Good : Tone.Attention,
            "How many parked ships the home station can arm from its stock now, each with a full load for one "
            + "fight: what a raid on an unscouted target takes. A scouted target takes less.");
    }

    // ---- Notes --------------------------------------------------------------------------------

    /// <summary>What the player should know about the roster, the most pressing first and the task's
    /// own description last. <paramref name="itemName"/> names an inventory key and
    /// <paramref name="designName"/> a design id.</summary>
    internal static List<string> Notes(WireRoster r, RosterFigures f, Func<string, string> itemName,
                                       Func<string, string> designName)
    {
        var notes = new List<string>();
        if (f.Designs.Count == 0)
        {
            notes.Add("This roster has no designs. Edit... adds them.");
            return notes;
        }
        foreach (WireRosterSwap x in r.Swaps ?? new WireRosterSwap[0])
        {
            string note = SwapText.Note(x, itemName, designName);
            if (note != null) notes.Add(note);
        }
        if (r.HasArmament && r.Armable < r.ArmShips)
        {
            int dry = r.ArmShips - r.Armable;
            string home = UiText.Place(r.HomeLabel, r.HomeNodeId);
            string text = N(dry) + (dry == 1 ? " parked ship" : " parked ships") + " cannot be armed at " + home;
            notes.Add(string.IsNullOrEmpty(r.ArmShortKey)
                ? text + "."
                : text + ": " + itemName(r.ArmShortKey) + " is short, " + N(r.ArmHeld) + " held and "
                  + N(r.ArmNeeded) + " needed. Stock it from the station's Stock tab.");
        }
        if (f.Short > 0)
            notes.Add(f.Keep
                ? N(f.Short) + " short: your shipyards build the rest."
                : N(f.Short) + (f.Short == 1 ? " ship" : " ships")
                  + " short: free ships of these designs are taken first, then your shipyards build the rest.");
        foreach (RosterFigures.Design d in f.Designs)
            if (d.CannotLaunch && d.Swaps.Count == 0)
                notes.Add("None of your shipyards can launch " + UiText.Design(d.Label, d.PrefabId) + ", so it is not built.");
        notes.Add(RosterTasks.For(r.Duty).Description);
        return notes;
    }

    // ---- Design rows --------------------------------------------------------------------------

    /// <summary>"200 held: 180 parked, 12 flying, 8 in repair."</summary>
    internal static string HeldTip(RosterFigures.Design d, bool keep)
    {
        return N(d.Held) + (keep ? " free: " : " held: ") + N(d.Parked) + " parked, " + N(d.Flying) + " flying, "
               + N(d.InRepair) + " in repair.";
    }

    /// <summary>The Notes cell of a design row: how its replacement stands, else the server's warning at
    /// the roster's deposits.</summary>
    internal static FieldText DesignNote(RosterFigures.Design d, Func<string, string> designName)
    {
        if (d.Swaps.Count > 0) return SwapText.DesignNote(d, designName);
        if (string.IsNullOrEmpty(d.FitText)) return new FieldText("");
        string text = "Warning: " + d.FitText;
        return new FieldText(text, Tone.Attention, text + ".");
    }

    /// <summary>How a design suits the deposits in reach of a Mine roster's station.
    /// <paramref name="answered"/> is false while the server has not said; no <paramref name="fit"/> means
    /// the station has no deposit.</summary>
    internal static string MiningFit(string design, bool answered, WireRosterFit? fit)
    {
        if (!answered) return "Checking " + design + " against this station's deposits...";
        if (!fit.HasValue) return "This station has no deposits in reach to mine.";
        WireRosterFit x = fit.Value;
        if (!string.IsNullOrEmpty(x.Fit)) return "Warning: " + design + " " + x.FitText + ".";
        return design + " can fly to all " + x.Deposits + (x.Deposits == 1 ? " deposit" : " deposits")
               + " in reach and lifts home "
               + (x.MedianLoadPercent >= 100 ? "a full hold." : "about " + x.MedianLoadPercent + "% of its hold.");
    }

    // ---- Owned ships --------------------------------------------------------------------------

    /// <summary>Names of the rosters that name a design or are changing to it, in the rosters' own order.</summary>
    internal static List<string> RostersNaming(WireRosters s, string prefabId)
    {
        var names = new List<string>();
        if (string.IsNullOrEmpty(prefabId) || s.Rosters == null) return names;
        foreach (WireRoster r in s.Rosters)
            if (Names(r, prefabId)) names.Add(NameOf(r));
        return names;
    }

    private static bool Names(WireRoster r, string prefabId)
    {
        foreach (WireRosterSlot slot in r.Slots ?? new WireRosterSlot[0])
            if (string.Equals(slot.PrefabId, prefabId, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (WireRosterSwap swap in r.Swaps ?? new WireRosterSwap[0])
            if (string.Equals(swap.To, prefabId, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>"71 designs, 311 ships", then the ships in repair when there are any.</summary>
    internal static string OwnedHeading(int designs, long ships, int inRepair, int waitingForParts)
    {
        string head = N(designs) + (designs == 1 ? " design, " : " designs, ") + N(ships) + (ships == 1 ? " ship" : " ships");
        return inRepair == 0 ? head : head + "  -  " + N(inRepair) + " in repair, " + N(waitingForParts) + " waiting for parts";
    }

    internal static string WaitingHeading(int requests)
    {
        if (requests <= 0) return "No work is waiting for a ship.";
        return N(requests) + (requests == 1 ? " request" : " requests") + " for a ship that no roster answers";
    }

    /// <summary>A tab's caption with its count, or bare while the count is zero or not known.</summary>
    internal static string TabCaption(string name, long count)
    {
        return count > 0 ? name + " (" + count.ToString(CultureInfo.InvariantCulture) + ")" : name;
    }
}
