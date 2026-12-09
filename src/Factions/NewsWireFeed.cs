using System;
using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;

namespace Factions
{
    /// <summary>
    /// The server state of the news wire (docs/news-broadcasts.md, Delivery: Wire), SE-free so it is
    /// tested without a session: which clients have the Events tab open, which clients read the wire
    /// at all, what revision of the desk each subscriber was last sent, and the one payload per desk
    /// revision that every subscriber is sent.
    ///
    /// <para><b>A reader</b> is a client that has sent any <see cref="WireMessageKind.NewsRequest"/>
    /// since its last grant. The grant alone does not say it: the server grants every feature it
    /// serves to every client of the same protocol, so a client built before the news wire is granted
    /// <see cref="WireFeatures.News"/> and shows nothing. A client that reads the wire sends its
    /// current subscription on every grant, which is what marks it.</para>
    ///
    /// <para>Game thread only, like the uplink it serves.</para>
    /// </summary>
    internal sealed class NewsWireFeed
    {
        /// <summary>The revision a missing desk is filed under: one empty snapshot, so a client that
        /// subscribes before the desk exists is told so rather than left waiting.</summary>
        public const long NoDeskRevision = -1;

        private readonly HashSet<ulong> _streaming = new HashSet<ulong>();
        private readonly HashSet<ulong> _readers = new HashSet<ulong>();

        /// <summary>Last desk revision sent to each subscriber. A subscriber with no entry is owed a
        /// snapshot now, which is how a fresh subscribe is served without waiting for a broadcast.</summary>
        private readonly Dictionary<ulong, long> _sent = new Dictionary<ulong, long>();

        private bool _hasPayload;
        private long _payloadRevision;
        private byte[] _payload;
        private int _payloadItems;

        public int SubscriberCount { get { return _streaming.Count; } }
        public int ReaderCount { get { return _readers.Count; } }

        /// <summary>Items in the payload last built by <see cref="Payload"/>.</summary>
        public int PayloadItems { get { return _payloadItems; } }

        /// <summary>A <see cref="WireMessageKind.NewsRequest"/> from <paramref name="steamId"/>.</summary>
        public void OnRequest(ulong steamId, bool stream)
        {
            _readers.Add(steamId);
            _sent.Remove(steamId);
            if (stream) _streaming.Add(steamId);
            else _streaming.Remove(steamId);
        }

        /// <summary>A new grant for <paramref name="steamId"/>: whatever client now holds the link has
        /// not said yet whether it reads the wire, or whether it wants it.</summary>
        public void OnLinked(ulong steamId)
        {
            _readers.Remove(steamId);
            _streaming.Remove(steamId);
            _sent.Remove(steamId);
        }

        public bool IsReader(ulong steamId) { return _readers.Contains(steamId); }

        public bool IsStreaming(ulong steamId) { return _streaming.Contains(steamId); }

        /// <summary>The subscribers whose last snapshot is not <paramref name="revision"/>. Records
        /// nothing: <see cref="MarkSent"/> does, once a send went out.</summary>
        public List<ulong> Due(long revision)
        {
            List<ulong> due = null;
            foreach (ulong steamId in _streaming)
            {
                long sent;
                if (_sent.TryGetValue(steamId, out sent) && sent == revision) continue;
                if (due == null) due = new List<ulong>();
                due.Add(steamId);
            }
            return due ?? new List<ulong>(0);
        }

        public void MarkSent(ulong steamId, long revision)
        {
            if (_streaming.Contains(steamId)) _sent[steamId] = revision;
        }

        /// <summary>The snapshot for <paramref name="desk"/>'s current revision, built once per
        /// revision: a broadcast is not worded per viewer, so every subscriber gets these bytes.</summary>
        public byte[] Payload(NewsDesk desk)
        {
            long revision = RevisionOf(desk);
            if (_hasPayload && _payloadRevision == revision) return _payload;
            List<WireNewsItem> items = desk != null ? ToWire(desk.NewestFirst()) : new List<WireNewsItem>(0);
            _payload = FactionsWire.WriteNewsSnapshot(items);
            _payloadItems = items.Count;
            _payloadRevision = revision;
            _hasPayload = true;
            return _payload;
        }

        public static long RevisionOf(NewsDesk desk)
        {
            return desk != null ? desk.Revision : NoDeskRevision;
        }

        /// <summary>Forgets every client not in <paramref name="onlineSteamIds"/>.</summary>
        public void Prune(ICollection<ulong> onlineSteamIds)
        {
            if (_readers.Count == 0 && _streaming.Count == 0) return;
            var stale = new HashSet<ulong>();
            foreach (ulong steamId in _readers) if (!onlineSteamIds.Contains(steamId)) stale.Add(steamId);
            foreach (ulong steamId in _streaming) if (!onlineSteamIds.Contains(steamId)) stale.Add(steamId);
            foreach (ulong steamId in stale) OnLinked(steamId);
        }

        public void Clear()
        {
            _streaming.Clear();
            _readers.Clear();
            _sent.Clear();
            _hasPayload = false;
            _payload = null;
            _payloadItems = 0;
        }

        /// <summary>The desk's items in the order given, as wire records.</summary>
        public static List<WireNewsItem> ToWire(IList<NewsItem> items)
        {
            var wire = new List<WireNewsItem>(items != null ? items.Count : 0);
            if (items == null) return wire;
            for (int i = 0; i < items.Count; i++)
                if (items[i] != null) wire.Add(ToWire(items[i]));
            return wire;
        }

        public static WireNewsItem ToWire(NewsItem item)
        {
            string[] subjects = item.Subjects ?? new string[0];
            int count = Math.Min(subjects.Length, WireNewsItem.MaxSubjects);
            var tags = new string[count];
            for (int i = 0; i < count; i++) tags[i] = subjects[i] ?? "";
            return new WireNewsItem
            {
                Id = item.Id,
                UtcTicks = item.Utc.Ticks,
                Archetype = (byte)item.Archetype,
                Stage = (byte)Math.Max(0, Math.Min(byte.MaxValue, item.Stage)),
                Priority = item.Major ? WireNewsItem.PriorityMajor : (byte)0,
                Flags = item.Claim ? WireNewsItem.FlagClaim : (byte)0,
                SourceTag = item.SourceTag ?? "",
                SourceName = item.SourceName ?? "",
                Headline = item.Headline ?? "",
                SubjectTags = tags,
            };
        }
    }
}
