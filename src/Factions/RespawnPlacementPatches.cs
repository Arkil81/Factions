using System;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.World;
using SpaceEngineers.Game.World;
using Torch.Managers.PatchManager;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Hooks SE's respawn-ship placement so <see cref="RespawnPlacement"/> can replace the position
    /// it arrives at.
    ///
    /// <c>SpawnAtShip</c> is the whole scope: the respawn-screen options that hand out a pod or a
    /// rover. The two position methods are patched rather than <c>SpawnAtShip</c> itself because the
    /// position lives in a local there — reachable only where SE writes it.
    ///
    /// Both are private statics taking SE's own private <c>SpawnInfo</c> struct. Harmony matches
    /// patch parameters by name, so the struct is simply not declared and the three the placement
    /// needs are; SE's <c>out</c> parameters arrive as <c>ref</c>.
    ///
    /// <para><c>GetSpawnPositionInSpace</c> is registered with Torch's <see cref="PatchManager"/>, not
    /// Harmony (<see cref="RespawnSpacePositionPatch"/>): NGPlugin patches it through Torch, and Torch
    /// rebuilds a method it patches from the original IL, dropping a Harmony detour on it.</para>
    ///
    /// <c>GetSpawnPositionInSpace</c> falls back to the planet path when it can find no free location
    /// near an asteroid, so the planet postfix can run nested inside the space one. Nothing here
    /// guards against that: <see cref="RespawnPlacement.Offer"/> decides once per spawn, and it reads
    /// the environment off the position it is handed rather than off which method produced it.
    /// </summary>
    [HarmonyPatch(typeof(MySpaceRespawnComponent))]
    internal static class RespawnPlacementPatches
    {
        [HarmonyPatch("SpawnAtShip")]
        [HarmonyPrefix]
        private static void BeforeSpawnAtShip(MyPlayer player, string respawnShipId, long? planetId)
        {
            if (!RespawnPlacement.Active) return;
            RespawnPlacement placement = RespawnPlacement.Instance;
            if (placement != null) placement.Begin(player, respawnShipId, planetId);
        }

        [HarmonyPatch("SpawnAtShip")]
        [HarmonyFinalizer]
        private static void AfterSpawnAtShip()
        {
            if (!RespawnPlacement.Active) return;
            // A finalizer rather than a postfix: an early return inside SpawnAtShip is ordinary
            // control flow and still runs one, but a throw would leave the spawn open for the next
            // player through if this only ran on the happy path.
            RespawnPlacement placement = RespawnPlacement.Instance;
            if (placement != null) placement.End();
        }

        [HarmonyPatch("GetSpawnPositionNearPlanet")]
        [HarmonyPostfix]
        private static void AfterGetSpawnPositionNearPlanet(
            ref Vector3D position, ref Vector3 forward, ref Vector3 up)
        {
            if (!RespawnPlacement.Active) return;
            RespawnPlacement placement = RespawnPlacement.Instance;
            if (placement != null) placement.Offer(ref position, ref forward, ref up);
        }
    }

    /// <summary>
    /// The space half of <see cref="RespawnPlacementPatches"/>, as a Torch suffix on
    /// <c>MySpaceRespawnComponent.GetSpawnPositionInSpace</c>.
    ///
    /// <para><b>Torch, not Harmony.</b> NGPlugin's <c>RespawnSync</c> suffixes the same method through
    /// Torch's <see cref="PatchManager"/>. Torch rebuilds the method from its original IL plus every
    /// Torch registration and writes its own jump over the entry, so a Harmony postfix there never
    /// runs on a Nexus shard. Registered with Torch, both suffixes are applied in one method.</para>
    ///
    /// <para><b>Before NGPlugin's.</b> Torch runs suffixes in descending <see cref="PatchPriorityAttribute"/>
    /// order (stable, so equal priorities keep registration order), and NGPlugin's carries none. Ours
    /// runs first, and NGPlugin's then moves a position whose sector's server is offline onto this
    /// server, which it could not do to a position we wrote after it.</para>
    /// </summary>
    internal static class RespawnSpacePositionPatch
    {
        private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>Registers the suffix with Torch, which commits it when the server starts. Never
        /// throws: Torch does not catch a plugin's Init.</summary>
        internal static void TryPatch(PatchManager patches)
        {
            try
            {
                MethodInfo target = AccessTools.Method(typeof(MySpaceRespawnComponent), "GetSpawnPositionInSpace");
                MethodInfo suffix = typeof(RespawnSpacePositionPatch).GetMethod(
                    "Suffix", BindingFlags.NonPublic | BindingFlags.Static);
                if (patches == null || target == null || suffix == null)
                {
                    Log.Error("Space respawn placement: not registered ("
                              + (patches == null ? "no Torch patch manager" : target == null
                                  ? "MySpaceRespawnComponent.GetSpawnPositionInSpace did not resolve" : "suffix missing")
                              + "). A space respawn keeps SE's own position.");
                    return;
                }
                patches.AcquireContext().GetPattern(target).Suffixes.Add(suffix);
                Log.Info("Space respawn placement: registered with Torch's patch manager.");
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Space respawn placement: registration failed; a space respawn keeps SE's own position.");
            }
        }

        [PatchPriority(100)]
        private static void Suffix(ref Vector3D position, ref Vector3 forward, ref Vector3 up)
        {
            if (!RespawnPlacement.Active) return;
            RespawnPlacement placement = RespawnPlacement.Instance;
            if (placement != null) placement.Offer(ref position, ref forward, ref up);
        }
    }
}
