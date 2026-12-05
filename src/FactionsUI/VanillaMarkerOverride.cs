using System;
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
