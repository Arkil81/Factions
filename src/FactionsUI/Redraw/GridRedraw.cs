using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.Components;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.ModAPI;
using VRageMath;
using VRageRender;

namespace FactionsUI.Redraw;

/// <summary>
/// Reads whether a grid has anything on screen, and builds its drawing again.
///
/// <para>A grid is drawn by 30-cube cells. Each cell owns one parent object and one render object per
/// block model under it. Lights, doors and turret bases hang on the same parent by its id, so the parent
/// is kept and everything the grid itself put under it is made again. Physics and block data are not
/// touched.</para>
/// </summary>
internal static class GridRedraw
{
    private const uint None = uint.MaxValue;

    private static readonly FieldInfo Groups =
        AccessTools.Field(typeof(MyCubeGridRenderCell), "m_instanceGroupRenderObjects");
    private static readonly FieldInfo Updating = AccessTools.Field(typeof(MyCubeGrid), "m_updatingDirty");

    /// <summary>The SE member this class could not find, or null.</summary>
    internal static string Missing =>
        Groups == null ? "MyCubeGridRenderCell.m_instanceGroupRenderObjects"
        : Updating == null ? "MyCubeGrid.m_updatingDirty"
        : null;

    /// <summary>A grid the world shows: in the scene, visible, and not a projection or a paste preview.</summary>
    internal static bool Applies(MyCubeGrid grid) =>
        grid != null && !grid.MarkedForClose && !grid.Closed && grid.InScene && !grid.IsPreview
        && grid.Projector == null && grid.Render is MyRenderComponentCubeGrid render && render.Visible
        && !render.DeferRenderRelease;

    /// <summary>The grid has armour and none of it is drawn, or has block models and none is drawn.</summary>
    internal static bool NothingDrawn(MyCubeGrid grid)
    {
        if (GroupCount(grid) == 0)
            foreach (MySlimBlock block in grid.GetBlocks())
                if (block.ShowParts) return true;

        bool expected = false;
        foreach (MyCubeBlock block in grid.GetFatBlocks())
        {
            if (!HasModel(block)) continue;
            if (block.Render.GetRenderObjectID() != None) return false;
            expected = true;
        }
        return expected;
    }

    /// <summary>The grid's drawing state, as log fields.</summary>
    internal static string Describe(MyCubeGrid grid)
    {
        var render = (MyRenderComponentCubeGrid)grid.Render;
        int parts = 0, models = 0, modelsDrawn = 0;
        foreach (MyCubeGridRenderCell cell in render.RenderData.Cells.Values) parts += cell.CubeParts.Count;
        foreach (MyCubeBlock block in grid.GetFatBlocks())
        {
            if (!HasModel(block)) continue;
            models++;
            if (block.Render.GetRenderObjectID() != None) modelsDrawn++;
        }

        BoundingBoxD box = grid.PositionComp.WorldAABB;
        bool inView = MySector.MainCamera != null && MySector.MainCamera.IsInFrustum(ref box);
        return "size=" + grid.GridSizeEnum + " blocks=" + grid.BlocksCount
               + " cells=" + render.RenderData.Cells.Count + " parts=" + parts + " groups=" + GroupCount(grid)
               + " models=" + modelsDrawn + "/" + models + " inview=" + (inView ? 1 : 0)
               + " updating=" + (IsUpdating(grid) ? 1 : 0)
               + " dirty=" + (grid.IsDirty() ? 1 : 0);
    }

    /// <summary>
    /// Redraws the grid in steps, each yielding roughly the blocks it handled, so the caller can spread a
    /// large one over frames. <paramref name="clearStuck"/> also clears a mesh update marked as running:
    /// pass it only when one has been running for seconds, as one that threw never ends and blocks every
    /// later one.
    /// </summary>
    internal static IEnumerator<int> Steps(MyCubeGrid grid, bool clearStuck)
    {
        var render = (MyRenderComponentCubeGrid)grid.Render;
        if (clearStuck && IsUpdating(grid)) Updating.SetValue(grid, false);

        bool parentMade = false;
        foreach (MyCubeGridRenderCell cell in render.RenderData.Cells.Values)
        {
            if (!Applies(grid)) yield break;
            parentMade |= cell.ParentCullObject == None;
            IDictionary groups = GroupsOf(cell);
            foreach (uint id in groups.Values)
            {
                MyEntities.RemoveRenderObjectFromMap(id);
                MyRenderProxy.RemoveRenderObject(id, MyRenderProxy.ObjectType.Entity);
            }
            groups.Clear();
            cell.RebuildInstanceParts(render.GetRenderFlags());
            yield return 10 + cell.CubeParts.Count / 4;
        }

        // Puts the parents back where the grid is and back among the visible objects.
        render.InvalidateRenderObjects();
        foreach (uint id in render.RenderObjectIDs)
            if (id != None) MyRenderProxy.UpdateRenderObjectVisibility(id, true, render.NearFlag);

        foreach (MyCubeBlock block in new List<MyCubeBlock>(grid.GetFatBlocks()))
        {
            if (!Applies(grid)) yield break;
            if (block.MarkedForClose || block.CubeGrid != grid || !HasModel(block)) continue;
            yield return RedrawModel(grid, render, block, parentMade);
        }

        // Sorts every block into its cell again, off the game thread, for parts no cell has.
        int marked = 0;
        foreach (MySlimBlock block in new List<MySlimBlock>(grid.GetBlocks()))
        {
            if (!Applies(grid)) yield break;
            if (block.CubeGrid == grid) grid.SetBlockDirty(block);
            if (++marked % 100 == 0) yield return 20;
        }
    }

    private static int RedrawModel(MyCubeGrid grid, MyRenderComponentCubeGrid render, MyCubeBlock block, bool parentMade)
    {
        bool made = block.Render.GetRenderObjectID() == None;
        if (made)
        {
            block.Render.UpdateRenderObject(true);
        }
        else if (block.Render is MyRenderComponentCubeBlock)
        {
            uint parent = render.RenderData.GetOrAddCell(block.Position * grid.GridSize).ParentCullObject;
            if (parent != None)
                for (int i = 0; i < block.Render.RenderObjectIDs.Length; i++)
                    if (block.Render.RenderObjectIDs[i] != None)
                        block.Render.SetParent(i, parent, block.PositionComp.LocalMatrixRef);
        }
        if (!made && !parentMade) return 1;

        // Lights, turret bases and lit surfaces take their parent and colours from these.
        block.UpdateVisual();
        block.CheckEmissiveState(true);
        block.NeedsUpdate |= MyEntityUpdateEnum.BEFORE_NEXT_FRAME;
        return 5;
    }

    private static bool HasModel(MyCubeBlock block) =>
        block.InScene && block.Render != null && block.Render.Visible && block.Render.ModelStorage != null;

    private static bool IsUpdating(MyCubeGrid grid) => (bool)Updating.GetValue(grid);

    private static IDictionary GroupsOf(MyCubeGridRenderCell cell) => (IDictionary)Groups.GetValue(cell);

    private static int GroupCount(MyCubeGrid grid)
    {
        int count = 0;
        foreach (MyCubeGridRenderCell cell in ((MyRenderComponentCubeGrid)grid.Render).RenderData.Cells.Values)
            count += GroupsOf(cell).Count;
        return count;
    }
}
