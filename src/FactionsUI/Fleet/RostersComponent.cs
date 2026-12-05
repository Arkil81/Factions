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
