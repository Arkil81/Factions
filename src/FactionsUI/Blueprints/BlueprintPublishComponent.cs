using System;
using System.Collections.Generic;
using Factions.Wire;
using FactionsUI.Ships;
using Sandbox.ModAPI;
using VRage.Game.Components;

namespace FactionsUI.Blueprints;

/// <summary>
/// The client end of publishing a blueprint to Factions (FAC-438): announces the upload, sends its
/// chunks a few per frame, and shows the server's answer.
///
/// <para>One publish at a time. The server holds one upload per player and refuses a second while
/// the first is being checked, so the button stays disabled until the answer arrives — or until
/// <see cref="AnswerTimeout"/> passes without one, when it gives up.</para>
///
/// <para>Nothing here is decided locally beyond what the dialog shows: the server derives the kind
/// from the grids, applies the name, scope and version rules, and reads the workshop author from
/// Steam itself.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class BlueprintPublishComponent : MySessionComponentBase
{
    /// <summary>Chunks sent per frame: about 240 KB, so a design at the block cap is up in well
    /// under a second without one frame queueing megabytes on the transport.</summary>
    private const int ChunksPerFrame = 4;

    /// <summary>How long to wait for the answer after the last chunk. The server's check and
    /// workshop lookup are bounded well inside this.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(90);

    internal static BlueprintPublishComponent Instance { get; private set; }

    private int _nextRequestId = 1;
    private int _requestId;
    private List<WireBlueprintChunk> _chunks;
    private int _sent;
    private DateTime _lastActivityUtc;

    /// <summary>True from the moment a publish is sent until its answer arrives or times out.</summary>
    internal bool Busy => _requestId != 0;

    /// <summary>Chunks sent and total, for the button's tooltip while uploading.</summary>
    internal string Progress => _chunks == null ? "" : _sent + " / " + _chunks.Count;

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.BlueprintPublishResult, OnResult);
    }

    protected override void UnloadData()
    {
        Reset();
        Instance = null;
    }

    /// <summary>True when the server grants publishing from the blueprint window to this client.</summary>
    internal static bool Available
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.BlueprintPublish);
        }
    }

    /// <summary>Starts a publish of an already compressed blueprint. False when one is still
    /// running or the feature is not granted.</summary>
    internal bool Publish(WireBlueprintPublish meta, byte[] compressed)
    {
        if (Busy || !Available || compressed == null) return false;
        string hash = FactionsWire.BlueprintHash(compressed);
        List<WireBlueprintChunk> chunks = FactionsWire.SplitBlueprint(compressed, hash);
        if (chunks == null) return false;

        meta.RequestId = _nextRequestId++;
        meta.Hash = hash;
        meta.CompressedBytes = compressed.Length;
        meta.Chunks = chunks.Count;
        if (!Send(FactionsWire.WriteBlueprintPublishBegin(meta))) return false;

        _requestId = meta.RequestId;
        _chunks = chunks;
        _sent = 0;
        _lastActivityUtc = DateTime.UtcNow;
        Plugin.Log("blueprint publish " + meta.RequestId + ": '" + meta.Name + "' " + compressed.Length
                   + " bytes in " + chunks.Count + " chunk(s)");
        return true;
    }

    public override void UpdateAfterSimulation()
    {
        if (!Busy) return;
        if (_chunks != null && _sent < _chunks.Count)
        {
            for (int i = 0; i < ChunksPerFrame && _sent < _chunks.Count; i++)
            {
                if (!Send(FactionsWire.WriteBlueprintPublishChunk(_chunks[_sent])))
                {
                    Fail("The blueprint could not be sent to the server.");
                    return;
                }
                _sent++;
            }
            _lastActivityUtc = DateTime.UtcNow;
            return;
        }
        if (DateTime.UtcNow - _lastActivityUtc > AnswerTimeout)
            Fail("The server did not answer about the blueprint. Publish it again.");
    }

    private void OnResult(byte[] data)
    {
        WireBlueprintPublishResult result;
        if (!FactionsWire.TryReadBlueprintPublishResult(data, out result))
        {
            Plugin.Log("blueprint publish result unreadable");
            return;
        }
        if (result.RequestId != _requestId) return;
        Reset();
        Plugin.Log("blueprint publish " + result.RequestId + ": " + (result.Ok ? "registered " + result.PrefabId : "refused"));
        TerminalShipAssetsComponent.ShowMessage(result.Ok ? "Published to Factions" : "Not published", result.Message);
    }

    private void Fail(string message)
    {
        Reset();
        TerminalShipAssetsComponent.ShowMessage("Not published", message);
    }

    private void Reset()
    {
        bool wasBusy = Busy;
        _requestId = 0;
        _chunks = null;
        _sent = 0;
        if (wasBusy) Patches.BlueprintScreenPublishPatch.RefreshOpen();
    }

    private static bool Send(byte[] payload)
    {
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId, payload, true);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log("blueprint publish send failed: " + ex);
            return false;
        }
    }
}
