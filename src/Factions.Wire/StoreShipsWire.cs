using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Factions.Wire
{
    /// <summary>Where a hull on sale was designed. Resolved on the server, which holds the capture
    /// manifest and the definition's mod context; the client would see neither for a capture.</summary>
    public enum WireDesignOrigin : byte
    {
        Unknown = 0,
        /// <summary>A prefab shipped with the game.</summary>
        BaseGame = 1,
        /// <summary>A prefab from a mod; <see cref="WireStoreShip.OriginName"/> names the mod.</summary>
        Mod = 2,
        /// <summary>A hull a player scanned in; <see cref="WireStoreShip.OriginName"/> names them.</summary>
        PlayerDesign = 3,
    }

    /// <summary>The group a block is counted under in a hull's bill. The first group a block's
    /// definition matches, in the order the server tests them, wins; that order is the host's
    /// classifier, not this enum's.</summary>
    public enum WireBlockCategory : byte
    {
        Other = 0,
        Armor = 1,
        Thrusters = 2,
        Gyroscopes = 3,
        Weapons = 4,
        Power = 5,
        Cargo = 6,
        Gas = 7,
        Production = 8,
        Tools = 9,
        Control = 10,
        Conveyors = 11,
    }

    /// <summary>One grid offer in one store block, with everything the Ships tab's list and details
    /// show. SE's own generated offers and Factions shelf hulls have the same shape.</summary>
    public struct WireStoreShip
    {
        /// <summary>The <c>MyStoreItem.Id</c> a purchase is made with. A store refresh reallocates
        /// it, so a buy against a stale snapshot fails in SE and the window asks again.</summary>
        public long StoreItemId;
        public string PrefabId;
        /// <summary>The name to show: the definition's display name, or a capture's grid name.</summary>
        public string Label;
        /// <summary>What this player pays for one, after SE's friendly discount.</summary>
        public long Price;
        public int Count;
        public string SellerTag;
        public string SellerName;
        public int Pcu;
        public int Blocks;
        /// <summary>"Large" or "Small"; empty when the catalogue does not know the prefab.</summary>
        public string GridSize;
        public long CargoLiters;
        public double Dps;
        /// <summary>The thruster kinds the hull mounts, as the shipyard window shows them.</summary>
        public string Propulsion;
        /// <summary>A <see cref="WireDesignOrigin"/>.</summary>
        public byte Origin;
        /// <summary>The mod's name, or the designer's; empty for the base game.</summary>
        public string OriginName;
        /// <summary>The designer's faction when the design was scanned in; empty otherwise.</summary>
        public string DesignerFactionTag;
        /// <summary>When the design was scanned in, UTC ticks; 0 for a prefab.</summary>
        public long DesignedUtcTicks;
        /// <summary>The design this is a version of; empty for an original.</summary>
        public string Family;
        /// <summary>Version within <see cref="Family"/>, from 2; 0 for an original.</summary>
        public int Version;
    }

    /// <summary>A store block's grid offers, the answer to <c>StoreShipsRequest</c>.</summary>
    public struct WireStoreShips
    {
        public long StoreBlockId;
        public bool Ok;
        /// <summary>Why there is no list, for the window to show; empty when <see cref="Ok"/>.</summary>
        public string Reason;
        public WireStoreShip[] Ships;
    }

    /// <summary>One component in a hull's bill.</summary>
    public struct WireShipComponent
    {
        /// <summary>The component's subtype id, for the client's own definition and icon.</summary>
        public string Subtype;
        /// <summary>The server's display name, for a component the client has no definition for.</summary>
        public string Label;
        public long Count;
    }

    public struct WireBlockCategoryCount
    {
        /// <summary>A <see cref="WireBlockCategory"/>.</summary>
        public byte Category;
        public int Count;
    }

    /// <summary>One offer's bill and blueprint, the answer to <c>StoreShipDetailRequest</c>. The
    /// blueprint itself follows as <see cref="BlueprintChunks"/> <c>StoreShipBlueprintChunk</c>
    /// messages, none when the client said it already holds <see cref="BlueprintHash"/>.</summary>
    public struct WireStoreShipDetail
    {
        public long StoreBlockId;
        public long StoreItemId;
        public string PrefabId;
        public bool Ok;
        public string Reason;
        /// <summary>Most numerous first.</summary>
        public WireShipComponent[] Components;
        /// <summary>Most numerous first; a category with no blocks is not sent.</summary>
        public WireBlockCategoryCount[] Categories;
        /// <summary><see cref="FactionsWire.BlueprintHash"/> of the compressed blueprint; empty when
        /// the server could not serialise one, and then no chunks follow.</summary>
        public string BlueprintHash;
        /// <summary>Compressed length, for the window's progress line.</summary>
        public int BlueprintBytes;
        public int BlueprintChunks;
    }

    /// <summary>One piece of a compressed blueprint. Chunks of one blueprint share its hash.</summary>
    public struct WireBlueprintChunk
    {
        public string Hash;
        public int Index;
        public int Count;
        public byte[] Data;
    }

    public static partial class FactionsWire
    {
        /// <summary>Bound on one store's grid offers. SE's generated stores list a handful.</summary>
        public const int MaxStoreShips = 128;
        /// <summary>Bound on a bill's distinct components.</summary>
        public const int MaxShipComponents = 256;
        /// <summary>Each chunk's payload. SE caps no reliable mod message, but the transport under it
        /// is Steam's or EOS's, so the blueprint travels in pieces well under either's limits.</summary>
        public const int BlueprintChunkBytes = 60 * 1024;
        /// <summary>Bound on one blueprint's chunks: 30 MB compressed, far past any hull on sale.</summary>
        public const int MaxBlueprintChunks = 512;
        /// <summary>Bound on a blueprint after inflating, so a hostile stream cannot exhaust memory.</summary>
        public const int MaxBlueprintInflatedBytes = 128 * 1024 * 1024;
        private const int MaxStoreText = 256;
        private const int MaxBlueprintHashLength = 64;

        // ---- Store ships -----------------------------------------------------------------------

        public static byte[] WriteStoreShipsRequest(long storeBlockId)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.StoreShipsRequest);
                w.Write(storeBlockId);
                return ms.ToArray();
            }
        }

        public static bool TryReadStoreShipsRequest(byte[] data, out long storeBlockId)
        {
            storeBlockId = 0;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.StoreShipsRequest) return false;
                    storeBlockId = r.ReadInt64();
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteStoreShips(WireStoreShips s)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.StoreShipsSnapshot);
                w.Write(s.StoreBlockId);
                w.Write(s.Ok);
                w.Write(Cap(s.Reason));
                int count = s.Ships == null ? 0 : Math.Min(s.Ships.Length, MaxStoreShips);
                w.Write(count);
                for (int i = 0; i < count; i++)
                {
                    int row = WireFrame.Begin(w);
                    WireStoreShip x = s.Ships[i];
                    w.Write(x.StoreItemId);
                    w.Write(Cap(x.PrefabId));
                    w.Write(Cap(x.Label));
                    w.Write(x.Price);
                    w.Write(x.Count);
                    w.Write(Cap(x.SellerTag));
                    w.Write(Cap(x.SellerName));
                    w.Write(x.Pcu);
                    w.Write(x.Blocks);
                    w.Write(Cap(x.GridSize));
                    w.Write(x.CargoLiters);
                    w.Write(x.Dps);
                    w.Write(Cap(x.Propulsion));
                    w.Write(x.Origin);
                    w.Write(Cap(x.OriginName));
                    w.Write(Cap(x.DesignerFactionTag));
                    w.Write(x.DesignedUtcTicks);
                    w.Write(Cap(x.Family));
                    w.Write(x.Version);
                    WireFrame.End(w, row);
                }
                return ms.ToArray();
            }
        }

        public static bool TryReadStoreShips(byte[] data, out WireStoreShips s)
        {
            s = new WireStoreShips();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.StoreShipsSnapshot) return false;
                    var x = new WireStoreShips();
                    x.StoreBlockId = r.ReadInt64();
                    x.Ok = r.ReadBoolean();
                    x.Reason = r.ReadString();
                    int count = r.ReadInt32();
                    if (count < 0 || count > MaxStoreShips) return false;
                    x.Ships = new WireStoreShip[count];
                    for (int i = 0; i < count; i++)
                    {
                        r.Enter();
                        var e = new WireStoreShip();
                        e.StoreItemId = r.ReadInt64();
                        e.PrefabId = r.ReadString();
                        e.Label = r.ReadString();
                        e.Price = r.ReadInt64();
                        e.Count = r.ReadInt32();
                        e.SellerTag = r.ReadString();
                        e.SellerName = r.ReadString();
                        e.Pcu = r.ReadInt32();
                        e.Blocks = r.ReadInt32();
                        e.GridSize = r.ReadString();
                        e.CargoLiters = r.ReadInt64();
                        e.Dps = r.ReadDouble();
                        e.Propulsion = r.ReadString();
                        e.Origin = r.ReadByte();
                        e.OriginName = r.ReadString();
                        e.DesignerFactionTag = r.ReadString();
                        e.DesignedUtcTicks = r.ReadInt64();
                        e.Family = r.ReadString();
                        e.Version = r.ReadInt32();
                        r.Leave();
                        x.Ships[i] = e;
                    }
                    s = x;
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary><paramref name="haveBlueprintHash"/> is the hash of the blueprint the client
        /// already holds for this offer's prefab, or empty; when it matches, no chunks are sent.</summary>
        public static byte[] WriteStoreShipDetailRequest(long storeBlockId, long storeItemId, string haveBlueprintHash)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.StoreShipDetailRequest);
                w.Write(storeBlockId);
                w.Write(storeItemId);
                w.Write(haveBlueprintHash ?? "");
                return ms.ToArray();
            }
        }

        public static bool TryReadStoreShipDetailRequest(byte[] data, out long storeBlockId, out long storeItemId,
            out string haveBlueprintHash)
        {
            storeBlockId = 0;
            storeItemId = 0;
            haveBlueprintHash = null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.StoreShipDetailRequest) return false;
                    storeBlockId = r.ReadInt64();
                    storeItemId = r.ReadInt64();
                    string have = r.ReadString();
                    if (have.Length > MaxBlueprintHashLength) return false;
                    haveBlueprintHash = have;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteStoreShipDetail(WireStoreShipDetail d)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.StoreShipDetail);
                w.Write(d.StoreBlockId);
                w.Write(d.StoreItemId);
                w.Write(Cap(d.PrefabId));
                w.Write(d.Ok);
                w.Write(Cap(d.Reason));
                int components = d.Components == null ? 0 : Math.Min(d.Components.Length, MaxShipComponents);
                w.Write(components);
                for (int i = 0; i < components; i++)
                {
                    int row = WireFrame.Begin(w);
                    w.Write(Cap(d.Components[i].Subtype));
                    w.Write(Cap(d.Components[i].Label));
                    w.Write(d.Components[i].Count);
                    WireFrame.End(w, row);
                }
                int categories = d.Categories == null ? 0 : Math.Min(d.Categories.Length, 256);
                w.Write(categories);
                for (int i = 0; i < categories; i++)
                {
                    int row = WireFrame.Begin(w);
                    w.Write(d.Categories[i].Category);
                    w.Write(d.Categories[i].Count);
                    WireFrame.End(w, row);
                }
                w.Write(d.BlueprintHash ?? "");
                w.Write(d.BlueprintBytes);
                w.Write(d.BlueprintChunks);
                return ms.ToArray();
            }
        }

        public static bool TryReadStoreShipDetail(byte[] data, out WireStoreShipDetail d)
        {
            d = new WireStoreShipDetail();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.StoreShipDetail) return false;
                    var x = new WireStoreShipDetail();
                    x.StoreBlockId = r.ReadInt64();
                    x.StoreItemId = r.ReadInt64();
                    x.PrefabId = r.ReadString();
                    x.Ok = r.ReadBoolean();
                    x.Reason = r.ReadString();
                    int components = r.ReadInt32();
                    if (components < 0 || components > MaxShipComponents) return false;
                    x.Components = new WireShipComponent[components];
                    for (int i = 0; i < components; i++)
                    {
                        r.Enter();
                        x.Components[i].Subtype = r.ReadString();
                        x.Components[i].Label = r.ReadString();
                        x.Components[i].Count = r.ReadInt64();
                        r.Leave();
                    }
                    int categories = r.ReadInt32();
                    if (categories < 0 || categories > 256) return false;
                    x.Categories = new WireBlockCategoryCount[categories];
                    for (int i = 0; i < categories; i++)
                    {
                        r.Enter();
                        x.Categories[i].Category = r.ReadByte();
                        x.Categories[i].Count = r.ReadInt32();
                        r.Leave();
                    }
                    x.BlueprintHash = r.ReadString();
                    if (x.BlueprintHash.Length > MaxBlueprintHashLength) return false;
                    x.BlueprintBytes = r.ReadInt32();
                    x.BlueprintChunks = r.ReadInt32();
                    if (x.BlueprintChunks < 0 || x.BlueprintChunks > MaxBlueprintChunks) return false;
                    d = x;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteBlueprintChunk(WireBlueprintChunk c)
        {
            return WriteChunk(WireMessageKind.StoreShipBlueprintChunk, c);
        }

        /// <summary>One chunk of a blueprint the client is publishing (FAC-438): the same shape as a
        /// store blueprint's chunk, under its own kind.</summary>
        public static byte[] WriteBlueprintPublishChunk(WireBlueprintChunk c)
        {
            return WriteChunk(WireMessageKind.BlueprintPublishChunk, c);
        }

        private static byte[] WriteChunk(WireMessageKind chunkKind, WireBlueprintChunk c)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, chunkKind);
                w.Write(c.Hash ?? "");
                w.Write(c.Index);
                w.Write(c.Count);
                byte[] payload = c.Data ?? new byte[0];
                w.Write(payload.Length);
                w.Write(payload);
                return ms.ToArray();
            }
        }

        public static bool TryReadBlueprintChunk(byte[] data, out WireBlueprintChunk c)
        {
            return TryReadChunk(data, WireMessageKind.StoreShipBlueprintChunk, out c);
        }

        public static bool TryReadBlueprintPublishChunk(byte[] data, out WireBlueprintChunk c)
        {
            return TryReadChunk(data, WireMessageKind.BlueprintPublishChunk, out c);
        }

        private static bool TryReadChunk(byte[] data, WireMessageKind chunkKind, out WireBlueprintChunk c)
        {
            c = new WireBlueprintChunk();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != chunkKind) return false;
                    var x = new WireBlueprintChunk();
                    x.Hash = r.ReadString();
                    if (x.Hash.Length == 0 || x.Hash.Length > MaxBlueprintHashLength) return false;
                    x.Index = r.ReadInt32();
                    x.Count = r.ReadInt32();
                    if (x.Count < 1 || x.Count > MaxBlueprintChunks || x.Index < 0 || x.Index >= x.Count) return false;
                    int length = r.ReadInt32();
                    if (length < 0 || length > BlueprintChunkBytes) return false;
                    x.Data = r.ReadBytes(length);
                    if (x.Data.Length != length) return false;
                    c = x;
                    return true;
                }
            }
            catch { return false; }
        }

        // ---- Blueprint transfer ----------------------------------------------------------------

        /// <summary>GZip of <paramref name="raw"/>, the form a blueprint travels and is hashed in.</summary>
        public static byte[] CompressBlueprint(byte[] raw)
        {
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true))
                    gz.Write(raw, 0, raw.Length);
                return ms.ToArray();
            }
        }

        /// <summary>Inflates what <see cref="CompressBlueprint"/> wrote. False for a corrupt stream or
        /// one that inflates past <paramref name="maxBytes"/>.</summary>
        public static bool TryInflateBlueprint(byte[] compressed, int maxBytes, out byte[] raw)
        {
            raw = null;
            if (compressed == null) return false;
            try
            {
                using (var input = new MemoryStream(compressed))
                using (var gz = new GZipStream(input, CompressionMode.Decompress))
                using (var output = new MemoryStream())
                {
                    var buffer = new byte[16 * 1024];
                    int read;
                    while ((read = gz.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (output.Length + read > maxBytes) return false;
                        output.Write(buffer, 0, read);
                    }
                    raw = output.ToArray();
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>The cache key a client keeps a blueprint under: the first 16 bytes of the
        /// SHA-256 of its compressed form, as lowercase hex.</summary>
        public static string BlueprintHash(byte[] compressed)
        {
            using (var sha = SHA256.Create())
            {
                byte[] digest = sha.ComputeHash(compressed ?? new byte[0]);
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++) sb.Append(digest[i].ToString("x2"));
                return sb.ToString();
            }
        }

        /// <summary><paramref name="compressed"/> cut into <see cref="BlueprintChunkBytes"/> pieces,
        /// ready to send. Null when it would take more than <see cref="MaxBlueprintChunks"/>.</summary>
        public static List<WireBlueprintChunk> SplitBlueprint(byte[] compressed, string hash)
        {
            int count = Math.Max(1, (compressed.Length + BlueprintChunkBytes - 1) / BlueprintChunkBytes);
            if (count > MaxBlueprintChunks) return null;
            var chunks = new List<WireBlueprintChunk>(count);
            for (int i = 0; i < count; i++)
            {
                int offset = i * BlueprintChunkBytes;
                int length = Math.Min(BlueprintChunkBytes, compressed.Length - offset);
                var data = new byte[Math.Max(0, length)];
                if (length > 0) Buffer.BlockCopy(compressed, offset, data, 0, length);
                chunks.Add(new WireBlueprintChunk { Hash = hash, Index = i, Count = count, Data = data });
            }
            return chunks;
        }

        private static string Cap(string s)
        {
            if (s == null) return "";
            return s.Length <= MaxStoreText ? s : s.Substring(0, MaxStoreText);
        }
    }

    /// <summary>
    /// A hull's bill as the server walks its blocks: components summed by subtype, blocks counted
    /// by category. Both lists come out most numerous first, ties broken by name, so the same hull
    /// always produces the same bytes.
    /// </summary>
    public sealed class ShipBillBuilder
    {
        private sealed class Row
        {
            public string Label;
            public long Count;
        }

        private readonly Dictionary<string, Row> _components = new Dictionary<string, Row>(StringComparer.Ordinal);
        private readonly int[] _categories = new int[256];

        public int Blocks { get; private set; }

        public void AddBlock(WireBlockCategory category)
        {
            _categories[(byte)category]++;
            Blocks++;
        }

        public void AddComponent(string subtype, string label, long count)
        {
            if (string.IsNullOrEmpty(subtype) || count <= 0) return;
            Row row;
            if (!_components.TryGetValue(subtype, out row))
            {
                row = new Row { Label = string.IsNullOrEmpty(label) ? subtype : label };
                _components[subtype] = row;
            }
            row.Count += count;
        }

        public WireShipComponent[] Components()
        {
            var rows = new List<WireShipComponent>(_components.Count);
            foreach (KeyValuePair<string, Row> kv in _components)
                rows.Add(new WireShipComponent { Subtype = kv.Key, Label = kv.Value.Label, Count = kv.Value.Count });
            rows.Sort((a, b) =>
            {
                int byCount = b.Count.CompareTo(a.Count);
                return byCount != 0 ? byCount : string.CompareOrdinal(a.Subtype, b.Subtype);
            });
            return rows.ToArray();
        }

        public WireBlockCategoryCount[] Categories()
        {
            var rows = new List<WireBlockCategoryCount>();
            for (int i = 0; i < _categories.Length; i++)
                if (_categories[i] > 0) rows.Add(new WireBlockCategoryCount { Category = (byte)i, Count = _categories[i] });
            rows.Sort((a, b) =>
            {
                int byCount = b.Count.CompareTo(a.Count);
                return byCount != 0 ? byCount : a.Category.CompareTo(b.Category);
            });
            return rows.ToArray();
        }
    }

    /// <summary>
    /// Collects a blueprint's chunks on the client. Chunks may arrive for several blueprints at
    /// once, when the player clicks through offers faster than they download; each is kept under its
    /// hash until it is whole, and the oldest incomplete one is dropped past
    /// <see cref="MaxInFlight"/>. A completed blueprint is checked against its hash before it is
    /// handed back, so a mixed-up or truncated transfer is never rendered.
    /// </summary>
    public sealed class BlueprintChunkAssembler
    {
        public const int MaxInFlight = 4;

        private sealed class Pending
        {
            public byte[][] Parts;
            public int Received;
        }

        private readonly Dictionary<string, Pending> _pending = new Dictionary<string, Pending>(StringComparer.Ordinal);
        private readonly List<string> _order = new List<string>();

        /// <summary>How many chunks of <paramref name="hash"/> have arrived, and of how many.</summary>
        public bool TryProgress(string hash, out int received, out int count)
        {
            received = 0;
            count = 0;
            Pending p;
            if (hash == null || !_pending.TryGetValue(hash, out p)) return false;
            received = p.Received;
            count = p.Parts.Length;
            return true;
        }

        /// <summary>Takes one chunk. True, with the compressed blueprint, when it completes one whose
        /// bytes hash to its name. A chunk that disagrees with earlier ones on the count restarts
        /// that blueprint; a completed one that fails its hash is discarded.</summary>
        public bool Add(WireBlueprintChunk chunk, out byte[] compressed)
        {
            compressed = null;
            if (string.IsNullOrEmpty(chunk.Hash) || chunk.Count < 1 || chunk.Index < 0 || chunk.Index >= chunk.Count
                || chunk.Data == null) return false;

            Pending p;
            if (!_pending.TryGetValue(chunk.Hash, out p) || p.Parts.Length != chunk.Count)
            {
                Forget(chunk.Hash);
                while (_order.Count >= MaxInFlight) Forget(_order[0]);
                p = new Pending { Parts = new byte[chunk.Count][] };
                _pending[chunk.Hash] = p;
                _order.Add(chunk.Hash);
            }

            if (p.Parts[chunk.Index] == null)
            {
                p.Parts[chunk.Index] = chunk.Data;
                p.Received++;
            }
            if (p.Received < p.Parts.Length) return false;

            Forget(chunk.Hash);
            int total = 0;
            for (int i = 0; i < p.Parts.Length; i++) total += p.Parts[i].Length;
            var whole = new byte[total];
            int at = 0;
            for (int i = 0; i < p.Parts.Length; i++)
            {
                Buffer.BlockCopy(p.Parts[i], 0, whole, at, p.Parts[i].Length);
                at += p.Parts[i].Length;
            }
            if (!string.Equals(FactionsWire.BlueprintHash(whole), chunk.Hash, StringComparison.Ordinal)) return false;
            compressed = whole;
            return true;
        }

        private void Forget(string hash)
        {
            if (_pending.Remove(hash)) _order.Remove(hash);
        }
    }
}
