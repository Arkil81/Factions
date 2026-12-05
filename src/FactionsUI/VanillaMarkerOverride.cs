using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Factions.Wire;

namespace FactionsUI;

/// <summary>
/// The set of scanner contacts the HUD held last frame, drawn or filtered out, published for the prefixes in
/// <see cref="Patches.VanillaEntityMarkerPatch"/>, <see cref="Patches.VanillaProxyMarkerPatch"/> and
/// <see cref="Patches.VanillaGpsMarkerPatch"/>. Those prefixes drop SE's own marker for anything a
/// contact already stands for, so one object draws one marker: the Factions one (FAC-601).
///
/// <para><b>Threading.</b> SE gathers its markers in <c>MyGuiScreenHudSpace.AsyncUpdate</c>, which
/// with async HUD drawing runs as a task that starts at the end of one <c>Draw</c> and is joined at
/// the start of the next. <see cref="ScannerComponent.DrawMarkers"/> runs in a postfix on that same
/// <c>Draw</c>, so it can overlap the task. Two buffers make that safe: the postfix fills the one no
/// task can be reading and then swaps it in. A task started after a swap reads only the buffer that
/// swap published, and that buffer is not cleared again until the next frame, by which time the
/// task has been joined.</para>
///
/// <para>A set older than <see cref="StaleSeconds"/> covers nothing, so vanilla markers return the
/// moment the scanner stops drawing (disabled, unlinked, unloaded) without a separate reset.</para>
/// </summary>
internal static class VanillaMarkerOverride
{
    private const double StaleSeconds = 0.5;

    private static HudOverride _published = new HudOverride();
    private static HudOverride _building = new HudOverride();
    private static long _publishedAtTicks;

    /// <summary>SE markers dropped since load, by kind. Reported by the scanner's debug line.</summary>
    internal static long SuppressedGrids, SuppressedProxies, SuppressedGps;

    // ---- Diagnostics: SE markers the set did not cover, sampled while scanner diagnostics are on ----

    private const int MissSampleCap = 12;
    private static readonly object MissLock = new object();
    private static readonly List<string> MissSamples = new List<string>();
    private static int _missCount;

    /// <summary>Set by the scanner while "Log scanner diagnostics" is on; the prefixes record misses
    /// only then, so the cost when it is off is one field read.</summary>
    internal static volatile bool Sampling;

    /// <summary>Records one SE marker that was kept although a set was live: what it was, how far from
    /// the camera, and the nearest held contact. Called from SE's marker gathering, which may run on
    /// a task thread.</summary>
    internal static void RecordMiss(string what, double x, double y, double z, double cameraM, HudOverride live)
    {
        if (!Sampling) return;
        lock (MissLock)
        {
            _missCount++;
            if (MissSamples.Count >= MissSampleCap) return;
            double d; byte kind; bool own; long id;
            string nearest = live.Nearest(x, y, z, out d, out kind, out own, out id)
                ? "kind" + kind + (own ? "/own" : "") + (id != 0 ? "/id" : "") + "@" + (d / 1000.0).ToString("0.0#", CultureInfo.InvariantCulture) + "km"
                : "none";
            MissSamples.Add(what + " cam=" + (cameraM / 1000.0).ToString("0.0#", CultureInfo.InvariantCulture) + "km nearest=" + nearest);
        }
    }

    /// <summary>The misses since the last call, as one log fragment, or null when there were none.</summary>
    internal static string TakeMisses()
    {
        lock (MissLock)
        {
            if (_missCount == 0) return null;
            string line = "kept=" + _missCount + " sample=[" + string.Join("; ", MissSamples) + "]";
            _missCount = 0;
            MissSamples.Clear();
            return line;
        }
    }

    /// <summary>Start this frame's set. Only the draw postfix calls this.</summary>
    public static HudOverride Begin()
    {
        _building.Clear();
        return _building;
    }

    /// <summary>Make the set built since <see cref="Begin"/> the one the prefixes read.</summary>
    public static void Publish()
    {
        HudOverride built = _building;
        _building = Interlocked.Exchange(ref _published, built);
        Interlocked.Exchange(ref _publishedAtTicks, DateTime.UtcNow.Ticks);
    }

    /// <summary>The published set, or null when it is empty or stale.</summary>
    public static HudOverride Live()
    {
        HudOverride set = Volatile.Read(ref _published);
        if (set.Count == 0) return null;
        long age = DateTime.UtcNow.Ticks - Interlocked.Read(ref _publishedAtTicks);
        return age <= TimeSpan.TicksPerSecond * StaleSeconds ? set : null;
    }
}
