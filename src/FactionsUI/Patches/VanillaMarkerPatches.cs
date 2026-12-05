using System.Reflection;
using System.Threading;
using Factions.Wire;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.GUI.HudViewers;
using Sandbox.Game.Screens.Helpers;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace FactionsUI.Patches;

/// <summary>
/// Drops SE's HUD marker for a broadcasting block when a Factions scanner contact already stands for
/// its grid (FAC-601): our marker replaces vanilla's, not the other way round. Characters and
/// scenario markers are never dropped. Matching is <see cref="HudOverride.CoversGrid"/>.
/// </summary>
[HarmonyPatch]
internal static class VanillaEntityMarkerPatch
{
    [HarmonyPrepare]
    private static bool Prepare()
    {
        bool resolved = Target() != null;
        Plugin.Log(resolved
            ? "vanilla entity marker override bound"
            : "vanilla entity marker override: MyHudMarkerRender.AddEntity did not resolve; broadcast markers draw beside scanner contacts");
        return resolved;
    }

    [HarmonyTargetMethod]
    private static MethodBase Target()
    {
        return AccessTools.Method(typeof(MyHudMarkerRender), nameof(MyHudMarkerRender.AddEntity));
    }

    [HarmonyPrefix]
    // ReSharper disable once UnusedMember.Local
    private static bool Prefix(MyEntity entity, MyRelationsBetweenPlayerAndBlock relationship, bool IsScenarioMarker)
    {
        if (IsScenarioMarker || entity is MyCharacter) return true;
        if (entity is not MyCubeBlock { CubeGrid: not null } block) return true;
        HudOverride live = VanillaMarkerOverride.Live();
        if (live == null) return true;
        Vector3D p = entity.PositionComp.GetPosition();
        if (!live.CoversGrid(block.CubeGrid.EntityId, p.X, p.Y, p.Z, block.CubeGrid.IsStatic, VanillaMarkerRelation.OwnedByViewer(relationship)))
        {
            if (VanillaMarkerOverride.Sampling)
                VanillaMarkerOverride.RecordMiss((block.CubeGrid.IsStatic ? "staticGrid " : "grid ") + relationship,
                    p.X, p.Y, p.Z, VanillaMarkerRelation.CameraDistance(p), live);
            return true;
        }
        Interlocked.Increment(ref VanillaMarkerOverride.SuppressedGrids);
        return false;
    }
}

/// <summary>
/// Drops SE's HUD marker for a broadcaster too far away to be streamed, which SE knows only as a
/// position, when a scanner contact already stands there (FAC-601). <see cref="HudOverride.CoversPoint"/>.
/// </summary>
[HarmonyPatch]
internal static class VanillaProxyMarkerPatch
{
    [HarmonyPrepare]
    private static bool Prepare()
    {
        bool resolved = Target() != null;
        Plugin.Log(resolved
            ? "vanilla proxy marker override bound"
            : "vanilla proxy marker override: MyHudMarkerRender.AddProxyEntity did not resolve; distant broadcast markers draw beside scanner contacts");
        return resolved;
    }

    [HarmonyTargetMethod]
    private static MethodBase Target()
    {
        return AccessTools.Method(typeof(MyHudMarkerRender), nameof(MyHudMarkerRender.AddProxyEntity));
    }

    [HarmonyPrefix]
    // ReSharper disable once UnusedMember.Local
    private static bool Prefix(Vector3D worldPosition, MyRelationsBetweenPlayerAndBlock relationship)
    {
        HudOverride live = VanillaMarkerOverride.Live();
        if (live == null) return true;
        if (!live.CoversPoint(worldPosition.X, worldPosition.Y, worldPosition.Z, VanillaMarkerRelation.OwnedByViewer(relationship)))
        {
            if (VanillaMarkerOverride.Sampling)
                VanillaMarkerOverride.RecordMiss("proxy " + relationship, worldPosition.X, worldPosition.Y, worldPosition.Z,
                    VanillaMarkerRelation.CameraDistance(worldPosition), live);
            return true;
        }
        Interlocked.Increment(ref VanillaMarkerOverride.SuppressedProxies);
        return false;
    }
}

/// <summary>
/// Drops a GPS's HUD marker while the scanner holds a contact at its position (FAC-601). Only the
/// HUD marker: the GPS stays in the player's list and on the map, and its marker returns when the
/// contact leaves the scanner or the scanner is switched off. Never dropped: contract and objective
/// GPSes, which say why the place matters and no contact carries that, and a GPS the player set to
/// always show.
/// </summary>
[HarmonyPatch]
internal static class VanillaGpsMarkerPatch
{
    [HarmonyPrepare]
    private static bool Prepare()
    {
        bool resolved = Target() != null;
        Plugin.Log(resolved
            ? "vanilla GPS marker override bound"
            : "vanilla GPS marker override: MyHudMarkerRender.AddGPS did not resolve; GPS markers draw beside scanner contacts");
        return resolved;
    }

    [HarmonyTargetMethod]
    private static MethodBase Target()
    {
        return AccessTools.Method(typeof(MyHudMarkerRender), nameof(MyHudMarkerRender.AddGPS));
    }

    [HarmonyPrefix]
    // ReSharper disable once UnusedMember.Local
    private static bool Prefix(MyGps gps)
    {
        if (!VanillaMarkerRelation.MayOverrideGps(gps)) return true;
        HudOverride live = VanillaMarkerOverride.Live();
        if (live == null) return true;
        Vector3D p = gps.Coords;
        if (!live.CoversPoint(p.X, p.Y, p.Z, null))
        {
            if (VanillaMarkerOverride.Sampling)
                VanillaMarkerOverride.RecordMiss("gps", p.X, p.Y, p.Z, VanillaMarkerRelation.CameraDistance(p), live);
            return true;
        }
        Interlocked.Increment(ref VanillaMarkerOverride.SuppressedGps);
        return false;
    }
}

internal static class VanillaMarkerRelation
{
    /// <summary>SE's relation, folded to the one line <see cref="HudOverride"/> checks: whether the
    /// viewer or their faction owns it.</summary>
    public static bool OwnedByViewer(MyRelationsBetweenPlayerAndBlock relationship)
    {
        return relationship == MyRelationsBetweenPlayerAndBlock.Owner
            || relationship == MyRelationsBetweenPlayerAndBlock.FactionShare;
    }

    /// <summary>Distance from the camera, for diagnostics; zero without a camera.</summary>
    public static double CameraDistance(Vector3D p)
    {
        var camera = Sandbox.Game.World.MySector.MainCamera;
        return camera != null ? Vector3D.Distance(camera.Position, p) : 0.0;
    }

    /// <summary>A plain GPS. Contract, objective and always-visible GPSes are kept.</summary>
    public static bool MayOverrideGps(MyGps gps)
    {
        return gps != null && gps.ContractId == 0L && !gps.IsObjective && !gps.AlwaysVisible;
    }
}
