using System;
using System.Collections.Generic;
using Factions.Wire;
using Sandbox.ModAPI;
using VRage.Game.Components;

namespace FactionsUI.Events;

/// <summary>
/// Owns the news wire's data: registers for the server's snapshots, holds the decoded broadcasts,
/// and subscribes while the Events tab is on screen. Outlives <see cref="EventsPage"/>, which is
/// rebuilt every time the terminal opens.
///
/// <para>On every grant that includes the news wire this sends the current subscription, wanted or
/// not. That is how the server tells this client from one built before the wire, which is granted
/// the same bit and shows nothing: only a client that reads the wire is spared the chat line for a
/// major broadcast.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class NewsComponent : MySessionComponentBase
{
    internal static NewsComponent Instance { get; private set; }

    internal readonly NewsWorld World = new NewsWorld();

    private bool _want;
    private bool _sentWant;
    /// <summary>The <see cref="UplinkComponent.GrantCount"/> last answered; -1 for none.</summary>
    private int _sentGrant = -1;

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.NewsSnapshot, OnSnapshot);
    }

    protected override void UnloadData()
    {
        World.Clear();
        _want = false;
        _sentWant = false;
        _sentGrant = -1;
        Instance = null;
    }

    /// <summary>True when the server has granted the news wire to this client.</summary>
    internal static bool Available
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.News);
        }
    }

    /// <summary>Whether the Events tab wants the wire. Idempotent and safe to call every frame.</summary>
    internal void SetWant(bool want)
    {
        _want = want;
        Sync();
    }

    public override void UpdateAfterSimulation()
    {
        Sync();
    }

    /// <summary>Sends the subscription when the wanted state changed or a new grant has not heard it.</summary>
    private void Sync()
    {
        UplinkComponent uplink = UplinkComponent.Instance;
        if (uplink == null || !uplink.HasFeature(WireFeatures.News))
        {
            _sentGrant = -1;
            return;
        }
        if (_sentGrant == uplink.GrantCount && _sentWant == _want) return;
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(
                FactionsWire.ChannelId, FactionsWire.WriteNewsRequest(_want), true);
            _sentGrant = uplink.GrantCount;
            _sentWant = _want;
        }
        catch (Exception ex)
        {
            // Not recorded as sent, so the next frame retries.
            Plugin.Log("news subscribe (" + _want + ") failed: " + ex);
        }
    }

    private void OnSnapshot(byte[] data)
    {
        List<WireNewsItem> items;
        if (!FactionsWire.TryReadNewsSnapshot(data, out items))
        {
            Plugin.Log("NEWS_SNAPSHOT unreadable");
            return;
        }
        World.Apply(items);
        if (Config.Current.DebugLogging) Plugin.Log("NEWS_SNAPSHOT items=" + items.Count);
    }
}
