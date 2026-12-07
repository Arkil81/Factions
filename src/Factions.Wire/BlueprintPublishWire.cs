using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Factions.Wire
{
    /// <summary>A blueprint about to be published from the F10 window, sent ahead of its chunks
    /// (FAC-438). Nothing in it is authority: the server derives the design's kind from the grids it
    /// receives, applies the name and scope rules itself, and reads the author from the workshop entry
    /// when it can.</summary>
    public struct WireBlueprintPublish
    {
        /// <summary>Pairs the answer with this publish; chosen by the client.</summary>
        public int RequestId;
        public string Name;
        public bool ScopeAll;
        /// <summary>What the client read the blueprint as. The server decides from the grids and
        /// refuses a publish where the two disagree.</summary>
        public bool Station;
        /// <summary><c>Space</c> or <c>Surface</c> for a station, chosen by the player; empty for a ship.</summary>
        public string Site;
        /// <summary>The workshop item the blueprint came from; 0 for a local or cloud blueprint.</summary>
        public ulong WorkshopId;
        /// <summary>The workshop entry's author as the client read it; 0 when unknown.</summary>
        public ulong AuthorSteamId;
        public string AuthorName;
        /// <summary>The blueprint's own name in the player's list, for the log.</summary>
        public string BlueprintName;
        /// <summary><see cref="FactionsWire.BlueprintHash"/> of the compressed blueprint.</summary>
        public string Hash;
        public int CompressedBytes;
        public int Chunks;
    }

    /// <summary>The server's answer to a publish: registered or refused, in one sentence.</summary>
    public struct WireBlueprintPublishResult
    {
        public int RequestId;
        public bool Ok;
        public string Message;
        /// <summary>The id the design was registered under; empty when refused.</summary>
        public string PrefabId;
    }

    public static partial class FactionsWire
    {
        /// <summary>Bound on a published blueprint's compressed size. A design at the 5,000-block
        /// capture cap compresses to well under a megabyte; the bound is what the server holds in
        /// memory per uploading player.</summary>
        public const int MaxPublishCompressedBytes = 8 * 1024 * 1024;
        /// <summary>The chunk count <see cref="MaxPublishCompressedBytes"/> takes.</summary>
        public const int MaxPublishChunks = (MaxPublishCompressedBytes + BlueprintChunkBytes - 1) / BlueprintChunkBytes;
        /// <summary>Bound on a published blueprint after inflating.</summary>
        public const int MaxPublishInflatedBytes = 64 * 1024 * 1024;
        public const string SiteSpace = "Space";
        public const string SiteSurface = "Surface";
        private const int MaxPublishText = 256;
        private const int MaxPublishMessage = 2048;

        /// <summary>The number of chunks <paramref name="compressedBytes"/> is split into by
        /// <see cref="SplitBlueprint"/>.</summary>
        public static int ChunkCountFor(int compressedBytes)
        {
            return Math.Max(1, (compressedBytes + BlueprintChunkBytes - 1) / BlueprintChunkBytes);
        }

        /// <summary><paramref name="site"/> as one of the two site words, or null for anything else.</summary>
        public static string NormalizeSite(string site)
        {
            if (string.Equals(site, SiteSpace, StringComparison.OrdinalIgnoreCase)) return SiteSpace;
            if (string.Equals(site, SiteSurface, StringComparison.OrdinalIgnoreCase)) return SiteSurface;
            return null;
        }

        public static byte[] WriteBlueprintPublishBegin(WireBlueprintPublish b)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.BlueprintPublishBegin);
                w.Write(b.RequestId);
                w.Write(CapPublish(b.Name));
                w.Write(b.ScopeAll);
                w.Write(b.Station);
                w.Write(CapPublish(b.Site));
                w.Write(b.WorkshopId);
                w.Write(b.AuthorSteamId);
                w.Write(CapPublish(b.AuthorName));
                w.Write(CapPublish(b.BlueprintName));
                w.Write(CapPublish(b.Hash));
                w.Write(b.CompressedBytes);
                w.Write(b.Chunks);
                return ms.ToArray();
            }
        }

        public static bool TryReadBlueprintPublishBegin(byte[] data, out WireBlueprintPublish b)
        {
            b = new WireBlueprintPublish();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.BlueprintPublishBegin) return false;
                    var x = new WireBlueprintPublish();
                    x.RequestId = r.ReadInt32();
                    x.Name = r.ReadString();
                    x.ScopeAll = r.ReadBoolean();
                    x.Station = r.ReadBoolean();
                    x.Site = r.ReadString();
                    x.WorkshopId = r.ReadUInt64();
                    x.AuthorSteamId = r.ReadUInt64();
                    x.AuthorName = r.ReadString();
                    x.BlueprintName = r.ReadString();
                    x.Hash = r.ReadString();
                    x.CompressedBytes = r.ReadInt32();
                    x.Chunks = r.ReadInt32();
                    if (x.Name.Length > MaxPublishText || x.Site.Length > MaxPublishText
                        || x.AuthorName.Length > MaxPublishText || x.BlueprintName.Length > MaxPublishText
                        || x.Hash.Length > MaxBlueprintHashLength)
                        return false;
                    b = x;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteBlueprintPublishResult(WireBlueprintPublishResult res)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.BlueprintPublishResult);
                w.Write(res.RequestId);
                w.Write(res.Ok);
                string message = res.Message ?? "";
                w.Write(message.Length <= MaxPublishMessage ? message : message.Substring(0, MaxPublishMessage));
                w.Write(CapPublish(res.PrefabId));
                return ms.ToArray();
            }
        }

        public static bool TryReadBlueprintPublishResult(byte[] data, out WireBlueprintPublishResult res)
        {
            res = new WireBlueprintPublishResult();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.BlueprintPublishResult) return false;
                    var x = new WireBlueprintPublishResult();
                    x.RequestId = r.ReadInt32();
                    x.Ok = r.ReadBoolean();
                    x.Message = r.ReadString();
                    x.PrefabId = r.ReadString();
                    if (x.Message.Length > MaxPublishMessage || x.PrefabId.Length > MaxPublishText) return false;
                    res = x;
                    return true;
                }
            }
            catch { return false; }
        }

        private static string CapPublish(string s)
        {
            if (s == null) return "";
            return s.Length <= MaxPublishText ? s : s.Substring(0, MaxPublishText);
        }
    }

    /// <summary>
    /// The server's side of blueprint uploads: at most one per player, each held until its chunks
    /// are all in, then handed back whole and checked against its hash. Bounded three ways, because
    /// the bytes come from a client: a player's upload may not exceed
    /// <see cref="FactionsWire.MaxPublishCompressedBytes"/>, at most <see cref="MaxUploads"/> players
    /// upload at once, and an upload that stops arriving is dropped after
    /// <see cref="UploadTimeout"/>.
    ///
    /// <para>A player whose last blueprint is still being checked (<see cref="MarkChecking"/>) is
    /// refused a new one until <see cref="Finish"/>, so one player cannot queue checks faster than
    /// they complete.</para>
    ///
    /// <para>Not thread-safe: the server calls it from the game thread only.</para>
    /// </summary>
    public sealed class BlueprintUploadInbox
    {
        public const int MaxUploads = 8;
        public static readonly TimeSpan UploadTimeout = TimeSpan.FromSeconds(120);

        private sealed class Upload
        {
            public WireBlueprintPublish Begin;
            public byte[][] Parts;
            public int Received;
            public DateTime LastUtc;
        }

        private readonly Dictionary<ulong, Upload> _uploads = new Dictionary<ulong, Upload>();
        private readonly HashSet<ulong> _checking = new HashSet<ulong>();

        public int Count { get { return _uploads.Count; } }

        /// <summary>Starts <paramref name="steamId"/>'s upload, replacing one still arriving. Null when
        /// accepted, otherwise the sentence to answer with.</summary>
        public string Begin(ulong steamId, WireBlueprintPublish b, DateTime nowUtc)
        {
            if (_checking.Contains(steamId)) return "Your last blueprint is still being checked.";
            if (string.IsNullOrEmpty(b.Hash)) return "The blueprint arrived without its checksum.";
            if (b.CompressedBytes < 1 || b.CompressedBytes > FactionsWire.MaxPublishCompressedBytes)
                return "That blueprint is too large to publish (" + (b.CompressedBytes >> 20) + " MB compressed; the limit is "
                       + (FactionsWire.MaxPublishCompressedBytes >> 20) + " MB).";
            if (b.Chunks != FactionsWire.ChunkCountFor(b.CompressedBytes))
                return "The blueprint's size and its piece count disagree.";

            _uploads.Remove(steamId);
            if (_uploads.Count >= MaxUploads) return "The server is receiving other blueprints. Try again in a minute.";
            _uploads[steamId] = new Upload { Begin = b, Parts = new byte[b.Chunks][], LastUtc = nowUtc };
            return null;
        }

        /// <summary>Takes one chunk. True when it completes the upload: <paramref name="compressed"/>
        /// is the whole blueprint and <paramref name="begin"/> what announced it, and the upload is
        /// gone. False with a <paramref name="refusal"/> when the upload is abandoned; false with none
        /// while it is still arriving, or for a chunk that belongs to no upload.</summary>
        public bool Add(ulong steamId, WireBlueprintChunk chunk, DateTime nowUtc,
                        out WireBlueprintPublish begin, out byte[] compressed, out string refusal)
        {
            begin = new WireBlueprintPublish();
            compressed = null;
            refusal = null;
            Upload u;
            if (!_uploads.TryGetValue(steamId, out u)) return false;
            if (!string.Equals(chunk.Hash, u.Begin.Hash, StringComparison.Ordinal)) return false;

            begin = u.Begin;
            int expected = chunk.Index == u.Parts.Length - 1
                ? u.Begin.CompressedBytes - FactionsWire.BlueprintChunkBytes * (u.Parts.Length - 1)
                : FactionsWire.BlueprintChunkBytes;
            if (chunk.Count != u.Parts.Length || chunk.Index < 0 || chunk.Index >= u.Parts.Length
                || chunk.Data == null || chunk.Data.Length != expected)
            {
                _uploads.Remove(steamId);
                refusal = "The blueprint arrived damaged. Publish it again.";
                return false;
            }

            u.LastUtc = nowUtc;
            if (u.Parts[chunk.Index] == null)
            {
                u.Parts[chunk.Index] = chunk.Data;
                u.Received++;
            }
            if (u.Received < u.Parts.Length) return false;

            _uploads.Remove(steamId);
            var whole = new byte[u.Begin.CompressedBytes];
            int at = 0;
            for (int i = 0; i < u.Parts.Length; i++)
            {
                Buffer.BlockCopy(u.Parts[i], 0, whole, at, u.Parts[i].Length);
                at += u.Parts[i].Length;
            }
            if (!string.Equals(FactionsWire.BlueprintHash(whole), u.Begin.Hash, StringComparison.Ordinal))
            {
                refusal = "The blueprint arrived damaged. Publish it again.";
                return false;
            }
            compressed = whole;
            return true;
        }

        /// <summary>Drops every upload that has received nothing for <see cref="UploadTimeout"/>, and
        /// returns what each one announced, so its sender can be told.</summary>
        public List<KeyValuePair<ulong, WireBlueprintPublish>> Expire(DateTime nowUtc)
        {
            var gone = new List<KeyValuePair<ulong, WireBlueprintPublish>>();
            foreach (KeyValuePair<ulong, Upload> kv in _uploads)
                if (nowUtc - kv.Value.LastUtc > UploadTimeout)
                    gone.Add(new KeyValuePair<ulong, WireBlueprintPublish>(kv.Key, kv.Value.Begin));
            foreach (KeyValuePair<ulong, WireBlueprintPublish> kv in gone) _uploads.Remove(kv.Key);
            return gone;
        }

        /// <summary>Drops whatever <paramref name="steamId"/> was uploading, for a player who left.</summary>
        public void Forget(ulong steamId)
        {
            _uploads.Remove(steamId);
        }

        /// <summary>Marks <paramref name="steamId"/>'s completed blueprint as being checked.</summary>
        public void MarkChecking(ulong steamId) { _checking.Add(steamId); }

        public bool IsChecking(ulong steamId) { return _checking.Contains(steamId); }

        /// <summary>The check is over, whatever it found.</summary>
        public void Finish(ulong steamId) { _checking.Remove(steamId); }
    }
}
