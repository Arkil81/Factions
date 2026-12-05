using System;
using System.Collections.Generic;

namespace FactionsUI.Build;

/// <summary>A block's colour mask and skin, as the grid holds them. The skin is its string hash.</summary>
internal struct PaintState : IEquatable<PaintState>
{
    public float H, S, V;
    public int Skin;

    public PaintState(float h, float s, float v, int skin)
    {
        H = h;
        S = s;
        V = v;
        Skin = skin;
    }

    public bool Equals(PaintState o) => H == o.H && S == o.S && V == o.V && Skin == o.Skin;
    public override bool Equals(object obj) => obj is PaintState o && Equals(o);
    public override int GetHashCode() => ((H.GetHashCode() * 397 ^ S.GetHashCode()) * 397 ^ V.GetHashCode()) * 397 ^ Skin;
}

/// <summary>One paint operation: a colour, a skin, or both, applied over whatever the block has.</summary>
internal struct PaintLook : IEquatable<PaintLook>
{
    public bool ApplyColor;
    public float H, S, V;
    public bool ApplySkin;
    public int Skin;

    public PaintState ApplyTo(PaintState s) =>
        new PaintState(ApplyColor ? H : s.H, ApplyColor ? S : s.S, ApplyColor ? V : s.V, ApplySkin ? Skin : s.Skin);

    public bool Equals(PaintLook o) =>
        ApplyColor == o.ApplyColor && ApplySkin == o.ApplySkin
        && (!ApplyColor || (H == o.H && S == o.S && V == o.V))
        && (!ApplySkin || Skin == o.Skin);

    public override bool Equals(object obj) => obj is PaintLook o && Equals(o);
    public override int GetHashCode() => (ApplyColor ? H.GetHashCode() ^ S.GetHashCode() * 7 ^ V.GetHashCode() * 13 : 0) ^ (ApplySkin ? Skin * 31 : 1);
}

/// <summary>A block shown painted before the server has answered for it.</summary>
internal sealed class PendingPaint
{
    public long GridId;
    public BlockCell Min, Max;
    /// <summary>What the server has applied: the block before the first prediction, plus every
    /// paint broadcast for it since. Always the server's state, whoever painted.</summary>
    public PaintState Base;
    /// <summary>This client's requests for the block the server has not echoed yet, oldest first.</summary>
    public readonly List<PaintLook> Targets = new List<PaintLook>();
    public readonly List<double> Sent = new List<double>();
    /// <summary>Send time of the target the last echo matched, for the trace.</summary>
    public double MatchedSent = -1;
    /// <summary>Opaque per-entry state the caller attaches (the block).</summary>
    public object Tag;

    /// <summary>What the block should show: the server's state with every outstanding request over it.</summary>
    public PaintState Display
    {
        get
        {
            PaintState s = Base;
            foreach (PaintLook t in Targets) s = t.ApplyTo(s);
            return s;
        }
    }
}

internal enum PaintEnd
{
    /// <summary>The server echoed the last outstanding request.</summary>
    Confirmed,
    /// <summary>The server's "cannot paint" notice for this grid.</summary>
    Refused,
    TimedOut,
    /// <summary>The block or its grid went, or the session ended.</summary>
    Gone,
}

internal enum PaintPredict
{
    /// <summary>The request is now outstanding; the block should show <see cref="PendingPaint.Display"/>.</summary>
    Added,
    /// <summary>The newest outstanding request for the block is the same; SE resends while the key is held.</summary>
    Duplicate,
    /// <summary>The block already looks like this and nothing is outstanding.</summary>
    NoChange,
    Full,
}

/// <summary>
/// The paint requests the client has sent and the server has not answered for (FAC-607). SE-free.
///
/// <para>SE paints nothing on a click: it raises <c>SkinBlockRequest</c> and recolours only when the
/// server's broadcast comes back, every frame the key is held. Here each block keeps the server's state
/// (<see cref="PendingPaint.Base"/>) and this client's unanswered requests over it. A broadcast is
/// applied to the base whoever sent it; one equal to an outstanding request also drops that request
/// and every older one. The server handles one client's requests in order, so any broadcast that
/// arrives while a request is outstanding was handled before it, and the outstanding requests still
/// land on top. A "cannot paint" notice names no request: the server's check is the grid's owners, the
/// same for every request on that grid, so it drops them all.</para>
/// </summary>
internal sealed class PendingPaints
{
    public const double TimeoutSeconds = 30;
    public const int Capacity = 65536;

    private readonly Dictionary<long, Dictionary<BlockCell, PendingPaint>> _byGrid =
        new Dictionary<long, Dictionary<BlockCell, PendingPaint>>();

    public int Count { get; private set; }

    public bool HasGrid(long gridId) => _byGrid.ContainsKey(gridId);

    public IEnumerable<PendingPaint> Items
    {
        get
        {
            foreach (var g in _byGrid.Values)
                foreach (PendingPaint p in g.Values)
                    yield return p;
        }
    }

    public PendingPaint Get(long gridId, BlockCell min)
    {
        Dictionary<BlockCell, PendingPaint> g;
        PendingPaint p;
        return _byGrid.TryGetValue(gridId, out g) && g.TryGetValue(min, out p) ? p : null;
    }

    /// <summary>A request to paint the block at <paramref name="min"/> is about to go out.
    /// <paramref name="current"/> is what the block shows now.</summary>
    public PaintPredict Predict(long gridId, BlockCell min, BlockCell max, PaintState current, PaintLook look,
        double now, out PendingPaint entry)
    {
        entry = Get(gridId, min);
        if (entry != null)
        {
            if (entry.Targets.Count > 0 && entry.Targets[entry.Targets.Count - 1].Equals(look))
                return PaintPredict.Duplicate;
        }
        else
        {
            if (look.ApplyTo(current).Equals(current)) return PaintPredict.NoChange;
            if (Count >= Capacity) return PaintPredict.Full;
            entry = new PendingPaint { GridId = gridId, Min = min, Max = max, Base = current };
            Dictionary<BlockCell, PendingPaint> g;
            if (!_byGrid.TryGetValue(gridId, out g)) _byGrid[gridId] = g = new Dictionary<BlockCell, PendingPaint>();
            g[min] = entry;
            Count++;
        }
        entry.Targets.Add(look);
        entry.Sent.Add(now);
        return PaintPredict.Added;
    }

    /// <summary>The server's paint broadcast for <paramref name="gridId"/>: the blocks touching
    /// <paramref name="min"/>..<paramref name="max"/>, or every block when <paramref name="wholeGrid"/>.
    /// Entries still outstanding go to <paramref name="changed"/>, whose display the caller re-applies
    /// over what the broadcast just set.</summary>
    public void OnServerLook(long gridId, bool wholeGrid, BlockCell min, BlockCell max, PaintLook look,
        List<PendingPaint> changed, List<KeyValuePair<PendingPaint, PaintEnd>> ended)
    {
        Dictionary<BlockCell, PendingPaint> g;
        if (!_byGrid.TryGetValue(gridId, out g)) return;
        List<PendingPaint> done = null;
        foreach (PendingPaint p in g.Values)
        {
            if (!wholeGrid && !Touches(p, min, max)) continue;
            p.Base = look.ApplyTo(p.Base);
            int matched = p.Targets.IndexOf(look);
            if (matched >= 0)
            {
                p.MatchedSent = p.Sent[matched];
                p.Targets.RemoveRange(0, matched + 1);
                p.Sent.RemoveRange(0, matched + 1);
            }
            if (p.Targets.Count == 0)
            {
                if (done == null) done = new List<PendingPaint>();
                done.Add(p);
            }
            else
            {
                changed.Add(p);
            }
        }
        if (done == null) return;
        foreach (PendingPaint p in done) End(p, PaintEnd.Confirmed, ended);
    }

    /// <summary>The server refused a paint request on <paramref name="gridId"/>.</summary>
    public void OnRefused(long gridId, List<KeyValuePair<PendingPaint, PaintEnd>> ended) =>
        EndGrid(gridId, PaintEnd.Refused, ended);

    public void OnGridGone(long gridId, List<KeyValuePair<PendingPaint, PaintEnd>> ended) =>
        EndGrid(gridId, PaintEnd.Gone, ended);

    public void OnGone(PendingPaint p, List<KeyValuePair<PendingPaint, PaintEnd>> ended)
    {
        if (Get(p.GridId, p.Min) == p) End(p, PaintEnd.Gone, ended);
    }

    /// <summary>Drops every request unanswered for <see cref="TimeoutSeconds"/>. An entry left with
    /// nothing outstanding ends; one that still has newer requests goes to <paramref name="changed"/>.</summary>
    public void Expire(double now, List<PendingPaint> changed, List<KeyValuePair<PendingPaint, PaintEnd>> ended)
    {
        List<PendingPaint> done = null;
        foreach (var g in _byGrid.Values)
            foreach (PendingPaint p in g.Values)
            {
                int n = 0;
                while (n < p.Sent.Count && now - p.Sent[n] >= TimeoutSeconds) n++;
                if (n == 0) continue;
                p.Targets.RemoveRange(0, n);
                p.Sent.RemoveRange(0, n);
                if (p.Targets.Count == 0)
                {
                    if (done == null) done = new List<PendingPaint>();
                    done.Add(p);
                }
                else
                {
                    changed.Add(p);
                }
            }
        if (done == null) return;
        foreach (PendingPaint p in done) End(p, PaintEnd.TimedOut, ended);
    }

    public void Clear(List<KeyValuePair<PendingPaint, PaintEnd>> ended)
    {
        foreach (var g in _byGrid.Values)
            foreach (PendingPaint p in g.Values)
                ended.Add(new KeyValuePair<PendingPaint, PaintEnd>(p, PaintEnd.Gone));
        _byGrid.Clear();
        Count = 0;
    }

    private static bool Touches(PendingPaint p, BlockCell min, BlockCell max) =>
        p.Max.X >= min.X && p.Min.X <= max.X
        && p.Max.Y >= min.Y && p.Min.Y <= max.Y
        && p.Max.Z >= min.Z && p.Min.Z <= max.Z;

    private void EndGrid(long gridId, PaintEnd how, List<KeyValuePair<PendingPaint, PaintEnd>> ended)
    {
        Dictionary<BlockCell, PendingPaint> g;
        if (!_byGrid.TryGetValue(gridId, out g)) return;
        _byGrid.Remove(gridId);
        Count -= g.Count;
        foreach (PendingPaint p in g.Values)
        {
            p.Targets.Clear();
            p.Sent.Clear();
            ended.Add(new KeyValuePair<PendingPaint, PaintEnd>(p, how));
        }
    }

    private void End(PendingPaint p, PaintEnd how, List<KeyValuePair<PendingPaint, PaintEnd>> ended)
    {
        Dictionary<BlockCell, PendingPaint> g = _byGrid[p.GridId];
        g.Remove(p.Min);
        if (g.Count == 0) _byGrid.Remove(p.GridId);
        Count--;
        p.Targets.Clear();
        p.Sent.Clear();
        ended.Add(new KeyValuePair<PendingPaint, PaintEnd>(p, how));
    }
}
