using System.Collections.Generic;

namespace FactionsUI.Redraw;

/// <summary>What asked for a redraw, as written in the log.</summary>
internal static class RedrawTrigger
{
    internal const string PlanetLoaded = "planet-loaded";
    internal const string Spawned = "spawned";
    internal const string ServerSwitch = "server-switch";
    internal const string NothingDrawn = "nothing-drawn";
    internal const string Key = "key";
}

/// <summary>
/// Holds a redraw back until loading has gone quiet: no object still streaming in and the number of
/// grids unchanged for <see cref="QuietSeconds"/>. In a busy place that never happens, so the wait ends
/// after <see cref="MaxWaitSeconds"/> whatever is loading.
/// </summary>
internal sealed class SettleGate
{
    internal const double QuietSeconds = 3;
    internal const double MaxWaitSeconds = 60;

    private string _trigger;
    private double _armedAt;
    private double _quietSince;
    private int _grids;

    internal bool Armed => _trigger != null;

    /// <summary>Starts the wait, or starts it again keeping the first trigger: a server switch also
    /// gives the player a new character.</summary>
    internal void Arm(string trigger, double now)
    {
        _trigger ??= trigger;
        _armedAt = now;
        _quietSince = now;
        _grids = -1;
    }

    /// <summary>The trigger once loading has settled, then null until armed again.</summary>
    internal string Observe(double now, int streaming, int grids)
    {
        if (_trigger == null) return null;
        if (streaming > 0 || grids != _grids) _quietSince = now;
        _grids = grids;
        if (now - _quietSince < QuietSeconds && now - _armedAt < MaxWaitSeconds) return null;

        string trigger = _trigger;
        _trigger = null;
        return trigger;
    }
}

/// <summary>
/// Decides when a grid with nothing drawn is rebuilt: after <see cref="GraceSeconds"/>, so one that is
/// still building its mesh is left alone, and at most <see cref="MaxAttempts"/> times.
/// </summary>
internal sealed class UndrawnWatch
{
    internal const double GraceSeconds = 5;
    internal const double RetrySeconds = 10;
    internal const int MaxAttempts = 3;

    internal enum Verdict { None, Rebuild, Recovered, GaveUp }

    private sealed class Entry
    {
        internal double Due;
        internal int Attempts;
        internal bool GivenUp;
    }

    private readonly Dictionary<long, Entry> _entries = new Dictionary<long, Entry>();

    internal int Count => _entries.Count;

    internal Verdict Observe(long id, bool undrawn, double now, out int attempts)
    {
        attempts = 0;
        if (!_entries.TryGetValue(id, out Entry entry))
        {
            if (undrawn) _entries[id] = new Entry { Due = now + GraceSeconds };
            return Verdict.None;
        }

        attempts = entry.Attempts;
        if (!undrawn)
        {
            _entries.Remove(id);
            return entry.Attempts > 0 ? Verdict.Recovered : Verdict.None;
        }
        if (entry.GivenUp || now < entry.Due) return Verdict.None;
        if (entry.Attempts >= MaxAttempts)
        {
            entry.GivenUp = true;
            return Verdict.GaveUp;
        }

        attempts = ++entry.Attempts;
        entry.Due = now + RetrySeconds;
        return Verdict.Rebuild;
    }

    /// <summary>Forgets every grid not in <paramref name="present"/>.</summary>
    internal void Prune(HashSet<long> present)
    {
        if (_entries.Count == 0) return;
        List<long> gone = null;
        foreach (long id in _entries.Keys)
            if (!present.Contains(id)) (gone ??= new List<long>()).Add(id);
        if (gone == null) return;
        foreach (long id in gone) _entries.Remove(id);
    }

    internal void Clear() => _entries.Clear();
}

/// <summary>Objects waiting to be redrawn, nearest first, each at most once.</summary>
internal sealed class RedrawQueue
{
    internal sealed class Item
    {
        internal long Id;
        internal double Distance;
        internal string Trigger;
        internal int Attempt;
    }

    private readonly Dictionary<long, Item> _items = new Dictionary<long, Item>();

    internal int Count => _items.Count;

    /// <summary>False when the object is already waiting; the waiting entry keeps its trigger and takes
    /// the higher attempt, which decides how thorough the rebuild is.</summary>
    internal bool Add(long id, double distance, string trigger, int attempt = 1)
    {
        if (_items.TryGetValue(id, out Item waiting))
        {
            if (attempt > waiting.Attempt) waiting.Attempt = attempt;
            return false;
        }
        _items[id] = new Item { Id = id, Distance = distance, Trigger = trigger, Attempt = attempt };
        return true;
    }

    /// <summary>Takes the nearest object, or null when none waits.</summary>
    internal Item Take()
    {
        Item nearest = null;
        foreach (Item item in _items.Values)
            if (nearest == null || item.Distance < nearest.Distance) nearest = item;
        if (nearest != null) _items.Remove(nearest.Id);
        return nearest;
    }

    internal void Clear() => _items.Clear();
}
