using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Factions.Core
{
    /// <summary>A node snapshot decoded and turned into what an agent reads, ready to swap in:
    /// everything <c>AgentHands.ApplySnapshot</c> builds that touches nothing of the game.</summary>
    public sealed class PreparedNodeSnapshot
    {
        public NexusNodeSnapshot Snapshot;
        public SpatialGraph Graph;
        public NodeProximityIndex Index;
        public List<FactionState> Factions;
        /// <summary>The payload's size, for the line that reports a slow apply.</summary>
        public int Bytes;

        /// <summary>Decodes <paramref name="payload"/> and builds its graph, proximity index (cells of
        /// <paramref name="indexCellKm"/>) and faction stand-ins. Null when the payload does not
        /// decode. Pure: safe off the game thread.</summary>
        public static PreparedNodeSnapshot Prepare(byte[] payload, double indexCellKm)
        {
            NexusNodeSnapshot snapshot;
            if (!NexusNodeSnapshot.TryDecode(payload, out snapshot)) return null;
            SpatialGraph graph = snapshot.ToGraph();
            return new PreparedNodeSnapshot
            {
                Snapshot = snapshot,
                Graph = graph,
                Index = NodeProximityIndex.Build(graph, indexCellKm),
                Factions = snapshot.ToFactions(),
                Bytes = payload == null ? 0 : payload.Length,
            };
        }
    }

    /// <summary>
    /// Prepares node snapshots off the game thread, one at a time, keeping only the newest waiting.
    ///
    /// <para><b>Why.</b> An agent decoded the authority's ~148 KB snapshot (gzipped JSON) and rebuilt its
    /// graph on the game thread, in the relay drain: production Main held frames of 1,680 ms there
    /// (60 gen-0 collections) and over 2 s five times in four days. Only the swap that follows needs
    /// the game thread.</para>
    ///
    /// <para><b>Newest wins.</b> A snapshot replaces the whole graph, so one that arrives while another
    /// is being prepared supersedes any still waiting; at most one preparation runs and one waits.</para>
    ///
    /// <para>Game thread only, apart from the preparation itself.</para>
    /// </summary>
    public sealed class NexusSnapshotPipeline
    {
        private readonly Func<Func<PreparedNodeSnapshot>, Task<PreparedNodeSnapshot>> _run;
        private Task<PreparedNodeSnapshot> _running;
        private int _runningBytes;
        private byte[] _waiting;
        private double _waitingCellKm;

        /// <param name="run">Starts a preparation; null runs it on the thread pool.</param>
        public NexusSnapshotPipeline(Func<Func<PreparedNodeSnapshot>, Task<PreparedNodeSnapshot>> run = null)
        {
            _run = run ?? (work => Task.Run(work));
        }

        /// <summary>Snapshots that never reached a preparation because a newer one replaced them.</summary>
        public int Superseded { get; private set; }

        /// <summary>Payloads that did not decode.</summary>
        public int Unreadable { get; private set; }

        public bool Busy { get { return _running != null || _waiting != null; } }

        /// <summary>A snapshot arrived. Starts it at once when nothing is being prepared.</summary>
        public void Offer(byte[] payload, double indexCellKm)
        {
            if (payload == null) return;
            if (_waiting != null) Superseded++;
            _waiting = payload;
            _waitingCellKm = indexCellKm;
            if (_running == null) StartWaiting();
        }

        /// <summary>The newest finished preparation, or null when none finished since the last call.
        /// Starts the waiting snapshot, if any, as soon as the running one is done. A preparation that
        /// failed or did not decode yields nothing and counts as <see cref="Unreadable"/>.</summary>
        public PreparedNodeSnapshot TakeReady(out int unreadableBytes)
        {
            unreadableBytes = 0;
            if (_running == null || !_running.IsCompleted) return null;
            Task<PreparedNodeSnapshot> done = _running;
            int bytes = _runningBytes;
            _running = null;
            if (_waiting != null) StartWaiting();
            PreparedNodeSnapshot result = done.Status == TaskStatus.RanToCompletion ? done.Result : null;
            if (result == null) { Unreadable++; unreadableBytes = bytes; }
            return result;
        }

        private void StartWaiting()
        {
            byte[] payload = _waiting;
            double cellKm = _waitingCellKm;
            _waiting = null;
            _runningBytes = payload.Length;
            _running = _run(() => PreparedNodeSnapshot.Prepare(payload, cellKm));
        }
    }
}
