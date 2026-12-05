using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using Factions.Core;
using NLog;
using Sandbox.Engine.Multiplayer;
using Sandbox.Engine.Networking;
using VRage.Collections;
using VRage.GameServices;
using VRage.Network;
using VRage.Replication;

namespace Factions
{
    /// <summary>
    /// Reads each connected player's outgoing backlog once a second for <c>factions debug netq</c>
    /// and hands it to <see cref="NetBacklogTracker"/>, which decides what is written.
    ///
    /// <para><b>Two layers.</b> Transport: <c>IMyPeer2Peer.GetSessionState</c>, Steam's bytes and
    /// packets queued for send to that player. Replication: SE's per-client <c>MyClient</c>, reached
    /// by reflection through <c>MyReplicationServer.m_clientStates</c> (the class is internal):
    /// unacknowledged state-sync packets (<c>m_stateSyncPacketId - m_lastReceivedAckId</c>), the
    /// ack-window freeze (<c>m_waitingForReset</c>), the dirty state-group queue, replicables still
    /// pending or streaming, and events held for a replicable the client does not have yet
    /// (<c>BlockedReplicables</c>). <c>MyClient.IsAckAvailable</c> is not called: it sets the freeze
    /// flag as a side effect.</para>
    ///
    /// <para><b>Attribution.</b> <see cref="CountFactionsSend"/> is called from the one place Factions
    /// sends to a client (<c>UplinkManager.SendLocal</c>), and <see cref="CountAssemblyPaste"/> from
    /// <c>GridAssembler</c>'s chunk broadcast.</para>
    ///
    /// <para>Game thread, from <c>ProbeFrameGap</c>. Costs nothing while the trace is off.</para>
    /// </summary>
    internal static class NetBacklogProbe
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        private static readonly NetBacklogTracker Tracker = new NetBacklogTracker();
        private static readonly List<NetBacklogTracker.Sample> Samples = new List<NetBacklogTracker.Sample>();
        private static readonly List<string> Lines = new List<string>();
        private static readonly List<MyReplicableClientData> ReplicableData = new List<MyReplicableClientData>();

        // Factions' own sends per player since the last sample: [bytes, messages]. Written from
        // whichever thread sends, read on the game thread.
        private static readonly object SentLock = new object();
        private static readonly Dictionary<ulong, long[]> FactionsSent = new Dictionary<ulong, long[]>();
        private static int _asmPastes, _asmBlocks;

        private static bool _wasOn;
        private static bool _bound;
        private static string _bindFailure;
        private static bool _collectWarned;

        private static FieldInfo _clientStates;
        private static FieldInfo _dirtyQueue, _blocked, _replicables, _waitingForReset, _lastAck, _stateSyncId;
        private static PropertyInfo _dirtyCount, _blockedCount;

        /// <summary>One Factions client-wire message to <paramref name="steamId"/>. Nothing while the
        /// trace is off.</summary>
        internal static void CountFactionsSend(ulong steamId, int bytes)
        {
            if (!DebugTraces.NetQueue) return;
            lock (SentLock)
            {
                long[] c;
                if (!FactionsSent.TryGetValue(steamId, out c)) { c = new long[2]; FactionsSent.Add(steamId, c); }
                c[0] += bytes;
                c[1]++;
            }
        }

        /// <summary>One grid-assembly chunk pasted and broadcast. Nothing while the trace is off.</summary>
        internal static void CountAssemblyPaste(int blocks)
        {
            if (!DebugTraces.NetQueue) return;
            System.Threading.Interlocked.Increment(ref _asmPastes);
            System.Threading.Interlocked.Add(ref _asmBlocks, blocks);
        }

        /// <summary>Once per frame: the frame's start and the gap since the previous one.</summary>
        internal static void Tick(long entryTicks, double gapMs)
        {
            if (!DebugTraces.NetQueue)
            {
                if (_wasOn)
                {
                    Tracker.Reset();
                    _wasOn = false;
                    lock (SentLock) FactionsSent.Clear();
                    _asmPastes = _asmBlocks = 0;
                }
                return;
            }
            double now = entryTicks / (double)Stopwatch.Frequency;
            if (!_wasOn)
            {
                _wasOn = true;
                _collectWarned = false;
                Bind();
                Log.Info("NET_PROBE p2p=" + PeerTypeName() + " replication=" + (_bound ? "bound" : "unavailable (" + _bindFailure + ")"));
            }

            Tracker.OnFrameGap(now, gapMs);
            if (!Tracker.SampleDue(now)) return;

            Samples.Clear();
            Lines.Clear();
            try { Collect(); }
            catch (Exception ex)
            {
                if (!_collectWarned) { _collectWarned = true; Log.Warn(ex, "NET_PROBE read failed; the samples so far this second are kept."); }
            }
            Tracker.OnAssemblyPastes(System.Threading.Interlocked.Exchange(ref _asmPastes, 0),
                                     System.Threading.Interlocked.Exchange(ref _asmBlocks, 0));
            Tracker.OnSamples(now, Samples, Lines);
            foreach (string line in Lines) Log.Info(line);
        }

        private static string PeerTypeName()
        {
            try
            {
                IMyPeer2Peer p2p = MyGameService.Peer2Peer;
                return p2p == null ? "none" : p2p.GetType().Name;
            }
            catch (Exception) { return "error"; }
        }

        private static void Bind()
        {
            if (_bound || _bindFailure != null) return;
            const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            _clientStates = typeof(MyReplicationServer).GetField("m_clientStates", Inst);
            if (_clientStates == null) { _bindFailure = "MyReplicationServer.m_clientStates"; return; }

            Type client = typeof(MyReplicationServer).Assembly.GetType("VRage.Network.MyClient");
            if (client == null) { _bindFailure = "VRage.Network.MyClient"; return; }
            _dirtyQueue = client.GetField("DirtyQueue", Inst);
            _blocked = client.GetField("BlockedReplicables", Inst);
            _replicables = client.GetField("Replicables", Inst);
            _waitingForReset = client.GetField("m_waitingForReset", Inst);
            _lastAck = client.GetField("m_lastReceivedAckId", Inst);
            _stateSyncId = client.GetField("m_stateSyncPacketId", Inst);
            _dirtyCount = _dirtyQueue != null ? _dirtyQueue.FieldType.GetProperty("Count") : null;
            _blockedCount = _blocked != null ? _blocked.FieldType.GetProperty("Count") : null;

            string missing = _dirtyCount == null ? "MyClient.DirtyQueue.Count"
                : _blockedCount == null ? "MyClient.BlockedReplicables.Count"
                : _replicables == null || !typeof(MyConcurrentDictionary<IMyReplicable, MyReplicableClientData>).IsAssignableFrom(_replicables.FieldType) ? "MyClient.Replicables"
                : _waitingForReset == null || _waitingForReset.FieldType != typeof(bool) ? "MyClient.m_waitingForReset"
                : _lastAck == null || _lastAck.FieldType != typeof(byte) ? "MyClient.m_lastReceivedAckId"
                : _stateSyncId == null || _stateSyncId.FieldType != typeof(byte) ? "MyClient.m_stateSyncPacketId"
                : null;
            if (missing != null) { _bindFailure = missing; return; }
            _bound = true;
        }

        private static void Collect()
        {
            var server = MyMultiplayer.ReplicationLayer as MyReplicationServer;
            if (server == null || _clientStates == null) return;
            var clients = _clientStates.GetValue(server) as IDictionary;
            if (clients == null) return;

            IMyPeer2Peer p2p = MyGameService.Peer2Peer;
            MyMultiplayerBase mp = MyMultiplayer.Static;

            foreach (DictionaryEntry entry in clients)
            {
                var endpoint = (Endpoint)entry.Key;
                if (endpoint.Index != 0) continue;   // split-screen sub-endpoints share the connection
                ulong steamId = endpoint.Id.Value;

                var s = new NetBacklogTracker.Sample { SteamId = steamId };
                try { s.Name = mp != null ? mp.GetMemberName(steamId) : null; }
                catch (Exception) { s.Name = null; }

                if (p2p != null)
                {
                    var state = default(MyP2PSessionState);
                    if (p2p.GetSessionState(steamId, ref state))
                    {
                        s.SessionKnown = true;
                        s.SteamBytes = state.BytesQueuedForSend;
                        s.SteamPackets = state.PacketsQueuedForSend;
                        s.Relay = state.UsingRelay;
                    }
                }

                if (_bound) ReadReplication(entry.Value, ref s);
                Samples.Add(s);
            }

            lock (SentLock)
            {
                for (int i = 0; i < Samples.Count; i++)
                {
                    long[] c;
                    if (!FactionsSent.TryGetValue(Samples[i].SteamId, out c)) continue;
                    NetBacklogTracker.Sample s = Samples[i];
                    s.FactionsBytes = (int)Math.Min(int.MaxValue, c[0]);
                    s.FactionsMessages = (int)Math.Min(int.MaxValue, c[1]);
                    Samples[i] = s;
                }
                FactionsSent.Clear();
            }
        }

        private static void ReadReplication(object client, ref NetBacklogTracker.Sample s)
        {
            if (client == null) return;
            byte sent = (byte)_stateSyncId.GetValue(client);
            byte acked = (byte)_lastAck.GetValue(client);
            s.Unacked = (byte)(sent - acked);
            s.AckFrozen = (bool)_waitingForReset.GetValue(client);

            object dirty = _dirtyQueue.GetValue(client);
            s.Dirty = dirty != null ? (int)_dirtyCount.GetValue(dirty, null) : 0;
            object blocked = _blocked.GetValue(client);
            s.Blocked = blocked != null ? (int)_blockedCount.GetValue(blocked, null) : 0;

            var replicables = _replicables.GetValue(client) as MyConcurrentDictionary<IMyReplicable, MyReplicableClientData>;
            if (replicables != null)
            {
                ReplicableData.Clear();
                replicables.GetValues(ReplicableData);
                s.Replicables = ReplicableData.Count;
                int streaming = 0, pending = 0;
                foreach (MyReplicableClientData d in ReplicableData)
                {
                    if (d == null) continue;
                    if (d.IsStreaming) streaming++;
                    if (d.IsPending) pending++;
                }
                s.Streaming = streaming;
                s.Pending = pending;
                ReplicableData.Clear();
            }
            s.ReplicationKnown = true;
        }
    }
}
