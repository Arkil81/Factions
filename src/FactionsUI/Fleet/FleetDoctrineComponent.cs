using System;
using System.Collections.Generic;
using Factions.Wire;
using Sandbox.ModAPI;
using VRage.Game.Components;

namespace FactionsUI.Fleet;

/// <summary>
/// Owns the Fleet window's ship data: subscribes to the viewing player's own faction's fleet snapshot,
/// holds the pressure rows, the census and the refit rows, and sends the refit and decommission
/// commands. The rosters above them come from <see cref="RostersComponent"/>. The snapshot's line list
/// is empty from a server that has retired doctrine lines; its design pick-list still serves the
/// Store's New line.
///
/// It has its own subscription rather than reading the Assets tab's register, for the reason
/// <see cref="Nodes.NodeDetailComponent"/> records: <see cref="Assets.AssetsComponent"/> stops
/// refreshing the moment the player leaves that tab, so a window opened from it and left open would
/// be reading state that stopped moving behind it — and would look entirely normal doing so. This
/// component outlives that screen and that subscription.
///
/// <para>The server re-sends this on its own cadence rather than only when the player edits
/// something: the census and the waiting work move on their own. <see cref="Revision"/> here is
/// bumped on every arrival, so the screen rebuilds on the cadence.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class FleetDoctrineComponent : MySessionComponentBase
{
    /// <summary>How long a command's reply stays on screen. The snapshot behind it is the
    /// authoritative answer; the line only says what the button did.</summary>
    internal const double CommandMessageSeconds = 12.0;

    internal static FleetDoctrineComponent Instance { get; private set; }

    /// <summary>Whether this client has asked the server to stream the doctrine. Set optimistically
    /// at send time: a subscribe has no reply, and the alternative is re-sending every frame.</summary>
    internal bool Streaming { get; private set; }

    /// <summary>Faction tag the last snapshot described. Empty when the player is in no faction, or
    /// in one Factions has not registered as a player faction — a real answer, not a missing one.</summary>
    internal string FactionTag { get; private set; }

    /// <summary>Work waiting on ships no roster answers.</summary>
    internal List<WireDoctrinePressureRow> Unlined { get; private set; } = new List<WireDoctrinePressureRow>();

    /// <summary>Every hull the faction owns, whether or not a roster names it.</summary>
    internal List<WireFleetCensusRow> Census { get; private set; } = new List<WireFleetCensusRow>();

    /// <summary>Designs with hulls on an older version or a refit set — the Refits window. Empty
    /// from a server that predates it.</summary>
    internal List<WireHullRefitRow> Refits { get; private set; } = new List<WireHullRefitRow>();

    /// <summary>Every design the faction's yards can build, each carrying the numbers a player chooses
    /// on: the Store's New line picker.</summary>
    internal List<WireBuildPrefab> Prefabs { get; private set; } = new List<WireBuildPrefab>();

    /// <summary>True once the design pick-list has arrived. The Store's New line cannot usefully open
    /// before then.</summary>
    internal bool HasOptions { get; private set; }

    internal bool HasSnapshot { get; private set; }
    internal DateTime LastSnapshotUtc { get; private set; }

    /// <summary>Bumped on every change, so the screen can poll rather than hold a callback into
    /// controls it may have already rebuilt.</summary>
    internal int Revision { get; private set; }

    internal string LastCommandMessage { get; private set; }
    internal DateTime LastCommandUtc { get; private set; }

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.FleetDoctrineSnapshot, OnSnapshot);
        UplinkComponent.RegisterHandler(WireMessageKind.FleetDoctrineCommandResult, OnCommandResult);
        UplinkComponent.RegisterHandler(WireMessageKind.FleetDoctrineOptions, OnOptions);
    }

    protected override void UnloadData()
    {
        Streaming = false;
        HasSnapshot = false;
        HasOptions = false;
        Unlined = new List<WireDoctrinePressureRow>();
        Census = new List<WireFleetCensusRow>();
        Refits = new List<WireHullRefitRow>();
        Prefabs = new List<WireBuildPrefab>();
        Instance = null;
    }

    /// <summary>True when the server has granted the fleet-doctrine feature to this client. A server
    /// may withhold it while still granting the read-only surfaces, because this one mutates — and
    /// what it mutates decides everything the faction builds.</summary>
    internal static bool Available
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.FleetDoctrine);
        }
    }

    /// <summary>
    /// Subscribe or unsubscribe. Idempotent and safe to call every frame: the screen calls it while
    /// it is up, so a window opened before the uplink was granted starts streaming as soon as it is.
    /// </summary>
    internal void SetStreaming(bool stream)
    {
        if (Streaming == stream) return;

        if (!Available)
        {
            // Nothing to unsubscribe from if the link is gone; drop the local flag so a later
            // subscribe is not swallowed as a no-op.
            if (!stream) Streaming = false;
            return;
        }

        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(
                FactionsWire.ChannelId, FactionsWire.WriteFleetDoctrineRequest(stream), true);
            Streaming = stream;
            if (!stream) HasSnapshot = false;
            Revision++;
        }
        catch (Exception ex)
        {
            Plugin.Log("fleet doctrine subscribe (" + stream + ") failed: " + ex);
            // Leave Streaming alone: the send did not happen, so the next call must retry.
        }
    }

    /// <summary>Sends one fleet command: a refit cap or a decommission, keyed by design. The server
    /// re-resolves the caller's faction; nothing here is trusted.</summary>
    internal void SendCommand(WireDoctrineCommand command, string lineId, int value)
    {
        if (!Available || string.IsNullOrEmpty(lineId)) return;
        // Refused here, with the server's own sentence, when the server has said this player may
        // not command their faction (FAC-575 part 1): the reply would only say the same, later.
        if (Viewer.CommandBlocked is string blocked)
        {
            LastCommandMessage = blocked;
            LastCommandUtc = DateTime.UtcNow;
            Revision++;
            return;
        }
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(
                FactionsWire.ChannelId,
                FactionsWire.WriteFleetDoctrineCommandRequest(lineId, command, value), true);
        }
        catch (Exception ex)
        {
            Plugin.Log("fleet doctrine command (" + command + ") failed: " + ex);
            LastCommandMessage = "Could not reach the server.";
            LastCommandUtc = DateTime.UtcNow;
            Revision++;
        }
    }

    private void OnSnapshot(byte[] data)
    {
        string tag;
        int cap, revision;
        List<WireDoctrineLine> lines;
        List<WireDoctrinePressureRow> unlined;
        List<WireFleetCensusRow> census;
        List<WireHullRefitRow> refits;
        if (!FactionsWire.TryReadFleetDoctrineSnapshot(data, out tag, out cap, out revision,
                out lines, out unlined, out census, out refits))
        {
            Plugin.Log("DOCTRINE_SNAPSHOT unreadable");
            return;
        }

        FactionTag = tag ?? "";
        Unlined = unlined ?? new List<WireDoctrinePressureRow>();
        Census = census ?? new List<WireFleetCensusRow>();
        Refits = refits ?? new List<WireHullRefitRow>();
        HasSnapshot = true;
        LastSnapshotUtc = DateTime.UtcNow;
        Revision++;
        if (Config.Current.DebugLogging)
            Plugin.Log("DOCTRINE_SNAPSHOT tag=" + FactionTag + " lines=" + (lines != null ? lines.Count : 0)
                       + " unlined=" + Unlined.Count + " census=" + Census.Count + " rev=" + revision);
    }

    private void OnOptions(byte[] data)
    {
        List<string> roles;
        List<WireOrderOption> nodes;
        List<WireBuildPrefab> prefabs;
        if (!FactionsWire.TryReadFleetDoctrineOptions(data, out roles, out nodes, out prefabs))
        {
            Plugin.Log("DOCTRINE_OPTIONS unreadable");
            return;
        }
        Prefabs = prefabs ?? new List<WireBuildPrefab>();
        HasOptions = true;
        Revision++;
        if (Config.Current.DebugLogging)
            Plugin.Log("DOCTRINE_OPTIONS prefabs=" + Prefabs.Count);
    }

    private void OnCommandResult(byte[] data)
    {
        bool ok;
        string message;
        if (!FactionsWire.TryReadFleetDoctrineCommandResult(data, out ok, out message))
        {
            Plugin.Log("DOCTRINE_COMMAND_RESULT unreadable");
            return;
        }
        LastCommandMessage = message;
        LastCommandUtc = DateTime.UtcNow;
        Revision++;
    }
}
