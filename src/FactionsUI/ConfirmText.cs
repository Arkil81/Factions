using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace FactionsUI;

/// <summary>Who a spend is taken from. The two accounts are separate in SE and a player who does not
/// know which one pays cannot tell whether a short balance is theirs to fix.</summary>
internal enum ConfirmPayer
{
    /// <summary>Nothing is charged in credits.</summary>
    None,
    /// <summary>The player's own SE wallet.</summary>
    Wallet,
    /// <summary>The faction account (K > Factions > your faction), which Factions spends from.</summary>
    Treasury,
}

/// <summary>
/// The words of every confirmation the client asks before it commits something it cannot take back
/// (FAC-573). SE-free, so each sentence can be tested without a game; <see cref="Confirm"/> puts the
/// result in a message box.
///
/// <para><b>One shape for every confirm</b>, copied from Refuel's quote: the question, then what it
/// costs and who pays, then what follows from it, then whether it can be undone. A number the client
/// does not have is left out rather than guessed: a balance of -1 means "not known here", and the
/// line then names the payer without one.</para>
///
/// <para>ASCII only: SE's fonts drop glyphs they lack, and an em dash can render as nothing.</para>
/// </summary>
internal static class ConfirmText
{
    internal const string CannotBeUndone = "This cannot be undone.";

    /// <summary>"50,000 cr". Invariant culture: a localised client would otherwise group with a
    /// character the font may not carry.</summary>
    internal static string Credits(long value)
    {
        return Factions.Wire.UiText.Credits(value);
    }

    /// <summary>"from your wallet" / "from the faction account".</summary>
    internal static string PayerPhrase(ConfirmPayer payer)
    {
        switch (payer)
        {
            case ConfirmPayer.Wallet: return "from your wallet";
            case ConfirmPayer.Treasury: return "from the faction account";
            default: return "";
        }
    }

    /// <summary>The cost line: amount, payer, and the balance when the client has it.
    /// <paramref name="cost"/> below zero means the client does not know the price yet;
    /// <paramref name="balance"/> below zero means it does not know the balance.</summary>
    internal static string CostLine(long cost, ConfirmPayer payer, long balance)
    {
        if (cost < 0) return "Cost: not known yet - the server has not sent it. Wait a moment and try again.";
        if (payer == ConfirmPayer.None || cost == 0) return "Cost: nothing in credits.";

        var sb = new StringBuilder("Cost: ").Append(Credits(cost)).Append(' ').Append(PayerPhrase(payer));
        if (balance >= 0)
        {
            sb.Append(" (").Append(payer == ConfirmPayer.Wallet ? "you have " : "it holds ").Append(Credits(balance));
            if (balance < cost) sb.Append(", ").Append(Credits(cost - balance)).Append(" short - it will be refused");
            sb.Append(')');
        }
        return sb.Append('.').ToString();
    }

    /// <summary>Assembles a confirm body. Starts with a blank line because a message box's caption
    /// sits hard against its first line otherwise. Null or empty parts are skipped, so a caller can
    /// pass a consequence only when it applies.</summary>
    internal static string Body(string question, string costLine, IEnumerable<string> consequences, bool irreversible)
    {
        var sb = new StringBuilder();
        sb.Append('\n').Append(question ?? "");
        if (!string.IsNullOrEmpty(costLine)) sb.Append("\n\n").Append(costLine);
        bool first = true;
        if (consequences != null)
        {
            foreach (string line in consequences)
            {
                if (string.IsNullOrEmpty(line)) continue;
                sb.Append(first ? "\n\n" : "\n").Append(line);
                first = false;
            }
        }
        if (irreversible) sb.Append("\n\n").Append(CannotBeUndone);
        return sb.ToString();
    }

    // ---- Diplomacy (KM-8) ---------------------------------------------------------------------

    internal static string GiftBody(string npcTag, long cost, long treasury, string cooldownLeft)
    {
        return Body(
            "Send " + npcTag + " a gift?",
            CostLine(cost, ConfirmPayer.Treasury, treasury),
            new[]
            {
                "It warms " + npcTag + "'s view of your faction. Your own stance toward them does not change.",
                string.IsNullOrEmpty(cooldownLeft) || cooldownLeft == "now"
                    ? null
                    : "A gift went recently: the next one can go in " + cooldownLeft + ", and this one will be refused until then. Nothing is paid on a refusal.",
                "The credits are spent whether or not their view crosses into a friendlier band.",
            },
            irreversible: true);
    }

    internal static string EmbargoBody(string npcTag)
    {
        return Body(
            "Embargo " + npcTag + "?",
            null,
            new[]
            {
                "Convoy trade between your faction and " + npcTag + " stops both ways.",
                "Your stance does not change and it is not an attack. Lift it here at any time.",
            },
            irreversible: false);
    }

    // ---- Fleet doctrine (PRD-4, PRD-7) --------------------------------------------------------

    /// <summary>The dialog's own warning while the doctrine is empty, and the first paragraph of the
    /// confirm that follows a Create.</summary>
    internal const string FirstLineWarning =
        "Your first line switches off automatic building: from then on your doctrine is the only thing "
        + "that builds fleet ships, and every role with no line (traders, miners, escorts) stops being "
        + "replaced. Store lines are separate.";

    internal static string FirstLineBody(string prefabId, int target)
    {
        return Body(
            "Add your first doctrine line: keep " + target + " x " + Name(prefabId) + "?",
            null,
            new[] { FirstLineWarning, "Removing your last line hands the choice of designs back to Factions." },
            irreversible: false);
    }

    internal static string RemoveLineBody(string prefabId, int building, long have, bool lastLine)
    {
        return Body(
            "Remove the doctrine line for " + Name(prefabId) + "?",
            null,
            new[]
            {
                "Factions stops replacing " + Name(prefabId) + " for this line.",
                (building > 0 ? building + " build(s) already queued for it carry on" : "Nothing is queued for it")
                + (have > 0 ? ", and the " + have + " you have stay yours." : "."),
                lastLine
                    ? "This is your last line: Factions goes back to choosing your fleet's designs itself."
                    : null,
                "To keep the line but stop it for now, use Pause instead.",
            },
            irreversible: false);
    }

    // ---- Standing orders (PRD-7) --------------------------------------------------------------

    internal static string RemoveOrderBody(string orderId, string what, string where)
    {
        return Body(
            "Remove order " + orderId + " (" + what + (string.IsNullOrEmpty(where) ? "" : " at " + where) + ")?",
            null,
            new[]
            {
                "Its settings are deleted: there is no edit, so getting it back means adding a new order.",
                "What it already delivered stays where it is. Pause keeps the order without running it.",
            },
            irreversible: true);
    }

    // ---- Shipyard (PRD-6, PRD-7) --------------------------------------------------------------

    internal static string QueueBody(string prefabId, string stationLabel, long bomUnits, bool canFly)
    {
        return Body(
            "Queue one " + Name(prefabId) + " at " + stationLabel + "?",
            null,
            new[]
            {
                "It uses " + bomUnits.ToString("N0", CultureInfo.InvariantCulture)
                + " units of components from your faction's stock, collected while it builds. No credits are charged.",
                canFly ? null : "This design cannot fly out of this shipyard: it would be built and stranded here.",
                "Built once: nothing rebuilds it if it is lost. Cancel build in the Shipyard window returns what it collected.",
            },
            irreversible: false);
    }

    internal static string CancelBuildBody(string buildId, string prefabId, long collected, long bomTotal)
    {
        string hull = string.IsNullOrEmpty(prefabId) ? "free build" : Name(prefabId);
        return Body(
            "Cancel build " + buildId + " (" + hull + ")?",
            null,
            new[]
            {
                collected > 0
                    ? "The " + collected.ToString("N0", CultureInfo.InvariantCulture) + " of "
                      + bomTotal.ToString("N0", CultureInfo.InvariantCulture)
                      + " component units it collected go back to this station's inventory."
                    : "It has collected nothing yet, so nothing comes back.",
                "Its place in the queue is lost; queueing it again starts from nothing.",
            },
            irreversible: true);
    }

    /// <summary>The Slot cell of a working build that has stopped absorbing: the word and how long,
    /// so the cause does not need a click-through (PRD-10).</summary>
    internal static string StalledCell(double stalledSeconds)
    {
        return "stalled " + Duration(stalledSeconds);
    }

    /// <summary>What happens to a stalled build. The server abandons one that absorbs nothing for its
    /// configured no-progress limit; the limit itself is not on the wire, so the sentence states the
    /// rule without the number (PRD-5).</summary>
    internal static string StallConsequence(double stalledSeconds)
    {
        if (stalledSeconds <= 0)
            return "A build that takes in nothing for too long is abandoned, and what it collected goes back to this station.";
        return "Nothing has landed in it for " + Duration(stalledSeconds) + ". If nothing lands for long enough "
               + "it is abandoned, and what it collected goes back to this station.";
    }

    /// <summary>The line a build that left the queue leaves behind, so the row does not just vanish.
    /// The client cannot tell an abandonment from a cancel by someone else, so it says only what it
    /// saw.</summary>
    internal static string LeftQueueLine(string buildId, string prefabId, long collected, long bomTotal, bool cancelledHere)
    {
        string hull = string.IsNullOrEmpty(prefabId) ? "free build" : Name(prefabId);
        string head = "Last change: " + buildId + " (" + hull + ") ";
        if (cancelledHere) return head + "was cancelled; its components went back to this station.";
        if (bomTotal > 0 && collected >= bomTotal) return head + "finished.";
        return head + "left the queue unfinished - abandoned after stalling, or cancelled. What it collected went back to this station.";
    }

    // ---- Campaigns (MAP-5, MAP-6) -------------------------------------------------------------

    internal static string CampaignKindName(byte kind)
    {
        switch (kind)
        {
            case 0: return "raid";
            case 1: return "conquest";
            case 2: return "defence";
            default: return "campaign";
        }
    }

    internal static string StrikeBody(bool conquest, string targetName, string owner, long costPerStrike, bool costKnown)
    {
        string what = conquest ? "Conquer" : "Raid";
        return Body(
            what + " " + targetName + ", held by " + owner + "?",
            costKnown
                ? "Cost: " + Credits(costPerStrike) + " " + PayerPhrase(ConfirmPayer.Treasury) + " per strike, each time one is sent. Nothing is paid now."
                : CostLine(-1, ConfirmPayer.Treasury, -1),
            new[]
            {
                "Your faction's combat ships are sent against it whenever it can field them and the account covers a strike"
                + (conquest ? "; a Conquer fleet follows once its hold is low enough." : "."),
                "This is an act of war against its owner.",
                "It stands until it expires (the Campaigns window shows when) or you cancel it.",
            },
            irreversible: false);
    }

    internal static string DefendBody(string targetName)
    {
        return Body(
            "Defend " + targetName + "?",
            "Cost: the faction's patrol cost per circuit, " + PayerPhrase(ConfirmPayer.Treasury) + ". The amount is not sent to this window.",
            new[]
            {
                "Your faction keeps a patrol circuit over this station and your stations near it, flown from wherever it has combat ships.",
                "A patrol that finds a station under threat stays to defend it.",
                "It stands until it expires (the Campaigns window shows when) or you cancel it.",
            },
            irreversible: false);
    }

    internal static string CancelCampaignBody(byte kind, string targetName)
    {
        string kindName = CampaignKindName(kind);
        return Body(
            "Cancel the " + kindName + (string.IsNullOrEmpty(targetName) ? "" : " on " + targetName) + "?",
            null,
            new[]
            {
                kind == 2
                    ? "No more patrol circuits are flown for it."
                    : "No more strikes are sent under it.",
                "Placing it again from the map starts a new one.",
            },
            irreversible: true);
    }

    // ---- Expand (HUD-15) ----------------------------------------------------------------------

    internal static string ExpandBody(long cost, long treasury, string landingSentence)
    {
        return Body(
            "Create a node for your faction here?",
            CostLine(cost, ConfirmPayer.Treasury, treasury),
            new[] { landingSentence },
            irreversible: true);
    }

    // ---- Services terminal (SVC-3, SVC-5, SVC-7, SVC-9, SVC-10, SVC-11) -----------------------

    internal static string RegisterBody(string shipName, long fee, long wallet, bool replaces)
    {
        return Body(
            "Register the design of " + (string.IsNullOrEmpty(shipName) ? "this ship" : shipName) + "?",
            CostLine(fee, ConfirmPayer.Wallet, wallet),
            new[]
            {
                "A registered ship is restored to exactly this design, your own additions and its subgrids included.",
                replaces ? "It replaces the design registered for this ship earlier." : null,
                "The fee is not refunded.",
            },
            irreversible: false);
    }

    internal static string SendToNodeBody(string shipName, int blocks, int pcu)
    {
        return Body(
            "Send " + (string.IsNullOrEmpty(shipName) ? "this ship" : shipName) + " to the node?\n"
            + "Blocks: " + blocks.ToString(CultureInfo.InvariantCulture)
            + "   PCU: " + pcu.ToString(CultureInfo.InvariantCulture),
            null,
            new[]
            {
                "The ship becomes one stored ship of its design at this station. Withdrawing gives you a fresh copy of that design, not this exact ship.",
                "Its cargo goes into the station's inventory and stays there: it does not come back with the ship.",
                "Gas in its tanks is lost.",
                "Any member of your faction can withdraw the ship.",
            },
            irreversible: false);
    }

    internal static string WithdrawBody(string prefabId, string holder, double distanceKm)
    {
        return Body(
            "Withdraw one " + Name(prefabId) + " from " + holder
            + (distanceKm > 0 ? " (" + distanceKm.ToString("0.#", CultureInfo.InvariantCulture) + " km away)" : "") + "?",
            null,
            new[]
            {
                "It leaves your faction's stock at once and goes into storage here, then this terminal's retrieval brings it out: its countdown and fee apply.",
                "To put it back you would send it to the node again.",
            },
            irreversible: false);
    }

    /// <summary>The withdraw result box. The server's sentence ends by telling the player to pull the
    /// hull, but the client has already started the retrieval; that instruction is replaced.</summary>
    internal static string WithdrawLandedText(string serverMessage, bool retrievalStarted)
    {
        string text = (serverMessage ?? "").Trim();
        const string pull = "Pull it to bring it here.";
        if (retrievalStarted && text.EndsWith(pull, StringComparison.Ordinal))
            text = text.Substring(0, text.Length - pull.Length).TrimEnd();
        if (retrievalStarted)
            text += (text.Length > 0 ? " " : "") + "Its retrieval has started: watch the countdown in this terminal's storage list.";
        return text;
    }

    internal const string ScopeAllExplained =
        "Every faction: any faction on this server can build and store it, NPC factions included. "
        + "The choice is fixed for the design's life - its versions keep it.";

    internal const string ScopeOwnExplained =
        "This faction only: only your faction can build and store it. Fixed for the design's life - its versions keep it.";

    /// <summary>The confirm before a scan whose effect reaches past the scan itself: a new version,
    /// a design published to every faction, or a station that will respawn as what was scanned.
    /// Null when none applies and the scan may go without asking.</summary>
    internal static string ScanBody(bool station, bool version, string family, string nextId, bool scopeAll,
                                    bool nameIsExistingDesign)
    {
        bool publishesVersion = version || nameIsExistingDesign;
        if (!station && !publishesVersion && !scopeAll) return null;
        return Body(
            publishesVersion
                ? "Publish this scan as " + (string.IsNullOrEmpty(nextId) ? "a new version" : nextId) + " of '" + family + "'?"
                : station ? "Record this station as a design?" : "Record this ship as a new design for every faction?",
            null,
            new[]
            {
                publishesVersion
                    ? "Every new build of '" + family + "' uses it from now on. Ships already built keep their version until refitted."
                    : null,
                nameIsExistingDesign && !version
                    ? "The name you typed is already a design's, so this is a version of it, not a new design."
                    : null,
                station
                    ? "Scanning your own station also makes this node stand as what you scanned: it is what the node respawns as from now on."
                    : null,
                scopeAll && !publishesVersion ? ScopeAllExplained : null,
                "There is no undo here.",
            },
            irreversible: false);
    }

    // ---- Develop (STN-2) ----------------------------------------------------------------------

    /// <summary>The install confirm. The credit cost is the snapshot's; the components an install
    /// also consumes are not on the wire, so the body says they exist rather than listing them.</summary>
    internal static string InstallBody(string cap, int level, int maxLevel, long cost, long treasury,
                                       string whatItDoes)
    {
        return Body(
            "Install " + cap + " level " + (level + 1).ToString(CultureInfo.InvariantCulture)
            + " of " + maxLevel.ToString(CultureInfo.InvariantCulture) + " here?",
            cost > 0 ? CostLine(cost, ConfirmPayer.Treasury, treasury) : null,
            new[]
            {
                whatItDoes,
                "It also uses components from your stock; the full list is not shown here.",
            },
            irreversible: true);
    }

    // ---- Input (STO-25) -----------------------------------------------------------------------

    /// <summary>A positive whole number, or false. "2.7" and "0.5" are refused rather than truncated:
    /// the player typed something the server would read differently.</summary>
    internal static bool TryParseWholeNumber(string text, out int value)
    {
        return int.TryParse((text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
    }

    // ---- Shared -------------------------------------------------------------------------------

    internal static string Duration(double seconds)
    {
        return Factions.Wire.UiText.Duration((long)Math.Max(0, seconds));
    }

    /// <summary>A design id as its name: the one rule every window uses.</summary>
    private static string Name(string prefabId)
    {
        return Factions.Wire.UiText.Design(null, prefabId);
    }
}
