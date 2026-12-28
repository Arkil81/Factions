using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using Factions.Core;
using HarmonyLib;
using Sandbox.Game.Multiplayer;
using Sandbox.ModAPI;

namespace Factions
{
    /// <summary>
    /// Sends Resource Radar's packets to the players they are for instead of to everyone (FAC-717).
    ///
    /// <para>The mod answers through <c>IMyMultiplayer.SendMessageToOthers</c> on its channel
    /// <see cref="ChannelId"/>: every 360 ping result, every live scan frame and every range echo goes to
    /// every connected player, and the client files it under the cockpit it last opened, so players overwrite
    /// each other's screens and one ore ping's XML reaches the whole server. A second handler on the
    /// channel watches what each client sends about which cockpit; a prefix on SE's
    /// <c>SendMessageToOthers</c> then delivers each packet on that channel with <c>SendMessageTo</c> to
    /// the players <see cref="RadarRecipients"/> names, and nobody else. Other channels are untouched, and
    /// a packet whose header it cannot read is broadcast as before.</para>
    /// </summary>
    internal static class ResourceRadarRouting
    {
        /// <summary>The mod's <c>RADAR_MOD_PACKET_ID</c>.</summary>
        internal const ushort ChannelId = 54912;

        /// <summary>False broadcasts as the mod does (<c>factions bench radar off</c> clears both this and
        /// the sweep). Not persisted.</summary>
        internal static volatile bool Enabled = true;

        internal static Action<string> Sink;

        private static readonly object Gate = new object();
        private static readonly RadarRecipients Recipients = new RadarRecipients();
        private static readonly List<ulong> Buffer = new List<ulong>();
        private static bool _registered, _patched;
        private static string _inactive;
        private static long _observed, _routed, _deliveries, _dropped, _passed;
        private static long _spaceRouted, _spaceDelivered;

        internal static bool TryPatch(Harmony harmony)
        {
            _inactive = null;
            if (_patched) return true;
            try
            {
                Type mp = typeof(MyModAPIHelper).GetNestedType("MyMultiplayer", BindingFlags.Public | BindingFlags.NonPublic);
                MethodInfo target = mp == null ? null : mp.GetMethod("SendMessageToOthers", BindingFlags.Public | BindingFlags.Instance,
                    null, new[] { typeof(ushort), typeof(byte[]), typeof(bool) }, null);
                if (target == null) { _inactive = "MyModAPIHelper.MyMultiplayer.SendMessageToOthers(ushort, byte[], bool) not found"; return false; }
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(ResourceRadarRouting).GetMethod(nameof(BeforeSendToOthers), BindingFlags.NonPublic | BindingFlags.Static)));
                _patched = true;
                return true;
            }
            catch (Exception ex)
            {
                _inactive = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        internal static string InactiveReason { get { return _inactive; } }

        /// <summary>Must run on the game thread: SE throws if handlers are (un)registered anywhere else.</summary>
        internal static void Register()
        {
            if (_registered || MyAPIGateway.Multiplayer == null) return;
            MyAPIGateway.Multiplayer.RegisterSecureMessageHandler(ChannelId, OnClientPacket);
            _registered = true;
        }

        internal static void Close()
        {
            if (!_registered) return;
            try { if (MyAPIGateway.Multiplayer != null) MyAPIGateway.Multiplayer.UnregisterSecureMessageHandler(ChannelId, OnClientPacket); }
            catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "Resource Radar handler unregister failed."); }
            _registered = false;
        }

        private static void OnClientPacket(ushort id, byte[] data, ulong sender, bool fromServer)
        {
            if (fromServer || sender == 0) return;
            string header;
            long block;
            if (!RadarRecipients.TryParseHeader(data, out header, out block)) return;
            lock (Gate)
            {
                Recipients.Observe(header, block, sender, DateTime.UtcNow);
                _observed++;
            }
        }

        private static bool BeforeSendToOthers(ushort id, byte[] message, bool reliable)
        {
            if (id != ChannelId || !Enabled || !_registered || message == null) return true;
            try
            {
                if (MyAPIGateway.Session == null || !MyAPIGateway.Session.IsServer) return true;
                string header;
                long block;
                if (!RadarRecipients.TryParseHeader(message, out header, out block))
                {
                    lock (Gate) _passed++;
                    return true;
                }
                int sent = 0;
                lock (Gate)
                {
                    Buffer.Clear();
                    Recipients.Recipients(header, block, DateTime.UtcNow, Buffer);
                    _routed++;
                    foreach (ulong steam in Buffer)
                    {
                        if (Sync.Clients != null && !Sync.Clients.HasClient(steam)) continue;
                        if (MyAPIGateway.Multiplayer.SendMessageTo(id, message, steam, reliable)) sent++;
                    }
                    _deliveries += sent;
                    if (sent == 0) _dropped++;
                    if (header == "SPACE_ORE_TELEMETRY") { _spaceRouted++; _spaceDelivered += sent; }
                }
                if (RadarRecipients.IsPingResult(header))
                {
                    Action<string> sink = Sink;
                    if (sink != null)
                        sink("RADAR_PING_SENT header=" + header + " block=" + block + " bytes=" + message.Length
                             + " to=" + sent + " clients=" + (Sync.Clients != null ? Sync.Clients.Count : -1));
                }
                return false;
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, "Resource Radar routing failed; this packet goes to everyone.");
                return true;
            }
        }

        internal static string Status()
        {
            lock (Gate)
            {
                return "routing: patched=" + (_patched ? "yes" : "no") + " listening=" + (_registered ? "yes" : "no")
                       + " enabled=" + (Enabled ? "yes" : "no") + (_inactive != null ? " inactive=\"" + _inactive + "\"" : "")
                       + " observed=" + _observed + " routed=" + _routed + " deliveries=" + _deliveries
                       + " dropped=" + _dropped + " passedThrough=" + _passed
                       + " forwardSpace=" + _spaceRouted + " forwardSpaceDelivered=" + _spaceDelivered
                       + " viewedCockpits=" + Recipients.ViewedBlocks + " pendingPings=" + Recipients.PendingRequests;
            }
        }
    }
}
