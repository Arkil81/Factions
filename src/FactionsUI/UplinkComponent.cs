using System;
using System.Collections.Generic;
using Factions.Wire;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.Utils;

namespace FactionsUI;

/// <summary>
/// Client end of the uplink: the connection to a Factions server, and nothing feature-specific.
/// Announces this plugin, records which features the server granted, and hands every other message
/// to whichever feature owns that kind. Pulsar registers types carrying
/// <see cref="MySessionComponentDescriptor"/> from the plugin assembly as real session components,
/// so this gets a normal session lifecycle with full ModAPI access and no Harmony patching.
///
/// Against a server without the Factions plugin the request is sent and nothing answers; after
/// <see cref="LinkWatch.MaxAttempts"/> tries and one more interval the player is told, once, that the
/// plugin is not linked (FAC-569). The map key re-arms the tries (<see cref="Retry"/>). On a grant
/// the player is shown, once per session, what the plugin adds and which keys reach it.
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class UplinkComponent : MySessionComponentBase
{
    public static UplinkComponent Instance { get; private set; }

    /// <summary>Server-granted state. Nothing is granted until <see cref="Linked"/> is true.</summary>
    public bool Linked { get; private set; }
    public string ServerVersion { get; private set; }
    public WireFeatures Features { get; private set; }

    /// <summary>Grants received this session. A feature that must tell the server something on every
    /// new grant (the news wire's subscription) compares this with the count it last answered.</summary>
    internal int GrantCount { get; private set; }

    public bool HasFeature(WireFeatures feature)
    {
        return Linked && (Features & feature) != 0;
    }

    /// <summary>Feature message sinks, keyed by the kind they own. A feature registers here rather
    /// than this component knowing anything about it.</summary>
    private static readonly Dictionary<WireMessageKind, Action<byte[]>> Handlers =
        new Dictionary<WireMessageKind, Action<byte[]>>();

    public static void RegisterHandler(WireMessageKind kind, Action<byte[]> handler)
    {
        Handlers[kind] = handler;
    }

    private bool _registered;
    private readonly LinkWatch _watch = new LinkWatch();

    /// <summary>The welcome is shown on the first grant of a session only: a seamless switch
    /// re-grants on every sector crossing.</summary>
    private bool _welcomed;

    internal LinkState State { get { return _watch.State; } }
    internal int Attempts { get { return _watch.Attempts; } }
    internal string RefusalReason { get { return _watch.RefusalReason; } }

    /// <summary>The settings dialog's link line.</summary>
    internal static string StatusLine()
    {
        UplinkComponent link = Instance;
        bool inSession;
        try { inSession = link != null && MyAPIGateway.Multiplayer != null && MyAPIGateway.Multiplayer.MultiplayerActive; }
        catch { inSession = false; }
        return FirstContactText.LinkStatus(inSession, link != null ? link.State : LinkState.Waiting,
            link != null ? link.ServerVersion : null, link != null ? link.Attempts : 0,
            link != null ? link.RefusalReason : null);
    }

    /// <summary>Another round of hellos after the last went unanswered. True when it re-armed.</summary>
    internal bool Retry()
    {
        if (!_watch.Retry()) return false;
        Plugin.Log("UPLINK_RETRY requested");
        return true;
    }
    /// <summary>The server this component last saw. On a Nexus cluster a sector crossing is a
    /// seamless switch: the session survives, LoadData does not run again, and the new server has
    /// never heard from this client. A changed server identity is the re-hello trigger.</summary>
    private ulong _observedServerId;

    public override void LoadData()
    {
        Instance = this;
        // LoadData runs on the update thread, which SE requires for handler registration.
        try
        {
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(FactionsWire.ChannelId, OnMessage);
            _registered = true;
            Viewer.Register();
        }
        catch (Exception ex)
        {
            Plugin.Log("uplink handler registration failed: " + ex);
        }
    }

    protected override void UnloadData()
    {
        if (_registered)
        {
            try { MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(FactionsWire.ChannelId, OnMessage); }
            catch (Exception ex) { Plugin.Log("uplink handler unregistration failed: " + ex); }
            _registered = false;
        }
        Linked = false;
        _welcomed = false;
        Viewer.Clear();
        Instance = null;
    }

    public override void UpdateAfterSimulation()
    {
        WatchServerIdentity();
        if (Linked || !_registered) return;

        bool canSend;
        try
        {
            canSend = MyAPIGateway.Session != null && MyAPIGateway.Multiplayer != null
                      && MyAPIGateway.Multiplayer.MultiplayerActive   // no server to uplink to otherwise
                      && MyAPIGateway.Session.Player != null;
        }
        catch { canSend = false; }

        switch (_watch.Tick(canSend))
        {
            case LinkStep.Send:
                try
                {
                    byte[] request = FactionsWire.WriteUplinkRequest(PluginVersion());
                    MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId, request, true);
                    Plugin.Log("UPLINK_REQUEST sent (attempt " + _watch.Attempts + "/" + LinkWatch.MaxAttempts + ")");
                }
                catch (Exception ex)
                {
                    Plugin.Log("uplink send failed: " + ex);
                }
                return;
            case LinkStep.GaveUp:
                Plugin.Log("UPLINK_NO_ANSWER after " + _watch.Attempts + " attempts");
                Plugin.Notify(FirstContactText.NoAnswer(Config.Current.MapKey.Display), 12000, "Red");
                return;
        }
    }

    /// <summary>Re-arms the hello when the server behind the session changes. Covers the seamless
    /// switch, and also a server without Factions handing the player to one with it after the
    /// five attempts were spent.</summary>
    private void WatchServerIdentity()
    {
        ulong serverId;
        try
        {
            if (MyAPIGateway.Multiplayer == null || !MyAPIGateway.Multiplayer.MultiplayerActive) return;
            serverId = MyAPIGateway.Multiplayer.ServerId;
        }
        catch { return; }
        if (serverId == 0 || serverId == _observedServerId) return;
        bool first = _observedServerId == 0;
        _observedServerId = serverId;
        if (!first) ResetLink("server changed to " + serverId);
    }

    private void ResetLink(string reason)
    {
        bool wasLinked = Linked;
        Linked = false;
        Features = WireFeatures.None;
        ServerVersion = null;
        Viewer.Clear();
        _watch.Reset();
        Plugin.Log("UPLINK_RESET reason=" + reason + (wasLinked ? " (was linked)" : ""));
    }

    /// <summary>Called by SeamlessClient, by name, on session components it registered as mod
    /// assemblies, when a server switch completes. Whether Pulsar's registration qualifies is not
    /// known; <see cref="WatchServerIdentity"/> does not depend on it.</summary>
    public void SeamlessServerLoaded()
    {
        ResetLink("seamless switch");
    }

    public void SeamlessServerUnloaded()
    {
        Linked = false;
    }

    private void OnMessage(ushort channelId, byte[] data, ulong senderSteamId, bool fromServer)
    {
        // Only the server grants or refuses; ignore anything a peer could put on this channel.
        if (!fromServer) return;
        try
        {
            WireMessageKind kind;
            int protocolVersion;
            if (!FactionsWire.TryReadHeader(data, out kind, out protocolVersion)) return;

            if (kind == WireMessageKind.UplinkGranted)
            {
                string serverVersion;
                WireFeatures features;
                if (!FactionsWire.TryReadUplinkGranted(data, out serverVersion, out features))
                {
                    Plugin.Log("UPLINK_GRANTED unreadable (server protocol " + protocolVersion + ")");
                    return;
                }
                Linked = true;
                ServerVersion = serverVersion;
                // A server one protocol apart may grant a feature whose payload changed meaning
                // between the two; this side does not use it.
                Features = features & ~FactionsWire.WithheldFeatures(protocolVersion);
                GrantCount++;
                _watch.Granted();
                Plugin.Log("UPLINK_GRANTED server=" + serverVersion + " protocol=" + protocolVersion + " features=" + Features);
                Welcome();
                return;
            }
            if (kind == WireMessageKind.UplinkRefused)
            {
                Linked = false;

                // A refusal across a protocol mismatch cannot be read past its header, so its reason
                // text never reaches here; the header still names the server's protocol. No notice
                // from this side: the server shows the player one, which also reaches clients too
                // old to have this code, and a second would only stack on top of it.
                int serverProtocol;
                if (FactionsWire.TryReadRefusalProtocol(data, out serverProtocol))
                {
                    // A refusal is final; do not hammer the server.
                    _watch.Refused(true, "protocol " + serverProtocol);
                    Plugin.Log("UPLINK_REFUSED protocol client=" + FactionsWire.ProtocolVersion + " server=" + serverProtocol);
                    return;
                }

                string reason;
                FactionsWire.TryReadUplinkRefused(data, out reason);
                _watch.Refused(false, reason);
                Plugin.Log("UPLINK_REFUSED reason=" + (reason ?? "(unknown)"));
                // Only the protocol refusal has a notice of its own, from the server.
                Plugin.Notify(FirstContactText.Refused(reason), 12000, "Red");
                return;
            }

            // Everything else belongs to a feature. Nothing is accepted before the link is granted.
            Action<byte[]> handler;
            if (Linked && Handlers.TryGetValue(kind, out handler)) handler(data);
        }
        catch (Exception ex)
        {
            Plugin.Log("uplink message handling failed: " + ex);
        }
    }

    /// <summary>What the plugin adds and which keys reach it, once per session (audit HUD-1: nothing
    /// in the game said the plugin existed). Off in the settings for a player who has read it.</summary>
    private void Welcome()
    {
        if (_welcomed || !Config.Current.WelcomeNotice) return;
        _welcomed = true;
        foreach (string line in FirstContactText.Welcome(Config.Current.MapKey.Display,
                     (Features & WireFeatures.Map) != 0, (Features & WireFeatures.Scanner) != 0,
                     (Features & WireFeatures.Assets) != 0, (Features & WireFeatures.Events) != 0))
            Plugin.Notify(line, 15000);
    }

    private static string PluginVersion()
    {
        try { return typeof(Plugin).Assembly.GetName().Version.ToString(); }
        catch { return "unknown"; }
    }
}
