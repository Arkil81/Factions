using System;
using System.Collections.Generic;

namespace Factions
{
    /// <summary>
    /// The 360 pings a Resource Radar client has asked the server for and not yet heard back about.
    /// The mod's client screens show SCANNING while a ping's id sits in the mod's request set, and the
    /// mod never adds it there on a multiplayer client, so FactionsUI adds it when the request is sent
    /// (FAC-717). A request the server drops without answering would then show SCANNING for the rest
    /// of the session; this records when each was sent, so the client can let it go after
    /// <see cref="Expiry"/>. SE-free: the client patch does the mod-side work.
    /// </summary>
    public sealed class RadarClientPings
    {
        /// <summary>A ping the server has not answered in this time is given up. The server answers
        /// in under a second, and the mod's own timeout answers with an empty result after 10 s.</summary>
        public static readonly TimeSpan Expiry = TimeSpan.FromSeconds(30);

        public const int Ore = 0, Space = 1, Container = 2, Grid = 3, Kinds = 4;

        private readonly Dictionary<long, DateTime>[] _sent =
        {
            new Dictionary<long, DateTime>(), new Dictionary<long, DateTime>(),
            new Dictionary<long, DateTime>(), new Dictionary<long, DateTime>(),
        };

        /// <summary>The kind of a client request header, or -1 for a header that is not a ping request.</summary>
        public static int KindOf(string requestHeader)
        {
            switch (requestHeader)
            {
                case "SONAR_PING_REQUEST": return Ore;
                case "SPACE_SONAR_PING_REQUEST": return Space;
                case "CONTAINER_PING_REQUEST": return Container;
                case "GRID_PING_REQUEST": return Grid;
                default: return -1;
            }
        }

        public int Count
        {
            get
            {
                int n = 0;
                for (int k = 0; k < Kinds; k++) n += _sent[k].Count;
                return n;
            }
        }

        /// <summary>Records a request; a second request for the same ping restarts its clock.</summary>
        public void Sent(int kind, long id, DateTime utc)
        {
            if (kind < 0 || kind >= Kinds || id == 0) return;
            _sent[kind][id] = utc;
        }

        /// <summary>Removes the requests older than <see cref="Expiry"/> at <paramref name="utc"/> and adds
        /// them to <paramref name="into"/> as (kind, id).</summary>
        public void TakeExpired(DateTime utc, List<KeyValuePair<int, long>> into)
        {
            for (int k = 0; k < Kinds; k++)
            {
                Dictionary<long, DateTime> d = _sent[k];
                if (d.Count == 0) continue;
                List<long> gone = null;
                foreach (KeyValuePair<long, DateTime> e in d)
                {
                    if (utc - e.Value < Expiry) continue;
                    if (gone == null) gone = new List<long>();
                    gone.Add(e.Key);
                }
                if (gone == null) continue;
                for (int i = 0; i < gone.Count; i++)
                {
                    d.Remove(gone[i]);
                    if (into != null) into.Add(new KeyValuePair<int, long>(k, gone[i]));
                }
            }
        }

        public void Clear()
        {
            for (int k = 0; k < Kinds; k++) _sent[k].Clear();
        }
    }
}
