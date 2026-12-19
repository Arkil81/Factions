using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Wire;

namespace FactionsUI.Fleet;

// SE-free on purpose, with RosterText: the words about replacing a roster's design.

/// <summary>
/// What the Fleet window and the Replace design window say about replacing one design in a roster with
/// another (docs/roster-design-swap.md; docs/fleet-window-design.md, section 6): the price, the
/// questions asked before it starts and before it is stopped, and how far it has got.
///
/// <para>A player reads <i>replace</i> and <i>refit</i>, never <i>swap</i>. <c>design</c> names a design
/// id and <c>item</c> an inventory key.</para>
/// </summary>
internal static class SwapText
{
    internal const string HoldPaused = "paused";
    internal const string HoldShipsBusy = "ships_busy";

    private const int ItemsShown = 6;
    private const int ShortagesShown = 3;

    private static string N(long value)
    {
        return UiText.Number(value);
    }

    private static string Ships(long n)
    {
        return N(n) + (n == 1 ? " ship" : " ships");
    }

    // ---- Reading a roster ---------------------------------------------------------------------

    /// <summary>The replacement of <paramref name="from"/> running in a roster, or null.</summary>
    internal static WireRosterSwap? Of(WireRoster r, string from)
    {
        foreach (WireRosterSwap x in r.Swaps ?? new WireRosterSwap[0])
            if (string.Equals(x.From, from, StringComparison.OrdinalIgnoreCase)) return x;
        return null;
    }

    internal static WireRosterSlot? Slot(WireRoster r, string prefabId)
    {
        foreach (WireRosterSlot s in r.Slots ?? new WireRosterSlot[0])
            if (string.Equals(s.PrefabId, prefabId, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }

    /// <summary>True when the last ship is done rather than the replacement stopped: the roster no
    /// longer names the old design, and names the new one at least as often per squadron as the old
    /// slot and its own did.</summary>
    internal static bool Finished(WireRoster r, WireRosterSwap last, int perSquadron)
    {
        WireRosterSlot? now = Slot(r, last.To);
        return !Slot(r, last.From).HasValue && now.HasValue && now.Value.Count >= perSquadron;
    }

    internal static bool Paused(WireRosterSwap x)
    {
        return x.Cap <= 0;
    }

    /// <summary>Something the player can act on keeps ships out of the yard: not a pause, and not only
    /// that the remaining ships are out.</summary>
    internal static bool HeldUp(WireRosterSwap x)
    {
        return !string.IsNullOrEmpty(x.HoldText) && x.HoldCode != HoldPaused && x.HoldCode != HoldShipsBusy;
    }

    /// <summary>The server's reason with the two designs and any station named as the window names
    /// them.</summary>
    internal static string Reason(string holdText, string from, string to, Func<string, string> design)
    {
        string text = holdText ?? "";
        // The longer id first: one design's id is often the start of the other's.
        bool fromFirst = (from ?? "").Length >= (to ?? "").Length;
        foreach (string id in fromFirst ? new[] { from, to } : new[] { to, from })
        {
            if (string.IsNullOrEmpty(id)) continue;
            string name = design(id);
            if (!string.Equals(name, id, StringComparison.Ordinal)) text = text.Replace(id, name);
        }
        return StatusLine.NameReplies != null ? StatusLine.NameReplies(text) : text;
    }

    private static string Reason(WireRosterSwap x, Func<string, string> design)
    {
        return Reason(x.HoldText, x.From, x.To, design);
    }

    private static string Progress(WireRosterSwap x)
    {
        return N(x.Converted) + " of " + N(x.Wanted);
    }

    private static int InYardNow(WireRosterSwap x)
    {
        return x.WaitingParts + x.Working;
    }

    private static int ToDo(WireRosterSwap x)
    {
        return x.InTransit + x.Waiting + x.Busy;
    }

    private static bool PartsShort(WireRosterSwap x)
    {
        return !string.IsNullOrEmpty(x.ShortKey) && x.ShortHeld < x.ShortNeeded;
    }

    // ---- In the Fleet window ------------------------------------------------------------------

    /// <summary>The Replacing field of a roster.</summary>
    internal static FieldText Replacing(WireRoster r, Func<string, string> design)
    {
        WireRosterSwap[] swaps = r.Swaps ?? new WireRosterSwap[0];
        if (swaps.Length == 0) return new FieldText("nothing");
        var tip = new StringBuilder();
        var counts = new List<string>();
        bool heldUp = false;
        foreach (WireRosterSwap x in swaps)
        {
            heldUp |= HeldUp(x);
            counts.Add(Progress(x) + (Paused(x) ? " (paused)" : ""));
            if (tip.Length > 0) tip.Append('\n');
            if (swaps.Length > 1) tip.Append(design(x.From)).Append(" with ").Append(design(x.To)).Append(": ");
            tip.Append(N(InYardNow(x))).Append(" in the yard, ").Append(N(ToDo(x))).Append(" still to do, ")
               .Append(Paused(x) ? "paused" : N(x.Cap) + " at a time").Append('.');
            if (HeldUp(x)) tip.Append("\nHeld up: ").Append(Reason(x, design));
        }
        string value = swaps.Length == 1
            ? design(swaps[0].From) + " with " + design(swaps[0].To) + ": " + counts[0]
            : swaps.Length + " designs: " + string.Join(", ", counts.ToArray());
        return new FieldText(value, heldUp ? Tone.Attention : Tone.Plain, tip.ToString());
    }

    /// <summary>The note a replacement needs on its roster, or null when it needs none.</summary>
    internal static string Note(WireRosterSwap x, Func<string, string> item, Func<string, string> design)
    {
        if (HeldUp(x)) return "Replacing " + design(x.From) + " is held up: " + Reason(x, design);
        return PartsShort(x)
            ? "Replacing " + design(x.From) + " waits for " + item(x.ShortKey) + ": " + N(x.ShortNeeded)
              + " more to collect, " + N(x.ShortHeld) + " in stock."
            : null;
    }

    /// <summary>The Notes cell of the old or the new design's row.</summary>
    internal static FieldText DesignNote(RosterFigures.Design d, Func<string, string> design)
    {
        const string more = " Open Replace design... for the detail.";
        if (d.Retiring)
            return new FieldText("Being replaced: " + N(d.Held) + " left", Tone.Muted,
                "Ships of this design are refitted to " + design(d.Swaps[0].To) + "." + more);
        var notes = new List<string>();
        var tips = new List<string>();
        bool heldUp = false;
        foreach (WireRosterSwap x in d.Swaps)
        {
            string progress = "Replacing " + design(x.From) + ": " + Progress(x) + (Paused(x) ? " (paused)" : "");
            heldUp |= HeldUp(x);
            notes.Add(HeldUp(x) ? "Held up: " + Reason(x, design) : progress);
            tips.Add(progress + ", " + N(InYardNow(x)) + " in the yard, "
                     + (Paused(x) ? "none going in." : N(x.Cap) + " at a time.")
                     + (HeldUp(x) ? "\nHeld up: " + Reason(x, design) : ""));
        }
        return new FieldText(string.Join("; ", notes.ToArray()), heldUp ? Tone.Attention : Tone.Plain,
            string.Join("\n", tips.ToArray()) + more);
    }

    /// <summary>A line per replacement for the roster list's Ships tooltip; empty when none runs.</summary>
    internal static string ShipsTip(WireRoster r, Func<string, string> design)
    {
        var sb = new StringBuilder();
        foreach (WireRosterSwap x in r.Swaps ?? new WireRosterSwap[0])
            sb.Append('\n').Append(N(x.Converted)).Append(" of ").Append(N(x.Wanted)).Append(' ').Append(design(x.From))
              .Append(" replaced with ").Append(design(x.To)).Append('.');
        return sb.ToString();
    }

    /// <summary>What removing the roster does to its replacements; empty when none runs.</summary>
    internal static string RemoveLines(WireRoster r, Func<string, string> design)
    {
        var sb = new StringBuilder();
        foreach (WireRosterSwap x in r.Swaps ?? new WireRosterSwap[0])
            sb.Append(" Replacing ").Append(design(x.From)).Append(" ends, and its ships in the yard come out as ")
              .Append(design(x.From)).Append('.');
        return sb.ToString();
    }

    // ---- Choosing -----------------------------------------------------------------------------

    internal static string Intro(long keeps, long holds, string design)
    {
        string head = "This roster keeps " + N(keeps) + " " + design + " and holds " + N(holds) + ". ";
        return holds >= keeps
            ? head + "Pick the design that takes their place."
            : head + "The " + N(keeps - holds) + " it is short of " + (keeps - holds == 1 ? "is" : "are")
              + " built as the replacement.";
    }

    internal static string AlreadyKeeps(int perSquadron, string design)
    {
        return " It already keeps " + N(perSquadron) + " " + design
               + " per squadron; the replaced ships are added to them.";
    }

    /// <summary>The number at once the window starts from: a twentieth of the ships, rounded up.</summary>
    internal static int StartAtOnce(int ships)
    {
        return Math.Max(1, (ships + 19) / 20);
    }

    internal static bool TryParseAtOnce(string text, int most, out int value)
    {
        return int.TryParse((text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value)
               && value >= 1 && value <= Math.Max(1, most);
    }

    internal static string AtOnceRange(int most)
    {
        return most <= 1
            ? "Ships in refit at once takes 1 here: there is one ship to refit at most."
            : "Ships in refit at once takes a whole number from 1 to " + N(most) + ".";
    }

    internal static string OnDuty(int ships, int atOnce)
    {
        if (ships <= 0) return "";
        int stay = Math.Max(0, ships - atOnce);
        return stay == 0 ? "All " + N(ships) + " may be away at once." : N(stay) + " of " + N(ships) + " stay on duty.";
    }

    private static long PerShip(WireRosterSwapLine[] lines)
    {
        long n = 0;
        foreach (WireRosterSwapLine l in lines ?? new WireRosterSwapLine[0]) n += l.PerShip;
        return n;
    }

    private static string Items(WireRosterSwapLine[] lines, Func<string, string> item)
    {
        var parts = new List<string>();
        for (int i = 0; i < lines.Length && i < ItemsShown; i++) parts.Add(N(lines[i].PerShip) + " " + item(lines[i].Key));
        return string.Join(", ", parts.ToArray())
               + (lines.Length > ItemsShown ? " and " + (lines.Length - ItemsShown) + " more" : "");
    }

    /// <summary>What each ship takes and gives back: the two lines both views of the window show.</summary>
    private static void PerShipLines(List<string> lines, WireRosterSwapQuote q, string to, Func<string, string> item,
                                     Func<string, string> design)
    {
        WireRosterSwapLine[] needed = q.Needed ?? new WireRosterSwapLine[0], returned = q.Returned ?? new WireRosterSwapLine[0];
        lines.Add(needed.Length == 0
            ? "Each ship needs no new components."
            : "Each ship needs " + N(PerShip(needed)) + " units: " + Items(needed, item) + ".");
        string from = design(q.From);
        lines.Add(!q.OldHasRecipe
            ? "Nothing is returned: " + from + " has no build recipe, so each ship pays for a whole " + to + "."
            : returned.Length == 0
                ? "Nothing is returned: " + to + " uses everything " + from + " is made of."
                : "Each ship returns " + N(PerShip(returned)) + " units: " + Items(returned, item) + ".");
    }

    private static string Totals(WireRosterSwapQuote q)
    {
        return "needs " + N(PerShip(q.Needed) * q.Ships) + " units, returns " + N(PerShip(q.Returned) * q.Ships) + " units.";
    }

    private static string Fitted(WireRosterSwapQuote q, Func<string, string> design)
    {
        return design(string.IsNullOrEmpty(q.ToLatest) ? q.To : q.ToLatest);
    }

    /// <summary>What the change takes, from the server's quote, for a replacement not yet started.</summary>
    internal static List<string> CostLines(WireRosterSwapQuote q, Func<string, string> item, Func<string, string> design)
    {
        var lines = new List<string>();
        string from = design(q.From), to = Fitted(q, design);
        if (q.Ships <= 0)
        {
            lines.Add("This roster holds no " + from + ", so nothing is refitted.");
        }
        else
        {
            if (!string.IsNullOrEmpty(q.HoldText)) lines.Add("Nothing can go in yet: " + Reason(q.HoldText, q.From, q.ToLatest, design));
            PerShipLines(lines, q, to, item, design);
            if (q.Ships > 1) lines.Add("All " + N(q.Ships) + " ships: " + Totals(q));
            string shortage = Shortage(q, item);
            if (shortage != null) lines.Add(shortage);
            if (q.HoursPerShip > 0)
                lines.Add("About " + UiText.Duration((long)Math.Round(q.HoursPerShip * 3600.0))
                          + " in the yard per ship, once its parts are in.");
            string where = Where(q);
            string parked = q.Busy <= 0
                ? q.Ships == 1 ? "It is parked now." : "All " + N(q.Ships) + " are parked now."
                : N(q.Parked) + (q.Parked == 1 ? " is" : " are") + " parked now; " + N(q.Busy)
                  + (q.Busy == 1 ? " is flying or in repair and goes in when it is back." : " are flying or in repair and go in when they are back.");
            lines.Add(where == null ? parked : where + " " + parked);
        }
        if (q.Vacant > 0) lines.Add(EmptyPlaces(q.Vacant, to));
        if (!string.IsNullOrEmpty(q.ToLatest) && !string.Equals(q.ToLatest, q.To, StringComparison.Ordinal))
            lines.Add("The latest version is fitted: " + to + ".");
        return lines;
    }

    /// <summary>What the ships still to refit take, for a running replacement.</summary>
    internal static List<string> RunningCostLines(WireRosterSwapQuote q, Func<string, string> item, Func<string, string> design)
    {
        var lines = new List<string>();
        if (q.Ships <= 0) return lines;
        PerShipLines(lines, q, Fitted(q, design), item, design);
        lines.Add("The " + N(q.Ships) + " still to refit: " + Totals(q));
        return lines;
    }

    private static string EmptyPlaces(int vacant, string to)
    {
        return vacant == 1 ? "1 empty place is filled with a new " + to + "." : N(vacant) + " empty places are filled with new " + to + ".";
    }

    /// <summary>Where the work is done, or null when no yard can do it yet.</summary>
    private static string Where(WireRosterSwapQuote q)
    {
        if (string.IsNullOrEmpty(q.YardNodeId) && string.IsNullOrEmpty(q.YardLabel)) return null;
        string yard = UiText.Place(q.YardLabel, q.YardNodeId);
        return q.Ferried ? "The ships are flown to " + yard + " for the work, and back." : "The work is done at " + yard + ".";
    }

    private static string Shortage(WireRosterSwapQuote q, Func<string, string> item)
    {
        var gaps = new List<KeyValuePair<string, long>>();
        foreach (WireRosterSwapLine l in q.Needed ?? new WireRosterSwapLine[0])
            if (l.Total > l.Held) gaps.Add(new KeyValuePair<string, long>(l.Key, l.Total - l.Held));
        if (gaps.Count == 0) return null;
        gaps.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
        var parts = new List<string>();
        for (int i = 0; i < gaps.Count && i < ShortagesShown; i++) parts.Add(item(gaps[i].Key) + " " + N(gaps[i].Value));
        return (q.Ships == 1 ? "Short: " : "Short for all of them: ") + string.Join(", ", parts.ToArray())
               + (gaps.Count > ShortagesShown ? " and " + (gaps.Count - ShortagesShown) + " more" : "")
               + ". Ships wait in the yard until the parts arrive.";
    }

    // ---- Asking -------------------------------------------------------------------------------

    internal static string StartQuestion(string from, string to, string roster)
    {
        return "Replace " + from + " with " + to + " in " + roster + "?";
    }

    internal static List<string> StartLines(WireRosterSwapQuote q, int atOnce, Func<string, string> design)
    {
        string from = design(q.From), to = Fitted(q, design);
        var lines = new List<string>();
        if (q.Ships > 0)
        {
            if (!string.IsNullOrEmpty(q.HoldText)) lines.Add("Nothing can go in yet: " + Reason(q.HoldText, q.From, q.ToLatest, design));
            lines.Add(Ships(q.Ships) + (q.Ships == 1 ? " is refitted." : " are refitted, at most " + N(Math.Min(atOnce, q.Ships))
                + " away from duty at a time." + (atOnce < q.Ships ? " The others stay on duty." : "")));
            string where = Where(q);
            if (where != null) lines.Add(where);
            long needs = PerShip(q.Needed), returns = PerShip(q.Returned);
            lines.Add(needs == 0
                ? "Needs no new components."
                : "Needs " + N(needs * q.Ships) + " units of components in all, " + N(needs)
                  + " per ship, collected at the shipyard while each ship is in it.");
            lines.Add(returns == 0
                ? "Returns nothing."
                : "Returns " + N(returns * q.Ships) + " units in all, " + N(returns)
                  + " per ship, to the shipyard as each ship comes out.");
        }
        if (q.Vacant > 0) lines.Add(EmptyPlaces(q.Vacant, to));
        if (q.Ships > 0)
            lines.Add("You can stop at any time: ships already refitted stay " + to
                      + ", and ships in the yard come out as " + from + ".");
        return lines;
    }

    internal static string StopQuestion(string from, string to, string roster)
    {
        return "Stop replacing " + from + " with " + to + " in " + roster + "?";
    }

    /// <summary>What stopping leaves behind. <paramref name="per"/> is the old slot's count per squadron and
    /// <paramref name="ownPer"/> the new design's own slot's, 0 when it has none.</summary>
    internal static List<string> StopLines(WireRosterSwap x, int squadrons, int per, int ownPer, Func<string, string> design)
    {
        string from = design(x.From), to = design(x.To);
        var lines = new List<string>();
        if (x.Converted > 0)
            lines.Add("The " + N(x.Converted) + " already refitted " + (x.Converted == 1 ? "stays " : "stay ") + to + ".");
        int inYard = InYardNow(x);
        if (inYard > 0)
            lines.Add("The " + N(inYard) + " in the yard " + (inYard == 1 ? "comes" : "come") + " out now, still " + from
                      + ". The parts " + (inYard == 1 ? "it" : "they")
                      + " collected go back to the station's inventory; the yard time is lost.");
        int kept = squadrons > 0 ? Math.Min(x.Converted / squadrons, per) : 0;
        int left = x.Converted - kept * Math.Max(0, squadrons);
        string each = squadrons > 1 ? " per squadron" : "";
        if (x.Converted == 0)
            lines.Add("The roster then keeps " + N(per) + " " + from + each + ", as before.");
        else
        {
            var keeps = new List<string>();
            if (per - kept > 0) keeps.Add(N(per - kept) + " " + from);
            if (ownPer + kept > 0) keeps.Add(N(ownPer + kept) + " " + to);
            lines.Add("The roster then keeps " + string.Join(" and ", keeps.ToArray()) + each + ".");
        }
        if (left > 0)
            lines.Add(N(left) + " of the refitted ships " + (left == 1 ? "does" : "do") + " not divide among the " + N(squadrons)
                      + " squadrons and " + (left == 1 ? "goes" : "go") + " back to ordinary work; "
                      + (left == 1 ? "its place is" : "their places are") + " filled with " + from + ".");
        if (inYard > 0) lines.Add("To let the ships in the yard finish first, use Pause.");
        return lines;
    }

    // ---- Progress -----------------------------------------------------------------------------

    internal static FieldText Refitted(WireRosterSwap x)
    {
        return new FieldText(Progress(x));
    }

    internal static FieldText InYard(WireRosterSwap x)
    {
        int n = InYardNow(x);
        return new FieldText(n == 0 ? "none" : N(n) + (x.WaitingParts > 0 ? "  (" + N(x.WaitingParts) + " waiting for parts)" : ""));
    }

    internal static FieldText StillToDo(WireRosterSwap x)
    {
        int n = ToDo(x);
        if (n == 0) return new FieldText("none");
        var parts = new List<string>();
        if (x.InTransit > 0) parts.Add(N(x.InTransit) + " being flown to a shipyard");
        if (x.Waiting > 0) parts.Add(N(x.Waiting) + " parked");
        if (x.Busy > 0) parts.Add(N(x.Busy) + " flying or in repair");
        return new FieldText(N(n) + "  -  " + string.Join(", ", parts.ToArray()));
    }

    internal static FieldText Empty(WireRosterSwap x, Func<string, string> design)
    {
        return new FieldText(x.Vacant <= 0 ? "none" : N(x.Vacant) + ", filled with new " + design(x.To));
    }

    internal static FieldText WaitingFor(WireRosterSwap x, Func<string, string> item)
    {
        return string.IsNullOrEmpty(x.ShortKey)
            ? new FieldText("nothing")
            : new FieldText(item(x.ShortKey) + ": " + N(x.ShortNeeded) + " more to collect, " + N(x.ShortHeld) + " in stock",
                PartsShort(x) ? Tone.Attention : Tone.Plain,
                "The component the ships in the yard lack most of. Ships go in and wait for parts, so a shortage does not stop the others.");
    }

    internal static FieldText NextDone(WireRosterSwap x)
    {
        return new FieldText(x.NextDoneMinutes < 0 ? "no ship is being worked on"
            : x.NextDoneMinutes == 0 ? "now"
            : "in about " + UiText.Duration(x.NextDoneMinutes * 60L));
    }

    internal static FieldText HeldUpField(WireRosterSwap x, Func<string, string> design)
    {
        if (Paused(x)) return new FieldText("Paused. Resume lets ships in again.");
        return string.IsNullOrEmpty(x.HoldText)
            ? new FieldText("no")
            : new FieldText(Reason(x, design), HeldUp(x) ? Tone.Attention : Tone.Plain);
    }

    internal static string Running(WireRosterSwap x, Func<string, string> design)
    {
        return "Replacing " + design(x.From) + " with " + design(x.To)
               + (Paused(x) ? ": paused." : ", " + N(x.Cap) + " at a time.");
    }

    // ---- Comparing ----------------------------------------------------------------------------

    /// <summary>The signed difference of a number where more is better.</summary>
    internal static FieldText MoreIsBetter(double now, double then, Func<double, string> write)
    {
        double d = then - now;
        string text = write(Math.Abs(d));
        if (d == 0 || text == write(0)) return new FieldText("0");
        return new FieldText((d > 0 ? "+" : "-") + text, d > 0 ? Tone.Good : Tone.Attention);
    }

    /// <summary>The signed difference of a number that is neither good nor bad.</summary>
    internal static FieldText Signed(long now, long then, Func<long, string> write)
    {
        long d = then - now;
        return new FieldText(d == 0 ? "0" : (d > 0 ? "+" : "-") + write(Math.Abs(d)));
    }

    internal static FieldText Changed(string now, string then)
    {
        return new FieldText(string.Equals(now, then, StringComparison.OrdinalIgnoreCase) ? "same" : now + " to " + then);
    }

    internal static FieldText RoleChange(string[] now, string[] then)
    {
        List<string> gains = Missing(then, now), loses = Missing(now, then);
        if (gains.Count == 0 && loses.Count == 0) return new FieldText("same");
        var parts = new List<string>();
        if (gains.Count > 0) parts.Add("gains " + string.Join(", ", gains.ToArray()));
        if (loses.Count > 0) parts.Add("loses " + string.Join(", ", loses.ToArray()));
        string text = string.Join("; ", parts.ToArray());
        return new FieldText(text, loses.Count > 0 ? Tone.Attention : Tone.Plain, text);
    }

    /// <summary>The roles in <paramref name="a"/> that <paramref name="b"/> lacks, as words.</summary>
    private static List<string> Missing(string[] a, string[] b)
    {
        var missing = new List<string>();
        foreach (string role in a ?? new string[0])
        {
            if (string.IsNullOrEmpty(role)) continue;
            bool found = false;
            foreach (string other in b ?? new string[0]) found |= string.Equals(role, other, StringComparison.OrdinalIgnoreCase);
            if (!found) missing.Add(UiText.Role(role));
        }
        return missing;
    }
}
