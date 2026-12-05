using System.Collections.Generic;

namespace FactionsUI;

/// <summary>
/// The words the client uses to introduce itself, to say when it is not working, and to point at the
/// next step (FAC-569; docs/client-ui-audit/01-hud.md, HUD-1, HUD-3, HUD-12 to HUD-14, HUD-27,
/// MAP-24). SE-free so the tests can read every line; ASCII only, because SE's fonts drop glyphs
/// they do not have.
///
/// <para>A key is passed in as its display text, empty or null when unbound, so a line never names
/// a key the player has not got.</para>
/// </summary>
internal static class FirstContactText
{
    // ---- First link ---------------------------------------------------------------------------

    /// <summary>The notice shown once per session when the server grants the link: what the plugin
    /// adds and which keys reach it. One notification per line, each short enough not to run off a
    /// 1080p screen. Lines for a feature the server did not grant are left out.</summary>
    public static List<string> Welcome(string mapKey, bool map, bool scanner, bool assets, bool events)
    {
        var lines = new List<string>();
        if (map && Bound(mapKey))
            lines.Add("Factions UI linked. [" + mapKey + "] opens the map: stations, fleets and claims.");
        else if (map)
            lines.Add("Factions UI linked. The map key is unbound: set it in the plugin settings.");
        else
            lines.Add("Factions UI linked.");
        if (scanner)
            lines.Add("In a ship's seat the scanner shows threats; SE's signal mode on Full display shows every contact. Look at one, or hold [Alt], for details.");
        if (assets && events)
            lines.Add("Terminal (K): Assets tab for your faction, Events tab for what happened.");
        else if (assets)
            lines.Add("Terminal (K): the Assets tab holds your faction's stations, fleet and store.");
        else if (events)
            lines.Add("Terminal (K): the Events tab lists what happened near you.");
        lines.Add("Keys and options: main menu > Plugins > Factions UI.");
        return lines;
    }

    // ---- Link failures ------------------------------------------------------------------------

    /// <summary>After the last hello went unanswered.</summary>
    public static string NoAnswer(string mapKey)
    {
        return "Factions UI is not linked to this server: no answer. Map, scanner and K tabs are off."
               + (Bound(mapKey) ? " [" + mapKey + "] tries again." : "");
    }

    /// <summary>A refusal that is not the protocol mismatch, whose notice the server sends itself.</summary>
    public static string Refused(string reason)
    {
        return "Factions UI was refused by this server" + (string.IsNullOrEmpty(reason) ? "" : " (" + reason + ")")
               + ". Map, scanner and K tabs are off.";
    }

    /// <summary>Why the map key did not open the map. Opening it anyway took the camera and hid the
    /// HUD to show one line saying there was no uplink (MAP-24). Null when the map can open.</summary>
    public static string MapUnavailable(LinkState state, bool retried)
    {
        switch (state)
        {
            case LinkState.Waiting:
            case LinkState.Linking:
                return retried ? "Factions map: not linked to this server. Trying again..."
                               : "Factions map: still linking to this server...";
            case LinkState.NoAnswer:
                return "Factions map: not linked to this server. Trying again...";
            case LinkState.RefusedProtocol:
                return "Factions map: off. This plugin and the server run different versions.";
            case LinkState.Refused:
                return "Factions map: off. The server refused the link.";
            default:
                return "Factions map: this server does not offer the map.";
        }
    }

    /// <summary>The settings dialog's link line. <paramref name="inSession"/> false is the main menu,
    /// where there is no server to be linked to.</summary>
    public static string LinkStatus(bool inSession, LinkState state, string serverVersion, int attempts,
                                    string refusalReason)
    {
        if (!inSession) return "Link: not in a multiplayer game.";
        switch (state)
        {
            case LinkState.Linked:
                return "Link: linked to Factions " + (string.IsNullOrEmpty(serverVersion) ? "(version unknown)" : serverVersion) + ".";
            case LinkState.Linking:
                return "Link: linking, try " + attempts + " of " + LinkWatch.MaxAttempts + "...";
            case LinkState.NoAnswer:
                return "Link: not linked. This server did not answer; the map key tries again.";
            case LinkState.RefusedProtocol:
                return "Link: not linked. This plugin and the server run different versions.";
            case LinkState.Refused:
                return "Link: not linked. Refused" + (string.IsNullOrEmpty(refusalReason) ? "." : ": " + refusalReason + ".");
            default:
                return "Link: waiting for the session.";
        }
    }

    // ---- Expand -------------------------------------------------------------------------------

    /// <summary>Appended to a CLEAR readout: how to buy the site. The readout never named the commit
    /// key, and both keys are unbound by default (HUD-14).</summary>
    public static string CommitHint(string commitKey)
    {
        return Bound(commitKey) ? "  [" + commitKey + "] to create" : "  create it from the map";
    }

    /// <summary>Why the commit key did nothing. It used to do nothing silently. Null when it acts.</summary>
    public static string CommitKeyRefusal(bool open, bool hasStatus, bool clear, string readoutKey)
    {
        if (!open)
            return "Open the placement readout first: "
                   + (Bound(readoutKey) ? "[" + readoutKey + "]" : "Expand here on the map") + ".";
        if (!hasStatus) return "Waiting for the server's verdict on this site.";
        if (!clear) return "This site is not clear: nothing to create here.";
        return null;
    }

    /// <summary>Appended to OCCUPIED when the client has no node list to count blockers in: the map
    /// has not been opened this session. The clause used to be left off without saying why (HUD-13).</summary>
    public static string OccupiedOpenMap(string mapKey)
    {
        return Bound(mapKey) ? "  [" + mapKey + "] map shows what is near" : "  the map shows what is near";
    }

    /// <summary>The readout for a member of a faction the server runs. It stayed on
    /// "checking..." for good (HUD-12).</summary>
    public const string NpcFactionReadout = "SITE  your faction is run by the server, not by its members";

    public const string NpcFactionNotice = "Your faction is run by the server: only a player faction can expand.";

    /// <summary>A commit sent against a quote the server had already replaced is answered with a
    /// fresh quote and nothing else (HUD-27).</summary>
    public const string CommitDropped =
        "The site was re-checked while you confirmed. Nothing was charged: create again.";

    private static bool Bound(string key)
    {
        return !string.IsNullOrEmpty(key) && key != "None";
    }
}

/// <summary>
/// Whether a commit this client sent is still unanswered. The server answers a commit with a
/// committed status; a commit against a replaced quote gets only a fresh readout, which is how a
/// confirm that crossed the five-second status tick was dropped without a word (HUD-27).
/// </summary>
internal sealed class ExpandCommitWatch
{
    private int _pending;

    public bool Pending { get { return _pending != 0; } }

    public void Sent(int quoteId) { _pending = quoteId == 0 ? -1 : quoteId; }

    /// <summary>A committed status arrived. True when it answers a commit this client sent, false
    /// when the server volunteered it (the no-faction and NPC-faction answers).</summary>
    public bool OnCommitted()
    {
        bool answered = _pending != 0;
        _pending = 0;
        return answered;
    }

    /// <summary>A readout arrived. Replies to one client are ordered, so a readout ahead of any
    /// committed answer means the server had replaced the quote before the commit reached it: true
    /// when that dropped a commit.</summary>
    public bool OnReadout()
    {
        bool dropped = _pending != 0;
        _pending = 0;
        return dropped;
    }

    public void Clear() { _pending = 0; }
}
