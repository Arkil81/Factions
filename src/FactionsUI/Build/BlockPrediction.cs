using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GUI;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Audio;
using VRage.Game;
using VRage.Game.Components;
using VRage.GameServices;
using VRage.Utils;
using VRageMath;
using VRageRender;
using VRageRender.Import;

namespace FactionsUI.Build;

/// <summary>
/// Shows a block the player placed at once, see-through, until the server answers for it (FAC-607).
///
/// <para><b>Why.</b> SE draws nothing on a click: the block, and its place sound, appear only when the
/// server's <c>BuildBlocksClient</c> arrives. On a long or lossy link that is seconds. The client
/// allocates each new block's EntityId and the server builds with that id, so the reply can be
/// matched exactly.</para>
///
/// <para><b>What a ghost is.</b> Render objects only, owned by this component: no physics, no grid
/// cell, nothing to weld or aim at. It is drawn only for a request SE actually sends (the prefix
/// mirrors <c>MyCubeGrid.BuildBlocks</c>' client gates) and only while the builder's inventory
/// covers it (<see cref="PendingBlocks"/>). It ends when its cell fills, on the server's reply,
/// at the 30 s timeout, or when its grid goes.</para>
///
/// <para>Client only; off on a server or in single player, where placement is immediate. Any fault
/// switches the feature off for the session with one log line, and SE's placement is untouched.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class BlockPrediction : MySessionComponentBase
{
    /// <summary>SE's aim preview draws at 0.25; a ghost reads as "not built yet" by being fainter.</summary>
    private const float GhostDithering = 0.55f;

    private static readonly PendingBlocks Ledger = new PendingBlocks();
    private static readonly List<KeyValuePair<PendingBlock, PendingEnd>> Ended = new List<KeyValuePair<PendingBlock, PendingEnd>>();
    private static readonly List<PendingBlock> Admitted = new List<PendingBlock>();
    private static readonly List<PendingRequestBlock> Request = new List<PendingRequestBlock>();
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static bool _faulted;

    /// <summary>True while SE applies the server's reply for blocks this client already showed. SE
    /// plays its place sound there; the click already played it, so <see cref="PlaceSoundPatch"/>
    /// drops the second one.</summary>
    internal static bool MutePlaceSound;

    private sealed class Ghost
    {
        public uint RenderId = uint.MaxValue;
        public Matrix Local;
    }

    private static double Now => Clock.Elapsed.TotalSeconds;

    private static bool Active =>
        !_faulted && Config.Current.BlockPrediction && MySession.Static != null && !Sync.IsServer;

    private static bool Trace => Config.Current.DebugLogging;

    public override void UpdateAfterSimulation()
    {
        if (Ledger.Count == 0) return;
        try
        {
            Ended.Clear();
            var items = Ledger.Items.ToArray();
            foreach (PendingBlock p in items)
            {
                if (!Ledger.IsPending(p.GridId, p.Min)) continue;
                var grid = MyEntities.GetEntityById(p.GridId) as MyCubeGrid;
                if (grid == null || grid.Closed || grid.MarkedForClose)
                {
                    Ledger.OnGridGone(p.GridId, Ended);
                    continue;
                }
                MySlimBlock inCell = grid.GetCubeBlock(new Vector3I(p.Min.X, p.Min.Y, p.Min.Z));
                if (inCell != null)
                {
                    Ledger.OnCellFilled(p, inCell.BlockDefinition.Id.ToString(), Ended);
                    continue;
                }
                var ghost = p.Tag as Ghost;
                if (ghost != null && ghost.RenderId != uint.MaxValue)
                    MyRenderProxy.UpdateRenderObject(ghost.RenderId, (MatrixD)ghost.Local * grid.WorldMatrix);
            }
            Ledger.Expire(Now, Ended);
            FinishEnded();
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    protected override void UnloadData()
    {
        Ended.Clear();
        Ledger.Clear(Ended);
        foreach (KeyValuePair<PendingBlock, PendingEnd> e in Ended) RemoveGhost(e.Key);
        Ended.Clear();
        _faulted = false;
    }

    /// <summary>Called before SE sends a build request for <paramref name="locations"/>.</summary>
    internal static void OnRequest(MyCubeGrid grid, Vector3 colorMaskHsv, MyStringHash skinId,
        HashSet<MyCubeGrid.MyBlockLocation> locations, long ownerId)
    {
        if (!Active || grid == null || locations == null || locations.Count == 0) return;
        try
        {
            if (!WillSend(grid, locations, ownerId)) return;

            MySession session = MySession.Static;
            bool creativeTools = session.CreativeToolsEnabled(Sync.MyId);
            bool paysMaterials = session.SurvivalMode && !creativeTools;
            bool firstStage = paysMaterials;

            var materialIds = new Dictionary<string, MyDefinitionId>();
            Request.Clear();
            foreach (MyCubeGrid.MyBlockLocation loc in locations)
            {
                MyCubeBlockDefinition def = MyDefinitionManager.Static.GetCubeBlockDefinition(loc.BlockDefinition);
                string material = null;
                if (paysMaterials && def?.Components != null && def.Components.Length > 0)
                {
                    MyDefinitionId id = def.Components[0].Definition.Id;
                    material = id.ToString();
                    materialIds[material] = id;
                }
                Request.Add(new PendingRequestBlock
                {
                    EntityId = loc.EntityId,
                    Min = new BlockCell(loc.Min.X, loc.Min.Y, loc.Min.Z),
                    Definition = ((MyDefinitionId)loc.BlockDefinition).ToString(),
                    Material = material,
                });
            }

            Func<string, double> available = null;
            if (paysMaterials) available = key => Holding(materialIds[key]);

            AdmitResult result = Ledger.Admit(grid.EntityId, Request, Now, available, Admitted);
            if (Trace)
                Plugin.Log("PREDICT_SENT grid=" + grid.EntityId + " blocks=" + locations.Count + " result=" + result
                           + " pending=" + Ledger.Count);
            if (result == AdmitResult.NoMaterials)
            {
                MyGuiAudio.PlaySound(MyGuiSounds.HudUnable);
                return;
            }
            if (Admitted.Count == 0) return;

            foreach (PendingBlock p in Admitted)
            {
                MyCubeGrid.MyBlockLocation loc = locations.First(l => l.EntityId == p.EntityId);
                p.Tag = CreateGhost(grid, loc, colorMaskHsv, skinId, firstStage);
            }
            MyGuiAudio.PlaySound(MyGuiSounds.HudPlaceBlock);
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    /// <summary>Before SE applies the server's broadcast: mutes SE's place sound when the blocks are
    /// this player's and were already shown, so the place sound plays once, on the click.</summary>
    internal static void BeforeBuilt(MyCubeGrid grid, HashSet<MyCubeGrid.MyBlockLocation> locations, long ownerId)
    {
        MutePlaceSound = false;
        if (Ledger.Count == 0 || grid == null || locations == null) return;
        try
        {
            if (ownerId != MySession.Static.LocalPlayerId) return;
            var ids = new HashSet<long>();
            foreach (MyCubeGrid.MyBlockLocation loc in locations) ids.Add(loc.EntityId);
            MutePlaceSound = Ledger.AnyPending(grid.EntityId, ids);
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    /// <summary>The server's broadcast of blocks built on <paramref name="grid"/>.</summary>
    internal static void OnBuilt(MyCubeGrid grid, HashSet<MyCubeGrid.MyBlockLocation> locations)
    {
        if (Ledger.Count == 0 || grid == null || locations == null) return;
        try
        {
            var ids = new HashSet<long>();
            foreach (MyCubeGrid.MyBlockLocation loc in locations) ids.Add(loc.EntityId);
            Ended.Clear();
            Ledger.OnBuilt(grid.EntityId, ids, Ended);
            FinishEnded();
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    /// <summary>The server built nothing of a request on <paramref name="grid"/>.</summary>
    internal static void OnRefused(MyCubeGrid grid)
    {
        if (Ledger.Count == 0 || grid == null) return;
        try
        {
            Ended.Clear();
            Ledger.OnRefused(grid.EntityId, Ended);
            FinishEnded();
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    /// <summary>Mirrors the gates <c>MyCubeGrid.BuildBlocks</c> applies before it raises the request:
    /// world limits (the non-notifying form; SE notifies itself), DLC, and the game-inventory item.</summary>
    private static bool WillSend(MyCubeGrid grid, HashSet<MyCubeGrid.MyBlockLocation> locations, long ownerId)
    {
        MySession session = MySession.Static;
        MyCubeBlockDefinition def = MyDefinitionManager.Static.GetCubeBlockDefinition(locations.First().BlockDefinition);
        if (def == null) return false;
        bool creative = session.CreativeToolsEnabled(Sync.MyId) || session.CreativeMode;
        int count = locations.Count;
        string failedType;
        if (session.IsWithinWorldLimits(out failedType, ownerId, def.GetLimitType(), creative ? count * def.PCU : count,
                count, grid.BlocksCount) != MySession.LimitResult.Passed)
            return false;
        ulong steamId = session.Players.TryGetSteamId(ownerId);
        var dlc = session.GetComponent<MySessionComponentDLC>();
        if (dlc != null && !dlc.HasDefinitionDLC(def, steamId)) return false;
        var inventory = session.GetComponent<MySessionComponentGameInventory>();
        return inventory == null || inventory.HasItemWithDefinitionCheck(def.Id.SubtypeId, steamId, MyGameInventoryItemSlot.Block);
    }

    /// <summary>What the builder holds of <paramref name="id"/>, as SE's own material check reads it:
    /// the character's inventory, or the cockpit's when the character sits in one.</summary>
    private static double Holding(MyDefinitionId id)
    {
        var character = MySession.Static.LocalCharacter;
        if (character == null) return 0;
        double amount = 0;
        var own = character.GetInventory();
        if (own != null) amount = (double)own.GetItemAmount(id);
        var cockpit = character.UsingEntity as MyCockpit;
        var seat = cockpit?.GetInventory();
        if (seat != null) amount = Math.Max(amount, (double)seat.GetItemAmount(id));
        return amount;
    }

    private static Ghost CreateGhost(MyCubeGrid grid, MyCubeGrid.MyBlockLocation loc, Vector3 colorMaskHsv,
        MyStringHash skinId, bool firstStage)
    {
        MyCubeBlockDefinition def = MyDefinitionManager.Static.GetCubeBlockDefinition(loc.BlockDefinition);
        string model = def == null ? null : ModelFor(def, firstStage);
        var ghost = new Ghost();
        if (string.IsNullOrEmpty(model)) return ghost;

        Matrix local;
        loc.Orientation.GetMatrix(out local);
        local.Translation = (Vector3)(loc.Min + loc.Max) * 0.5f * grid.GridSize;
        Vector3 offset;
        Vector3.TransformNormal(ref def.ModelOffset, ref local, out offset);
        local.Translation += offset;
        ghost.Local = local;

        ghost.RenderId = MyRenderProxy.CreateRenderEntity("Factions pending block", model,
            (MatrixD)local * grid.WorldMatrix, MyMeshDrawTechnique.MESH, RenderFlags.Visible, CullingOptions.Default,
            Color.White, colorMaskHsv, GhostDithering, float.MaxValue, 0);
        if (skinId != MyStringHash.NullOrEmpty)
        {
            var skin = MyDefinitionManager.Static.GetAssetModifierDefinitionForRender(skinId);
            if (skin.SkinTextureChanges != null)
                MyRenderProxy.ChangeMaterialTexture(ghost.RenderId, skin.SkinTextureChanges);
        }
        return ghost;
    }

    /// <summary>In survival the server creates the block at its lowest build stage; draw that, so the
    /// real block does not pop from a whole model to scaffolding when it arrives.</summary>
    private static string ModelFor(MyCubeBlockDefinition def, bool firstStage)
    {
        if (firstStage && def.BuildProgressModels != null && def.BuildProgressModels.Length > 0
            && !string.IsNullOrEmpty(def.BuildProgressModels[0].File))
            return def.BuildProgressModels[0].File;
        return def.Model;
    }

    private static void FinishEnded()
    {
        double now = Now;
        bool timedOut = false;
        foreach (KeyValuePair<PendingBlock, PendingEnd> e in Ended)
        {
            RemoveGhost(e.Key);
            if (e.Value == PendingEnd.TimedOut) timedOut = true;
            if (Trace)
                Plugin.Log(TraceVerb(e.Value) + " grid=" + e.Key.GridId + " cell=" + e.Key.Min
                           + " rttMs=" + ((now - e.Key.SentSeconds) * 1000).ToString("F0") + " pending=" + Ledger.Count);
        }
        Ended.Clear();
        if (timedOut) MyGuiAudio.PlaySound(MyGuiSounds.HudUnable);
    }

    private static string TraceVerb(PendingEnd how)
    {
        switch (how)
        {
            case PendingEnd.Confirmed: return "PREDICT_CONFIRMED";
            case PendingEnd.Superseded: return "PREDICT_SUPERSEDED";
            case PendingEnd.Refused: return "PREDICT_REFUSED";
            case PendingEnd.TimedOut: return "PREDICT_TIMEOUT";
            case PendingEnd.CellTaken: return "PREDICT_CELL_TAKEN";
            default: return "PREDICT_GONE";
        }
    }

    private static void RemoveGhost(PendingBlock p)
    {
        var ghost = p.Tag as Ghost;
        if (ghost == null || ghost.RenderId == uint.MaxValue) return;
        MyRenderProxy.RemoveRenderObject(ghost.RenderId, MyRenderProxy.ObjectType.Entity);
        ghost.RenderId = uint.MaxValue;
    }

    private static void Fault(Exception ex)
    {
        _faulted = true;
        Plugin.Log("block prediction off for this session: " + ex);
        try
        {
            Ended.Clear();
            Ledger.Clear(Ended);
            foreach (KeyValuePair<PendingBlock, PendingEnd> e in Ended) RemoveGhost(e.Key);
            Ended.Clear();
        }
        catch
        {
            // Leave whatever could not be removed; the session unload drops the renderer's objects.
        }
    }
}

/// <summary>The three points where SE's build request leaves and its answers arrive, feeding
/// <see cref="BlockPrediction"/>. One group: each hands state to the same ledger.</summary>
internal static class BlockPredictionPatches
{
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.BuildBlocks),
        new[] { typeof(Vector3), typeof(MyStringHash), typeof(HashSet<MyCubeGrid.MyBlockLocation>), typeof(long), typeof(long) })]
    internal static class Request
    {
        private static void Prefix(MyCubeGrid __instance, Vector3 colorMaskHsv, MyStringHash skinId,
            HashSet<MyCubeGrid.MyBlockLocation> locations, long ownerId)
        {
            BlockPrediction.OnRequest(__instance, colorMaskHsv, skinId, locations, ownerId);
        }
    }

    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.BuildBlocksClient))]
    internal static class Built
    {
        private static void Prefix(MyCubeGrid __instance, HashSet<MyCubeGrid.MyBlockLocation> locations, long ownerId)
        {
            BlockPrediction.BeforeBuilt(__instance, locations, ownerId);
        }

        private static void Postfix(MyCubeGrid __instance, HashSet<MyCubeGrid.MyBlockLocation> locations)
        {
            BlockPrediction.MutePlaceSound = false;
            BlockPrediction.OnBuilt(__instance, locations);
        }

        /// <summary>Runs on a throw too, so the mute can never outlive the call.</summary>
        [HarmonyFinalizer]
        private static Exception Finalizer(Exception __exception)
        {
            BlockPrediction.MutePlaceSound = false;
            return __exception;
        }
    }

    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.BuildBlocksFailedNotify))]
    internal static class Refused
    {
        private static void Postfix(MyCubeGrid __instance)
        {
            BlockPrediction.OnRefused(__instance);
        }
    }
}

/// <summary>Drops SE's place sound while <see cref="BlockPrediction.MutePlaceSound"/> is set. Its own
/// group: if it does not go on, prediction still works and the place sound plays twice.</summary>
[HarmonyPatch(typeof(MyGuiAudio), nameof(MyGuiAudio.PlaySound), new[] { typeof(MyGuiSounds) })]
internal static class PlaceSoundPatch
{
    private static bool Prefix(MyGuiSounds sound, ref IMySourceVoice __result)
    {
        if (!BlockPrediction.MutePlaceSound || sound != MyGuiSounds.HudPlaceBlock) return true;
        __result = null;
        return false;
    }
}
