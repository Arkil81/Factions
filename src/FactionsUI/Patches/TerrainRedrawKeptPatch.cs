using HarmonyLib;
using System.Threading;
using VRage.Voxels.Clipmap;
using VRageMath;

namespace FactionsUI.Patches;

/// <summary>
/// Keeps a pending full terrain redraw when the ground is dug before it has run.
///
/// <para>SE stores a redraw as a box, and "everything" as the invalid box. A dig merges its own box into the
/// pending one, and merging into the invalid box leaves only the dig, so the rest of the planet keeps the
/// mesh of its untouched terrain over excavated physics until a relog. The full redraw covers the dig, so
/// the dig's request is dropped.</para>
/// </summary>
[HarmonyPatch(typeof(MyVoxelClipmap), nameof(MyVoxelClipmap.InvalidateRange))]
internal static class TerrainRedrawKeptPatch
{
    private static int _kept;

    /// <summary>Digs that would have replaced a full redraw, since the game started.</summary>
    internal static int Kept => Volatile.Read(ref _kept);

    private static bool Prefix(BoundingBoxI? ___m_invalidateRange)
    {
        if (!___m_invalidateRange.HasValue || ___m_invalidateRange.Value != BoundingBoxI.CreateInvalid()) return true;
        Interlocked.Increment(ref _kept);
        return false;
    }
}
