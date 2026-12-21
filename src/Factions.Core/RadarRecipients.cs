using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Decides which players receive a Resource Radar packet the server would have broadcast (FAC-717).
    ///
    /// <para>The mod sends every result, live scan and range echo to every connected player
    /// (<c>SendMessageToOthers</c>), keyed by the cockpit's entity id. Each client keeps whatever arrives
    /// under the cockpit it last opened in the terminal, so another player's ping overwrites yours, and an
    /// ore ping's XML goes to the whole server. Every packet a client sends the mod names the cockpit it is
    /// about (<c>HEADER:blockId:payload</c>), so the server can learn who is looking at which cockpit and
    /// send each result there only.</para>
    ///
    /// <para>A 360 ping's result goes to the players who asked for that ping; any other packet goes to the
    /// players who have sent anything about that cockpit within <see cref="ViewerWindow"/>. The mod's own
    /// scan lease is 300 ticks (5 s at 60 ticks/s) and its screens renew it several times a second, so a
    /// player whose screen is open is always inside the window. A packet nobody is looking at is not sent.
    /// </para>
    /// </summary>
    public sealed class RadarRecipients
    {
        /// <summary>The mod's scan lease: 300 ticks at SE's 60 ticks/s.</summary>
        public static readonly TimeSpan ViewerWindow = TimeSpan.FromSeconds(300.0 / 60.0);

        /// <summary>How long a ping request waits for its result. The mod queues a request behind a ping
        /// already in flight for the same cockpit and abandons a ping after 600 ticks, so a request is
        /// answered within two of those; anything older was never answered.</summary>
        public static readonly TimeSpan RequestWindow = TimeSpan.FromSeconds(2 * 600.0 / 60.0 + 5);

        private readonly Dictionary<long, Dictionary<ulong, DateTime>> _viewers = new Dictionary<long, Dictionary<ulong, DateTime>>();
        private readonly Dictionary<string, Dictionary<ulong, DateTime>> _requests = new Dictionary<string, Dictionary<ulong, DateTime>>(StringComparer.Ordinal);
        private DateTime _lastPrune;

        public int ViewedBlocks { get { return _viewers.Count; } }
        public int PendingRequests { get { return _requests.Count; } }

        /// <summary>The request header a 360 ping result answers, or null when the header is not a ping
        /// result.</summary>
        public static string RequestFor(string header)
        {
            switch (header)
            {
                case "SONAR_TELEMETRY": return "SONAR_PING_REQUEST";
                case "SPACE_SONAR_TELEMETRY": return "SPACE_SONAR_PING_REQUEST";
                case "CONTAINER_360_TELEMETRY": return "CONTAINER_PING_REQUEST";
                case "GRID_360_TELEMETRY": return "GRID_PING_REQUEST";
                default: return null;
            }
        }

        public static bool IsPingResult(string header)
        {
            return RequestFor(header) != null;
        }

        /// <summary>Records a packet <paramref name="steamId"/> sent about <paramref name="blockId"/>.</summary>
        public void Observe(string header, long blockId, ulong steamId, DateTime utc)
        {
            if (string.IsNullOrEmpty(header) || blockId == 0 || steamId == 0) return;
            Dictionary<ulong, DateTime> viewers;
            if (!_viewers.TryGetValue(blockId, out viewers)) _viewers[blockId] = viewers = new Dictionary<ulong, DateTime>();
            viewers[steamId] = utc;
            if (header.EndsWith("_PING_REQUEST", StringComparison.Ordinal))
            {
                string key = header + ":" + blockId;
                Dictionary<ulong, DateTime> askers;
                if (!_requests.TryGetValue(key, out askers)) _requests[key] = askers = new Dictionary<ulong, DateTime>();
                askers[steamId] = utc;
            }
            if (utc - _lastPrune > ViewerWindow) Prune(utc);
        }

        /// <summary>Adds the players who should receive a packet with <paramref name="header"/> about
        /// <paramref name="blockId"/> to <paramref name="into"/>. A ping result answers, and so clears,
        /// the requests it was for; with no request left, it goes to the cockpit's viewers like any other
        /// packet (a result that arrives after the mod gave up on its ping).</summary>
        public void Recipients(string header, long blockId, DateTime utc, ICollection<ulong> into)
        {
            if (into == null || string.IsNullOrEmpty(header) || blockId == 0) return;
            string request = RequestFor(header);
            if (request != null)
            {
                string key = request + ":" + blockId;
                Dictionary<ulong, DateTime> askers;
                if (_requests.TryGetValue(key, out askers))
                {
                    _requests.Remove(key);
                    int before = into.Count;
                    foreach (KeyValuePair<ulong, DateTime> kv in askers)
                        if (utc - kv.Value <= RequestWindow) into.Add(kv.Key);
                    if (into.Count > before) return;
                }
            }
            Dictionary<ulong, DateTime> viewers;
            if (!_viewers.TryGetValue(blockId, out viewers)) return;
            foreach (KeyValuePair<ulong, DateTime> kv in viewers)
                if (utc - kv.Value <= ViewerWindow) into.Add(kv.Key);
        }

        /// <summary>Forgets viewers and requests past their windows.</summary>
        public void Prune(DateTime utc)
        {
            _lastPrune = utc;
            PruneMap(_viewers, utc, ViewerWindow);
            PruneMap(_requests, utc, RequestWindow);
        }

        private static void PruneMap<TKey>(Dictionary<TKey, Dictionary<ulong, DateTime>> map, DateTime utc, TimeSpan window)
        {
            List<TKey> emptied = null;
            foreach (KeyValuePair<TKey, Dictionary<ulong, DateTime>> kv in map)
            {
                List<ulong> stale = null;
                foreach (KeyValuePair<ulong, DateTime> e in kv.Value)
                    if (utc - e.Value > window) (stale ?? (stale = new List<ulong>())).Add(e.Key);
                if (stale != null) foreach (ulong s in stale) kv.Value.Remove(s);
                if (kv.Value.Count == 0) (emptied ?? (emptied = new List<TKey>())).Add(kv.Key);
            }
            if (emptied != null) foreach (TKey k in emptied) map.Remove(k);
        }

        /// <summary>Reads <c>HEADER:blockId:</c> off the front of a mod packet. The header is ASCII
        /// capitals, digits and underscores; anything else is not the mod's and is left alone.</summary>
        public static bool TryParseHeader(byte[] data, out string header, out long blockId)
        {
            header = null;
            blockId = 0;
            if (data == null || data.Length < 4) return false;
            int limit = Math.Min(data.Length, 64);
            int colon = -1;
            for (int i = 0; i < limit; i++)
            {
                byte b = data[i];
                if (b == (byte)':') { colon = i; break; }
                bool ok = (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'_';
                if (!ok) return false;
            }
            if (colon <= 0) return false;
            long value = 0;
            bool negative = false;
            int digits = 0;
            int j = colon + 1;
            if (j < data.Length && data[j] == (byte)'-') { negative = true; j++; }
            for (; j < data.Length && j < colon + 22; j++)
            {
                byte b = data[j];
                if (b == (byte)':') break;
                if (b < (byte)'0' || b > (byte)'9') return false;
                value = unchecked(value * 10 + (b - (byte)'0'));
                digits++;
            }
            if (digits == 0 || j >= data.Length || data[j] != (byte)':') return false;
            char[] chars = new char[colon];
            for (int i = 0; i < colon; i++) chars[i] = (char)data[i];
            header = new string(chars);
            blockId = negative ? -value : value;
            return blockId != 0;
        }
    }
}
