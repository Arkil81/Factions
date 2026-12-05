using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GUI;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Audio;
using VRage.Game;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Build;

/// <summary>
/// Shows paint at once, before the server answers for it (FAC-607).
///
/// <para><b>Why.</b> SE recolours nothing on a click. <c>MyCubeGrid.SkinBlocks</c> and <c>SkinGrid</c>
/// only raise the request, and the block changes when the server's broadcast comes back; on a long or
/// lossy link that is seconds. A block's colour and skin are cosmetic and the server's broadcast
/// carries the whole value, so showing it early cannot leave the client holding state the server
/// does not have: every broadcast lands on <see cref="PendingPaint.Base"/>, and a refusal or the
/// 30 s timeout puts the block back to that.</para>
///
/// <para>The prediction is applied with SE's own <c>ChangeColorAndSkin</c>, the call the broadcast
/// makes, with the colour packed and unpacked as the request packs it and the skin checked against
/// the player's items as the server checks it, so the echo is equal to the prediction and changes
/// nothing. The paint sound moves to the click with it. Only a request SE would accept is shown: the
/// grid's owners are checked as the server checks them.</para>
///
/// <para>Client only; off on a server or in single player. Any fault switches it off for the session
/// with one log line, and SE's painting is untouched.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class PaintPrediction : MySessionComponentBase
{
    /// <summary>How often, in frames, entries are checked for a gone block and for the timeout.</summary>
    private const int SweepFrames = 15;

    private static readonly PendingPaints Ledger = new PendingPaints();
    private static readonly List<PendingPaint> Changed = new List<PendingPaint>();
    private static readonly List<KeyValuePair<PendingPaint, PaintEnd>> Ended = new List<KeyValuePair<PendingPaint, PaintEnd>>();
    private static readonly Dictionary<int, MyStringHash> Skins = new Dictionary<int, MyStringHash>();
    private static readonly HashSet<MySlimBlock> Seen = new HashSet<MySlimBlock>();
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static bool _faulted;
    private static int _frame;

    private static double Now => Clock.Elapsed.TotalSeconds;

    private static bool Active =>
        !_faulted && Config.Current.BlockPrediction && MySession.Static != null && !Sync.IsServer;

    private static bool Trace => Config.Current.DebugLogging;

    public override void UpdateAfterSimulation()
    {
        if (Ledger.Count == 0 || ++_frame % SweepFrames != 0) return;
        try
        {
            Changed.Clear();
            Ended.Clear();
            foreach (PendingPaint p in Ledger.Items.ToArray())
            {
                var grid = MyEntities.GetEntityById(p.GridId) as MyCubeGrid;
                if (grid == null || grid.Closed || grid.MarkedForClose)
                {
                    Ledger.OnGridGone(p.GridId, Ended);
                    continue;
                }
                if (Ledger.Get(p.GridId, p.Min) != p) continue;
                if (grid.GetCubeBlock(new Vector3I(p.Min.X, p.Min.Y, p.Min.Z)) != p.Tag) Ledger.OnGone(p, Ended);
            }
            Ledger.Expire(Now, Changed, Ended);
            Finish("PAINT_TIMEOUT", unableIfChanged: true);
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
        Ended.Clear();
        Changed.Clear();
        Seen.Clear();
        Skins.Clear();
        _faulted = false;
    }

    /// <summary>Before SE sends a paint request for the blocks touching <paramref name="min"/>..
    /// <paramref name="max"/>, or for every block when <paramref name="wholeGrid"/>.</summary>
    internal static void OnRequest(MyCubeGrid grid, bool wholeGrid, Vector3I min, Vector3I max, Vector3? hsv,
        MyStringHash? skin, bool playSound)
    {
        if (!Active || grid == null || (!hsv.HasValue && !skin.HasValue)) return;
        try
        {
            if (hsv.HasValue && !hsv.Value.IsValid()) return;
            if (!MayPaint(grid)) return;

            var look = new PaintLook();
            if (hsv.HasValue)
            {
                Vector3 sent = ColorExtensions.UnpackHSVFromUint(hsv.Value.PackHSVToUint());
                look.ApplyColor = true;
                look.H = sent.X;
                look.S = sent.Y;
                look.V = sent.Z;
            }
            if (skin.HasValue)
            {
                var items = MySession.Static.GetComponent<MySessionComponentGameInventory>();
                MyStringHash kept = items?.ValidateItem(skin.Value, Sync.MyId) ?? MyStringHash.NullOrEmpty;
                look.ApplySkin = true;
                look.Skin = Note(kept);
            }

            double now = Now;
            int added = 0, shown = 0;
            PaintPredict last = PaintPredict.NoChange;
            Seen.Clear();
            if (wholeGrid)
            {
                foreach (MySlimBlock b in grid.CubeBlocks) Predict(grid, b, look, now, ref added, ref shown, ref last);
            }
            else
            {
                Vector3I lo = Vector3I.Max(min, grid.Min), hi = Vector3I.Min(max, grid.Max);
                for (int x = lo.X; x <= hi.X; x++)
                for (int y = lo.Y; y <= hi.Y; y++)
                for (int z = lo.Z; z <= hi.Z; z++)
                {
                    MySlimBlock b = grid.GetCubeBlock(new Vector3I(x, y, z));
                    if (b != null && Seen.Add(b)) Predict(grid, b, look, now, ref added, ref shown, ref last);
                }
            }
            Seen.Clear();
            if (shown > 0)
            {
                grid.GridSystems?.EmissiveSystem?.UpdateEmissivity();
                if (playSound) MyGuiAudio.PlaySound(MyGuiSounds.HudColorBlock);
            }
            if (Trace && added > 0)
                Plugin.Log("PAINT_SENT grid=" + grid.EntityId + " blocks=" + added + (wholeGrid ? " whole=1" : "")
                           + (last == PaintPredict.Full ? " full=1" : "") + " pending=" + Ledger.Count);
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    /// <summary>The server's paint broadcast on <paramref name="grid"/>, after SE applied it.</summary>
    internal static void OnServerLook(MyCubeGrid grid, bool wholeGrid, Vector3I min, Vector3I max,
        bool applyColor, Vector3 hsv, bool applySkin, MyStringHash skin)
    {
        if (Ledger.Count == 0 || grid == null || !Ledger.HasGrid(grid.EntityId)) return;
        try
        {
            if (applyColor && !hsv.IsValid()) return;
            var look = new PaintLook
            {
                ApplyColor = applyColor, H = hsv.X, S = hsv.Y, V = hsv.Z,
                ApplySkin = applySkin, Skin = applySkin ? Note(skin) : 0,
            };
            Changed.Clear();
            Ended.Clear();
            Ledger.OnServerLook(grid.EntityId, wholeGrid, Cell(min), Cell(max), look, Changed, Ended);
            Finish("PAINT_CONFIRMED", unableIfChanged: false);
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    /// <summary>The server's "cannot paint" notice for <paramref name="grid"/>.</summary>
    internal static void OnRefused(MyCubeGrid grid)
    {
        if (Ledger.Count == 0 || grid == null) return;
        try
        {
            Changed.Clear();
            Ended.Clear();
            Ledger.OnRefused(grid.EntityId, Ended);
            Finish("PAINT_REFUSED", unableIfChanged: false);
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
    }

    private static void Predict(MyCubeGrid grid, MySlimBlock b, PaintLook look, double now,
        ref int added, ref int shown, ref PaintPredict last)
    {
        var current = new PaintState(b.ColorMaskHSV.X, b.ColorMaskHSV.Y, b.ColorMaskHSV.Z, Note(b.SkinSubtypeId));
        PendingPaint p;
        PaintPredict r = Ledger.Predict(grid.EntityId, Cell(b.Min), Cell(b.Max), current, look, now, out p);
        if (r == PaintPredict.Full) last = r;
        if (r != PaintPredict.Added) return;
        p.Tag = b;
        added++;
        if (Show(grid, b, p.Display)) shown++;
    }

    /// <summary>Re-applies <see cref="Changed"/> over what SE just set, puts every ended entry back to
    /// the server's state, and traces the batch.</summary>
    private static void Finish(string verb, bool unableIfChanged)
    {
        double now = Now;
        var grids = new HashSet<MyCubeGrid>();
        foreach (PendingPaint p in Changed)
        {
            var b = p.Tag as MySlimBlock;
            if (b?.CubeGrid != null && Show(b.CubeGrid, b, p.Display)) grids.Add(b.CubeGrid);
        }
        int ended = 0, reverted = 0;
        double rtt = 0;
        long gridId = 0;
        foreach (KeyValuePair<PendingPaint, PaintEnd> e in Ended)
        {
            ended++;
            gridId = e.Key.GridId;
            if (e.Key.MatchedSent >= 0) rtt = Math.Max(rtt, now - e.Key.MatchedSent);
            if (e.Value == PaintEnd.Gone) continue;
            var b = e.Key.Tag as MySlimBlock;
            if (b?.CubeGrid != null && !b.CubeGrid.Closed && Show(b.CubeGrid, b, e.Key.Base))
            {
                reverted++;
                grids.Add(b.CubeGrid);
            }
        }
        foreach (MyCubeGrid g in grids) g.GridSystems?.EmissiveSystem?.UpdateEmissivity();
        if (unableIfChanged && reverted > 0) MyGuiAudio.PlaySound(MyGuiSounds.HudUnable);
        if (Trace && ended > 0)
            Plugin.Log(verb + " grid=" + gridId + " blocks=" + ended + " reverted=" + reverted
                       + (rtt > 0 ? " rttMs=" + (rtt * 1000).ToString("F0") : "") + " pending=" + Ledger.Count);
        Changed.Clear();
        Ended.Clear();
    }

    private static bool Show(MyCubeGrid grid, MySlimBlock b, PaintState s)
    {
        MyStringHash skin;
        if (!Skins.TryGetValue(s.Skin, out skin)) return false;
        return grid.ChangeColorAndSkin(b, new Vector3(s.H, s.S, s.V), skin);
    }

    /// <summary>The server's check in <c>ColorGridOrBlockRequestValidation</c>: an unowned grid, an
    /// admin or space master, or a player who is, or is allied with, one of the grid's owners.</summary>
    private static bool MayPaint(MyCubeGrid grid)
    {
        List<long> owners = grid.BigOwners;
        if (owners.Count == 0) return true;
        MySession session = MySession.Static;
        ulong me = Sync.MyId;
        if (session.IsUserAdmin(me) || session.IsUserSpaceMaster(me)) return true;
        long identity = session.Players.TryGetIdentityId(me);
        foreach (long owner in owners)
        {
            MyRelationsBetweenPlayers rel = MyIDModule.GetRelationPlayerPlayer(owner, identity);
            if (rel == MyRelationsBetweenPlayers.Self || rel == MyRelationsBetweenPlayers.Allies) return true;
        }
        return false;
    }

    private static int Note(MyStringHash skin)
    {
        int key = skin.GetHashCode();
        Skins[key] = skin;
        return key;
    }

    private static BlockCell Cell(Vector3I v) => new BlockCell(v.X, v.Y, v.Z);

    private static void Fault(Exception ex)
    {
        _faulted = true;
        Plugin.Log("paint prediction off for this session: " + ex);
        try
        {
            Changed.Clear();
            Ended.Clear();
            Ledger.Clear(Ended);
            foreach (KeyValuePair<PendingPaint, PaintEnd> e in Ended)
            {
                var b = e.Key.Tag as MySlimBlock;
                if (b?.CubeGrid != null && !b.CubeGrid.Closed) Show(b.CubeGrid, b, e.Key.Base);
            }
            Ended.Clear();
        }
        catch
        {
            // A block left in its predicted look is corrected by the next broadcast for it.
        }
    }
}

/// <summary>Where SE's paint requests leave and the server's answers arrive, feeding
/// <see cref="PaintPrediction"/>. One group: each hands state to the same ledger.</summary>
internal static class PaintPredictionPatches
{
    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.SkinBlocks))]
    internal static class BlocksRequest
    {
        private static void Prefix(MyCubeGrid __instance, Vector3I min, Vector3I max, Vector3? newHSV,
            MyStringHash? newSkin, bool playSound)
        {
            PaintPrediction.OnRequest(__instance, false, min, max, newHSV, newSkin, playSound);
        }
    }

    [HarmonyPatch(typeof(MyCubeGrid), nameof(MyCubeGrid.SkinGrid))]
    internal static class GridRequest
    {
        private static void Prefix(MyCubeGrid __instance, Vector3 newHSV, MyStringHash newSkin, bool playSound,
            bool applyColor, bool applySkin)
        {
            if (!applyColor && !applySkin) return;
            PaintPrediction.OnRequest(__instance, true, Vector3I.Zero, Vector3I.Zero,
                applyColor ? newHSV : (Vector3?)null, applySkin ? newSkin : (MyStringHash?)null, playSound);
        }
    }

    [HarmonyPatch(typeof(MyCubeGrid), "OnSkinBlock")]
    internal static class SkinBlockEcho
    {
        private static void Postfix(MyCubeGrid __instance, Vector3I min, Vector3I max, MyCubeGrid.MyBlockVisuals visuals)
        {
            PaintPrediction.OnServerLook(__instance, false, min, max, visuals.ApplyColor,
                ColorExtensions.UnpackHSVFromUint(visuals.ColorMaskHSV), visuals.ApplySkin, visuals.SkinId);
        }
    }

    [HarmonyPatch(typeof(MyCubeGrid), "OnSkinGridFriendly")]
    internal static class SkinGridEcho
    {
        private static void Postfix(MyCubeGrid __instance, MyCubeGrid.MyBlockVisuals visuals)
        {
            PaintPrediction.OnServerLook(__instance, true, Vector3I.Zero, Vector3I.Zero, visuals.ApplyColor,
                ColorExtensions.UnpackHSVFromUint(visuals.ColorMaskHSV), visuals.ApplySkin, visuals.SkinId);
        }
    }

    [HarmonyPatch(typeof(MyCubeGrid), "OnColorBlock")]
    internal static class ColorBlockEcho
    {
        private static void Postfix(MyCubeGrid __instance, Vector3I min, Vector3I max, Vector3 newHSV)
        {
            PaintPrediction.OnServerLook(__instance, false, min, max, true, newHSV, false, MyStringHash.NullOrEmpty);
        }
    }

    [HarmonyPatch(typeof(MyCubeGrid), "OnColorGridFriendly")]
    internal static class ColorGridEcho
    {
        private static void Postfix(MyCubeGrid __instance, Vector3 newHSV)
        {
            PaintPrediction.OnServerLook(__instance, true, Vector3I.Zero, Vector3I.Zero, true, newHSV, false,
                MyStringHash.NullOrEmpty);
        }
    }

    [HarmonyPatch(typeof(MyCubeGrid), "OnColorGridBlockFailed")]
    internal static class Refused
    {
        private static void Postfix(MyCubeGrid __instance)
        {
            PaintPrediction.OnRefused(__instance);
        }
    }
}
