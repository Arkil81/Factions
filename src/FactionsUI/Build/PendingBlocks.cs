using System;
using System.Collections.Generic;

namespace FactionsUI.Build;

/// <summary>A grid cell, in the grid's integer coordinates.</summary>
internal struct BlockCell : IEquatable<BlockCell>
{
    public readonly int X, Y, Z;

    public BlockCell(int x, int y, int z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public bool Equals(BlockCell other) => X == other.X && Y == other.Y && Z == other.Z;
    public override bool Equals(object obj) => obj is BlockCell other && Equals(other);
    public override int GetHashCode() => (X * 397 ^ Y) * 397 ^ Z;
    public override string ToString() => X + "," + Y + "," + Z;
}

/// <summary>One block the client asked the server to build.</summary>
internal struct PendingRequestBlock
{
    public long EntityId;
    public BlockCell Min;
    /// <summary>The definition id the block is built from, as text.</summary>
    public string Definition;
    /// <summary>The component placing it consumes (its first component), or null when placement
    /// takes nothing (creative, creative tools).</summary>
    public string Material;
}

/// <summary>A block shown as pending until the server answers for it.</summary>
internal sealed class PendingBlock
{
    public long GridId;
    public int Seq;
    public long EntityId;
    public BlockCell Min;
    public string Definition;
    public string Material;
    public double SentSeconds;
    /// <summary>Opaque per-entry state the caller attaches (render ids).</summary>
    public object Tag;
}

internal enum PendingEnd
{
    /// <summary>The server built it.</summary>
    Confirmed,
    /// <summary>A reply for a later request on the same grid arrived first, or the reply for its own
    /// request built other blocks only: the server dropped it without saying so.</summary>
    Superseded,
    /// <summary>The server's "nothing built" notice for its request.</summary>
    Refused,
    TimedOut,
    /// <summary>The grid closed, or the session ended.</summary>
    Gone,
    /// <summary>A different block now holds the cell.</summary>
    CellTaken,
}

internal enum AdmitResult
{
    /// <summary>Every block of the request is now pending.</summary>
    Admitted,
    /// <summary>Some blocks were already pending in their cell; the rest are pending.</summary>
    PartlyDuplicate,
    /// <summary>Every cell already holds a pending block.</summary>
    Duplicate,
    /// <summary>The inventory, less what pending blocks already committed, cannot pay for it.</summary>
    NoMaterials,
    /// <summary>The ledger is full.</summary>
    Full,
}

/// <summary>
/// The client's ledger of blocks it asked the server to build and has not heard back about.
/// SE-free: the caller supplies the grid's answers and the clock.
///
/// <para><b>Ending an entry.</b> Requests and their replies are reliable and in order per grid, so
/// any reply for request N also answers every older request on that grid still pending: those
/// were dropped by the server without a notice. A "nothing built" notice carries no ids and ends
/// the oldest pending request on its grid. Anything unanswered ends at <see cref="TimeoutSeconds"/>.</para>
///
/// <para><b>Materials.</b> Survival placement takes one of the block's first component from the
/// builder, and the client's inventory does not drop until the server has built it. A request is
/// admitted only while the inventory covers it on top of every pending block taking the same
/// component; a click beyond that would be dropped by the server.</para>
/// </summary>
internal sealed class PendingBlocks
{
    public const double TimeoutSeconds = 30.0;
    public const int Capacity = 256;

    private readonly List<PendingBlock> _items = new List<PendingBlock>();
    private int _nextSeq = 1;

    public IReadOnlyList<PendingBlock> Items => _items;
    public int Count => _items.Count;

    /// <summary>Admits a request of <paramref name="blocks"/> on <paramref name="gridId"/>.
    /// <paramref name="available"/> answers how much of a component the builder holds.</summary>
    public AdmitResult Admit(long gridId, IList<PendingRequestBlock> blocks, double now,
        Func<string, double> available, List<PendingBlock> admitted)
    {
        admitted.Clear();
        if (blocks == null || blocks.Count == 0) return AdmitResult.Duplicate;

        var fresh = new List<PendingRequestBlock>(blocks.Count);
        foreach (PendingRequestBlock b in blocks)
            if (!IsPending(gridId, b.Min) && !ContainsCell(fresh, b.Min)) fresh.Add(b);
        if (fresh.Count == 0) return AdmitResult.Duplicate;
        if (_items.Count + fresh.Count > Capacity) return AdmitResult.Full;

        if (available != null)
        {
            var need = new Dictionary<string, int>();
            foreach (PendingRequestBlock b in blocks)
            {
                if (b.Material == null) continue;
                need.TryGetValue(b.Material, out int n);
                need[b.Material] = n + 1;
            }
            foreach (KeyValuePair<string, int> kv in need)
                if (available(kv.Key) - Committed(kv.Key) < kv.Value) return AdmitResult.NoMaterials;
        }

        int seq = _nextSeq++;
        foreach (PendingRequestBlock b in fresh)
        {
            var p = new PendingBlock
            {
                GridId = gridId,
                Seq = seq,
                EntityId = b.EntityId,
                Min = b.Min,
                Definition = b.Definition,
                Material = b.Material,
                SentSeconds = now,
            };
            _items.Add(p);
            admitted.Add(p);
        }
        return fresh.Count == blocks.Count ? AdmitResult.Admitted : AdmitResult.PartlyDuplicate;
    }

    /// <summary>The server's broadcast of blocks built on <paramref name="gridId"/>. Entries whose
    /// EntityId is among <paramref name="builtIds"/> are confirmed; every other entry of the same or
    /// an older request on that grid is superseded. Ids of blocks this client did not ask for match
    /// nothing and end nothing.</summary>
    public void OnBuilt(long gridId, ICollection<long> builtIds, List<KeyValuePair<PendingBlock, PendingEnd>> ended)
    {
        int newest = 0;
        foreach (PendingBlock p in _items)
            if (p.GridId == gridId && builtIds.Contains(p.EntityId) && p.Seq > newest) newest = p.Seq;
        if (newest == 0) return;
        for (int i = 0; i < _items.Count; i++)
        {
            PendingBlock p = _items[i];
            if (p.GridId != gridId || p.Seq > newest) continue;
            End(i--, builtIds.Contains(p.EntityId) ? PendingEnd.Confirmed : PendingEnd.Superseded, ended);
        }
    }

    /// <summary>A block appeared in <paramref name="p"/>'s cell. Its own definition confirms it and
    /// supersedes older requests on the grid; any other block ends it alone.</summary>
    public void OnCellFilled(PendingBlock p, string definitionInCell, List<KeyValuePair<PendingBlock, PendingEnd>> ended)
    {
        int index = _items.IndexOf(p);
        if (index < 0) return;
        if (!string.Equals(definitionInCell, p.Definition, StringComparison.Ordinal))
        {
            End(index, PendingEnd.CellTaken, ended);
            return;
        }
        End(index, PendingEnd.Confirmed, ended);
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].GridId == p.GridId && _items[i].Seq < p.Seq) End(i--, PendingEnd.Superseded, ended);
    }

    /// <summary>The server built nothing of the oldest pending request on <paramref name="gridId"/>.</summary>
    public void OnRefused(long gridId, List<KeyValuePair<PendingBlock, PendingEnd>> ended)
    {
        int oldest = int.MaxValue;
        foreach (PendingBlock p in _items)
            if (p.GridId == gridId && p.Seq < oldest) oldest = p.Seq;
        if (oldest == int.MaxValue) return;
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].GridId == gridId && _items[i].Seq == oldest) End(i--, PendingEnd.Refused, ended);
    }

    public void Expire(double now, List<KeyValuePair<PendingBlock, PendingEnd>> ended)
    {
        for (int i = 0; i < _items.Count; i++)
            if (now - _items[i].SentSeconds >= TimeoutSeconds) End(i--, PendingEnd.TimedOut, ended);
    }

    public void OnGridGone(long gridId, List<KeyValuePair<PendingBlock, PendingEnd>> ended)
    {
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].GridId == gridId) End(i--, PendingEnd.Gone, ended);
    }

    public void Clear(List<KeyValuePair<PendingBlock, PendingEnd>> ended)
    {
        while (_items.Count > 0) End(_items.Count - 1, PendingEnd.Gone, ended);
    }

    /// <summary>How much of <paramref name="material"/> pending blocks will take once built.</summary>
    public int Committed(string material)
    {
        int n = 0;
        foreach (PendingBlock p in _items)
            if (string.Equals(p.Material, material, StringComparison.Ordinal)) n++;
        return n;
    }

    /// <summary>Whether any of <paramref name="ids"/> is a pending block on <paramref name="gridId"/>:
    /// the server's reply is for blocks this client already showed.</summary>
    public bool AnyPending(long gridId, ICollection<long> ids)
    {
        foreach (PendingBlock p in _items)
            if (p.GridId == gridId && ids.Contains(p.EntityId)) return true;
        return false;
    }

    public bool IsPending(long gridId, BlockCell cell)
    {
        foreach (PendingBlock p in _items)
            if (p.GridId == gridId && p.Min.Equals(cell)) return true;
        return false;
    }

    private void End(int index, PendingEnd how, List<KeyValuePair<PendingBlock, PendingEnd>> ended)
    {
        PendingBlock p = _items[index];
        _items.RemoveAt(index);
        ended?.Add(new KeyValuePair<PendingBlock, PendingEnd>(p, how));
    }

    private static bool ContainsCell(List<PendingRequestBlock> list, BlockCell cell)
    {
        foreach (PendingRequestBlock b in list)
            if (b.Min.Equals(cell)) return true;
        return false;
    }
}
