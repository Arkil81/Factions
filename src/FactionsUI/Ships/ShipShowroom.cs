using System;
using System.Collections.Generic;
using Sandbox;
using VRage;
using Sandbox.Game.Entities;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace FactionsUI.Ships;

/// <summary>
/// A hull built from its blueprint on this client only, for the preview window to look at.
///
/// <para><b>The recipe is SE's own clipboard preview</b> (<c>MyGridClipboard.ChangeClipboardPreview</c>):
/// copy the object builders, remap their entity ids, create each grid with no physics, mark it a
/// preview that is never saved, then add it to the scene. A grid made on a client is not in the
/// replication layer, which only the server feeds, so nobody else sees it and the server never
/// hears of it. The clipboard does exactly this in multiplayer every time a player pastes.</para>
///
/// <para>Two departures from the clipboard. The hull is drawn opaque and casts shadows, because
/// this is a showroom, not a placement ghost. And it is built synchronously on the game thread,
/// because there is no cursor to keep responsive and the window owns the frame anyway.</para>
///
/// <para><see cref="Dispose"/> closes every grid; the window calls it from <c>OnRemoved</c>, the one
/// hook every close path goes through. A preview left in the scene would sit there, unsaved, until
/// the session ended.</para>
/// </summary>
internal sealed class ShipShowroom : IDisposable
{
    internal readonly List<MyCubeGrid> Grids = new List<MyCubeGrid>();
    internal BoundingSphereD Bounds;
    internal int BlockCount;

    private ShipShowroom() { }

    /// <summary>Builds <paramref name="source"/> with its first grid on <paramref name="target"/> and
    /// every other grid at its saved transform relative to the first, so wheels and other subgrids stay
    /// on their mounts. The attitude saved in the blueprint is world axes from wherever it was saved and
    /// is not used. The source builders are not modified. Null, with <paramref name="error"/> set, when
    /// nothing could be built; anything already built is closed again first.</summary>
    internal static ShipShowroom Build(MyObjectBuilder_CubeGrid[] source, MatrixD target, out string error)
    {
        error = null;
        if (source == null || source.Length == 0 || source[0] == null)
        {
            error = "the blueprint has no grids";
            return null;
        }

        var copies = new List<MyObjectBuilder_CubeGrid>(source.Length);
        foreach (MyObjectBuilder_CubeGrid grid in source)
        {
            if (grid == null) continue;
            copies.Add((MyObjectBuilder_CubeGrid)grid.Clone());
        }
        MyEntities.RemapObjectBuilderCollection(copies);

        // Maps every saved transform into the first grid's frame and from there onto the target.
        MatrixD savedRoot = copies[0].PositionAndOrientation.HasValue
            ? copies[0].PositionAndOrientation.Value.GetMatrix()
            : MatrixD.Identity;
        MatrixD toTarget = MatrixD.Invert(savedRoot) * target;

        var room = new ShipShowroom();
        try
        {
            foreach (MyObjectBuilder_CubeGrid ob in copies)
            {
                ob.CreatePhysics = false;
                foreach (MyObjectBuilder_CubeBlock block in ob.CubeBlocks)
                {
                    block.BuiltBy = 0L;
                    block.SetupForGridPaste();
                }

                MatrixD world = ob.PositionAndOrientation.HasValue
                    ? ob.PositionAndOrientation.Value.GetMatrix() * toTarget
                    : target;
                ob.PositionAndOrientation = new MyPositionAndOrientation(world);

                MyEntity entity = MyEntities.CreateFromObjectBuilderNoinit(ob);
                var grid = entity as MyCubeGrid;
                if (grid == null)
                {
                    entity?.Close();
                    continue;
                }
                grid.InitFromClipboard = true;
                entity.Render.FadeIn = false;
                MyEntities.InitEntity(ob, ref entity);
                grid.IsPreview = true;
                grid.Save = false;
                grid.PositionComp.LocalAABB = ob.CalculateBoundingBox();
                room.Grids.Add(grid);
                room.BlockCount += grid.CubeBlocks.Count;
            }

            if (room.Grids.Count == 0)
            {
                error = "none of the blueprint's grids could be created";
                return null;
            }

            foreach (MyCubeGrid grid in room.Grids) MyEntities.Add(grid);

            BoundingBoxD box = BoundingBoxD.CreateInvalid();
            foreach (MyCubeGrid grid in room.Grids) box.Include(grid.PositionComp.WorldAABB);
            room.Bounds = BoundingSphereD.CreateFromBoundingBox(box);
            return room;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            room.Dispose();
            return null;
        }
    }

    public void Dispose()
    {
        foreach (MyCubeGrid grid in Grids)
        {
            try
            {
                if (grid == null || grid.Closed) continue;
                grid.SetFadeOut(state: false);
                grid.Close();
            }
            catch (Exception ex)
            {
                Plugin.Log("ship preview could not close a preview grid: " + ex.Message);
            }
        }
        Grids.Clear();
    }
}
