using System;
using System.Collections.Generic;
using Factions.Wire;
using Sandbox.ModAPI;
using VRage.Game.Components;

namespace FactionsUI.Fleet;

/// <summary>
/// Owns the Rosters window's data (FAC-593): subscribes to the viewing player's own squadron rosters
/// and named hulls, holds the last snapshot, and sends roster verbs. The verbs are the grammar of
/// <c>!factions roster</c>, sent as tokens; the server runs them through the same entry point the chat
/// verb uses, so nothing here is trusted.
///
/// <para>The server sends a snapshot when its bytes change and after every command, so
/// <see cref="Revision"/> moves only when something on screen would.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class RostersComponent : MySessionComponentBase
{
    internal const double CommandMessageSeconds = 12.0;

    internal static RostersComponent Instance { get; private set; }

    internal bool Streaming { get; private set; }
    internal bool HasSnapshot { get; private set; }
    internal WireRosters Snapshot { get; private set; }
    internal int Revision { get; private set; }
    internal string LastCommandMessage { get; private set; }
    internal bool LastCommandOk { get; private set; }
    internal DateTime LastCommandUtc { get; private set; }
    /// <summary>Counts command outcomes, so a dialog can tell the answer to its own send from an
    /// earlier one.</summary>
    internal int CommandSerial { get; private set; }
    /// <summary>The roster the last successful command created or edited, so the window can select it.</summary>
    internal string LastRosterId { get; private set; }

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.RostersSnapshot, OnSnapshot);
        UplinkComponent.RegisterHandler(WireMessageKind.RosterCommandResult, OnCommandResult);
        UplinkComponent.RegisterHandler(WireMessageKind.RosterFitResult, OnFitResult);
        UplinkComponent.RegisterHandler(WireMessageKind.RosterSwapQuoteResult, OnSwapQuote);
        UplinkComponent.RegisterHandler(WireMessageKind.RosterReportResult, OnReport);
    }

    protected override void UnloadData()
    {
        Streaming = false;
        HasSnapshot = false;
        Snapshot = default;
        Instance = null;
    }

    /// <summary>True when the server grants the Rosters window to this client.</summary>
    internal static bool Available
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.Rosters);
        }
    }

    // ---- Design fit (the roster editor's warning line) -----------------------------------------

    /// <summary>How long an answer, or an unanswered request, stands before the editor asks again.</summary>
    private const double FitSeconds = 60.0;
    private readonly Dictionary<string, KeyValuePair<DateTime, WireRosterFit?>> _fits =
        new Dictionary<string, KeyValuePair<DateTime, WireRosterFit?>>(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _fitAsked = new Dictionary<string, DateTime>(StringComparer.Ordinal);

    /// <summary>True when the server answers the roster editor's fit questions.</summary>
    internal static bool FitAvailable
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.RosterFit);
        }
    }

    private static string FitKey(string homeNodeId, string prefabId) { return homeNodeId + "|" + prefabId; }

    /// <summary>The server's verdict for <paramref name="prefabId"/> in a Mine roster homed at
    /// <paramref name="homeNodeId"/>. False while none has arrived; then asks for it, at most once a
    /// <see cref="FitSeconds"/> per pair. True with a null verdict when the station has no deposits in
    /// reach.</summary>
    internal bool TryGetFit(string homeNodeId, string prefabId, out WireRosterFit? fit)
    {
        fit = null;
        if (string.IsNullOrEmpty(homeNodeId) || string.IsNullOrEmpty(prefabId) || !FitAvailable) return false;
        string key = FitKey(homeNodeId, prefabId);
        DateTime now = DateTime.UtcNow;
        KeyValuePair<DateTime, WireRosterFit?> known;
        bool have = _fits.TryGetValue(key, out known);
        if (have) fit = known.Value;
        if (have && (now - known.Key).TotalSeconds < FitSeconds) return true;
        DateTime asked;
        if (!_fitAsked.TryGetValue(key, out asked) || (now - asked).TotalSeconds >= FitSeconds)
        {
            _fitAsked[key] = now;
            try
            {
                MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId,
                    FactionsWire.WriteRosterFitRequest(homeNodeId, new[] { prefabId }), true);
            }
            catch (Exception ex)
            {
                Plugin.Log("roster fit request failed: " + ex);
            }
        }
        return have;
    }

    private void OnFitResult(byte[] data)
    {
        if (!FactionsWire.TryReadRosterFitResult(data, out string home, out WireRosterFit[] fits))
        {
            Plugin.Log("ROSTER_FIT_RESULT unreadable");
            return;
        }
        DateTime now = DateTime.UtcNow;
        var answered = new HashSet<string>(StringComparer.Ordinal);
        foreach (WireRosterFit f in fits)
        {
            _fits[FitKey(home, f.PrefabId)] = new KeyValuePair<DateTime, WireRosterFit?>(now, f);
            answered.Add(f.PrefabId);
        }
        // A station with no deposits in reach answers with no rows: record that for what was asked.
        if (fits.Length == 0)
            foreach (KeyValuePair<string, DateTime> asked in new List<KeyValuePair<string, DateTime>>(_fitAsked))
                if (asked.Key.StartsWith(home + "|", StringComparison.Ordinal) && !_fits.ContainsKey(asked.Key))
                    _fits[asked.Key] = new KeyValuePair<DateTime, WireRosterFit?>(now, null);
        if (_fits.Count > 1024) { _fits.Clear(); _fitAsked.Clear(); }
    }

    // ---- Replacing a design (docs/roster-design-swap.md) ---------------------------------------

    /// <summary>How long a quote, or an unanswered request for one, stands before it is asked for again.
    /// Short, because stock and ship positions move.</summary>
    internal const double SwapQuoteSeconds = 10.0;
    private readonly Dictionary<string, KeyValuePair<DateTime, WireRosterSwapQuote>> _quotes =
        new Dictionary<string, KeyValuePair<DateTime, WireRosterSwapQuote>>(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _quoteAsked = new Dictionary<string, DateTime>(StringComparer.Ordinal);

    /// <summary>True when the server can replace a roster's design.</summary>
    internal static bool SwapAvailable
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.RosterSwap);
        }
    }

    private static string QuoteKey(string rosterId, string from, string to) { return rosterId + "|" + from + "|" + to; }

    /// <summary>The server's last quote for replacing <paramref name="from"/> with <paramref name="to"/> in a
    /// roster. False while none has arrived. Asks for one when there is none or it is
    /// <see cref="SwapQuoteSeconds"/> old, so a screen calls it every frame. <see cref="Revision"/> moves when an
    /// answer arrives.</summary>
    internal bool TryGetSwapQuote(string rosterId, string from, string to, out WireRosterSwapQuote quote)
    {
        quote = default;
        if (string.IsNullOrEmpty(rosterId) || string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to) || !SwapAvailable) return false;
        string key = QuoteKey(rosterId, from, to);
        DateTime now = DateTime.UtcNow;
        bool have = _quotes.TryGetValue(key, out KeyValuePair<DateTime, WireRosterSwapQuote> known);
        if (have) quote = known.Value;
        if (have && (now - known.Key).TotalSeconds < SwapQuoteSeconds) return true;
        if (!_quoteAsked.TryGetValue(key, out DateTime asked) || (now - asked).TotalSeconds >= SwapQuoteSeconds)
        {
            _quoteAsked[key] = now;
            try
            {
                MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId,
                    FactionsWire.WriteRosterSwapQuoteRequest(rosterId, from, to), true);
            }
            catch (Exception ex)
            {
                Plugin.Log("roster swap quote request failed: " + ex);
            }
        }
        return have;
    }

    private void OnSwapQuote(byte[] data)
    {
        if (!FactionsWire.TryReadRosterSwapQuote(data, out WireRosterSwapQuote q))
        {
            Plugin.Log("ROSTER_SWAP_QUOTE unreadable");
            return;
        }
        if (_quotes.Count > 256) { _quotes.Clear(); _quoteAsked.Clear(); }
        _quotes[QuoteKey(q.RosterId, q.From, q.To)] = new KeyValuePair<DateTime, WireRosterSwapQuote>(DateTime.UtcNow, q);
        Revision++;
    }

    // ---- What a roster is doing and has done ---------------------------------------------------

    /// <summary>How long a report, or an unanswered request for one, stands before it is asked for again.</summary>
    internal const double ReportSeconds = 10.0;
    private readonly Dictionary<string, KeyValuePair<DateTime, WireRosterReport>> _reports =
        new Dictionary<string, KeyValuePair<DateTime, WireRosterReport>>(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _reportAsked = new Dictionary<string, DateTime>(StringComparer.Ordinal);

    /// <summary>True when the server says what a roster is doing and has done.</summary>
    internal static bool ReportAvailable
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.RosterReport);
        }
    }

    /// <summary>The server's last report on a roster, with its history or only its status. False while none
    /// has arrived. Asks for one when there is none or it is <see cref="ReportSeconds"/> old, so a screen
    /// calls it every frame. <see cref="Revision"/> moves when an answer arrives.</summary>
    internal bool TryGetReport(string rosterId, bool withHistory, out WireRosterReport report)
    {
        report = default;
        if (string.IsNullOrEmpty(rosterId) || !ReportAvailable) return false;
        string key = (withHistory ? "h|" : "s|") + rosterId;
        DateTime now = DateTime.UtcNow;
        bool have = _reports.TryGetValue(key, out KeyValuePair<DateTime, WireRosterReport> known);
        if (have) report = known.Value;
        if (have && (now - known.Key).TotalSeconds < ReportSeconds) return true;
        if (!_reportAsked.TryGetValue(key, out DateTime asked) || (now - asked).TotalSeconds >= ReportSeconds)
        {
            _reportAsked[key] = now;
            try
            {
                MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId,
                    FactionsWire.WriteRosterReportRequest(rosterId, withHistory), true);
            }
            catch (Exception ex)
            {
                Plugin.Log("roster report request failed: " + ex);
            }
        }
        return have;
    }

    private void OnReport(byte[] data)
    {
        if (!FactionsWire.TryReadRosterReport(data, out WireRosterReport r))
        {
            Plugin.Log("ROSTER_REPORT unreadable");
            return;
        }
        if (_reports.Count > 256) { _reports.Clear(); _reportAsked.Clear(); }
        _reports[(r.WithHistory ? "h|" : "s|") + r.RosterId] = new KeyValuePair<DateTime, WireRosterReport>(DateTime.UtcNow, r);
        Revision++;
    }

    /// <summary>Drops every quote held, so the next <see cref="TryGetSwapQuote"/> asks afresh.</summary>
    internal void ForgetSwapQuotes()
    {
        _quotes.Clear();
        _quoteAsked.Clear();
    }

    /// <summary>Starts replacing <paramref name="from"/> with <paramref name="to"/>, <paramref name="cap"/> ships at
    /// a time, or changes the target of the replacement already running.</summary>
    internal void SendSwap(string rosterId, string from, string to, int cap)
    {
        ForgetSwapQuotes();
        SendCommand("swap", rosterId, from, to, SwapCapToken(cap), "confirm");
    }

    /// <summary>Changes how many ships a running replacement refits at once; 0 pauses it.</summary>
    internal void SendSwapCap(string rosterId, string from, int cap)
    {
        ForgetSwapQuotes();
        SendCommand("swap", rosterId, from, SwapCapToken(cap));
    }

    /// <summary>Ends a running replacement.</summary>
    internal void SendSwapCancel(string rosterId, string from)
    {
        ForgetSwapQuotes();
        SendCommand("swap", rosterId, from, "cancel");
    }

    private static string SwapCapToken(int cap)
    {
        return "cap=" + cap.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Subscribe or unsubscribe. Idempotent; the screen calls it every frame it is up.</summary>
    internal void SetStreaming(bool stream)
    {
        if (Streaming == stream) return;
        if (!Available)
        {
            if (!stream) Streaming = false;
            return;
        }
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId, FactionsWire.WriteRostersRequest(stream), true);
            Streaming = stream;
            if (!stream) HasSnapshot = false;
            Revision++;
        }
        catch (Exception ex)
        {
            Plugin.Log("rosters subscribe (" + stream + ") failed: " + ex);
        }
    }

    /// <summary>Sends one roster verb as tokens, e.g. <c>assign R-001 H1,H2</c>.</summary>
    internal void SendCommand(params string[] tokens)
    {
        if (!Available || tokens == null || tokens.Length == 0) return;
        if (Viewer.CommandBlocked is string blocked)
        {
            Report(false, blocked);
            return;
        }
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(
                FactionsWire.ChannelId, FactionsWire.WriteRosterCommandRequest(new List<string>(tokens)), true);
        }
        catch (Exception ex)
        {
            Plugin.Log("roster command (" + tokens[0] + ") failed: " + ex);
            Report(false, "Could not reach the server.");
        }
    }

    private void Report(bool ok, string message)
    {
        LastCommandOk = ok;
        LastCommandMessage = message;
        LastCommandUtc = DateTime.UtcNow;
        CommandSerial++;
        Revision++;
    }

    private void OnSnapshot(byte[] data)
    {
        if (!FactionsWire.TryReadRosters(data, out WireRosters s))
        {
            Plugin.Log("ROSTERS_SNAPSHOT unreadable");
            return;
        }
        Snapshot = s;
        HasSnapshot = true;
        Revision++;
        if (Config.Current.DebugLogging)
            Plugin.Log("ROSTERS_SNAPSHOT rosters=" + (s.Rosters?.Length ?? 0) + " hulls=" + (s.Hulls?.Length ?? 0));
    }

    private void OnCommandResult(byte[] data)
    {
        if (!FactionsWire.TryReadRosterCommandResult(data, out WireRosterCommandResult res))
        {
            Plugin.Log("ROSTER_COMMAND_RESULT unreadable");
            return;
        }
        if (res.Ok && !string.IsNullOrEmpty(res.RosterId)) LastRosterId = res.RosterId;
        Report(res.Ok, res.Text);
    }
}
