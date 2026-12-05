using System;
using System.Collections.Generic;
using Factions.Wire;
using Sandbox.ModAPI;
using VRage.Game.Components;

namespace FactionsUI.Events;

/// <summary>
/// Owns the Money view's data (FAC-609): registers for the server's snapshots, holds the decoded
/// books, and subscribes only while the view is on screen. Outlives <see cref="EventsPage"/>, which
/// is rebuilt every time the terminal opens.
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class MoneyComponent : MySessionComponentBase
{
    internal static MoneyComponent Instance { get; private set; }

    internal readonly MoneyWorld World = new MoneyWorld();

    private bool _subscribed;

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.MoneySnapshot, OnSnapshot);
    }

    protected override void UnloadData()
    {
        World.Clear();
        _subscribed = false;
        Instance = null;
    }

    /// <summary>True when the server has granted the money feature to this client.</summary>
    internal static bool Available
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.Money);
        }
    }

    /// <summary>Idempotent and safe to call every frame, so a view opened before the uplink was
    /// granted starts streaming as soon as it is.</summary>
    internal void SetStreaming(bool streaming)
    {
        if (_subscribed == streaming) return;
        if (!Available)
        {
            if (!streaming) _subscribed = false;
            return;
        }
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(
                FactionsWire.ChannelId, FactionsWire.WriteMoneyRequest(streaming), true);
            _subscribed = streaming;
        }
        catch (Exception ex)
        {
            Plugin.Log("money subscribe (" + streaming + ") failed: " + ex);
        }
    }

    private void OnSnapshot(byte[] data)
    {
        WireMoneyHeader header;
        List<WireMoneyEntry> faction, personal;
        if (!FactionsWire.TryReadMoneySnapshot(data, out header, out faction, out personal))
        {
            Plugin.Log("MONEY_SNAPSHOT unreadable");
            return;
        }
        World.Apply(header, faction, personal);
        if (Config.Current.DebugLogging)
            Plugin.Log("MONEY_SNAPSHOT faction=" + (string.IsNullOrEmpty(header.FactionTag) ? "(none)" : header.FactionTag)
                       + " rows=" + faction.Count + " personal=" + personal.Count);
    }
}
