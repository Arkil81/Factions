using System;
using System.Collections.Generic;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Components;
using Sandbox.Game.Entities;
using Sandbox.Game.World;
using Sandbox.Game.EntityComponents.Renders;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.Game.Entity;
using VRage.Network;
using VRageMath;

namespace FactionsUI.Redraw;

/// <summary>
/// Draws grids and terrain again at the moments SE is known to leave them undrawn or drawn from stale
/// data: a planet's excavated version arriving, a spawn, a Nexus server switch, a grid with nothing drawn,
/// and the player's key. Drawing only: physics, block data and the server are not touched. There is no
/// periodic redraw.
///
/// <para>See docs/issues/FAC-699 and docs/client-plugin.md, Part 39.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class RedrawComponent : MySessionComponentBase
{
    private const int CheckIntervalTicks = 60;
    private const double NearbyMetres = 10000;

    /// <summary>Roughly the blocks redrawn per tick.</summary>
    private const int BlocksPerTick = 400;

    /// <summary>Between a planet's new storage arriving and its redraw, for the changes SE replays onto it.</summary>
    private const double PlanetDelaySeconds = 2;

    internal static RedrawComponent Instance { get; private set; }

    private readonly SettleGate _gate = new SettleGate();
    private readonly UndrawnWatch _undrawn = new UndrawnWatch();
    private readonly RedrawQueue _queue = new RedrawQueue();
    private readonly Dictionary<long, object> _planetStorage = new Dictionary<long, object>();
    private readonly Dictionary<long, double> _planetDue = new Dictionary<long, double>();
    private readonly HashSet<long> _present = new HashSet<long>();
    private readonly List<MyCubeGrid> _grids = new List<MyCubeGrid>();
    private readonly List<MyVoxelBase> _voxels = new List<MyVoxelBase>();

    private IEnumerator<int> _work;
    private long _ticks;
    private long _characterId;
    private ulong _serverId;
    private int _keptSeen;
    private bool _off;

    private double Now => _ticks / 60.0;

    public override void LoadData()
    {
        Instance = this;
        if (GridRedraw.Missing == null) return;
        _off = true;
        Plugin.Log("redraw: " + GridRedraw.Missing + " not found, off");
    }

    protected override void UnloadData()
    {
        if (Instance == this) Instance = null;
        _work = null;
        _queue.Clear();
    }

    public override void UpdateAfterSimulation()
    {
        if (_off) return;
        try
        {
            _ticks++;
            if (_ticks % CheckIntervalTicks == 0) Check();
            Work();
        }
        catch (Exception e)
        {
            _off = true;
            _work = null;
            _queue.Clear();
            Plugin.Log("redraw: failed, off for this session -- " + e);
        }
    }

    /// <summary>The player's key: every grid and voxel body nearby.</summary>
    internal void RedrawNearby()
    {
        if (_off)
        {
            Plugin.Notify("Redraw is not available in this session.", 4000, "Red");
            return;
        }
        Collect();
        Enqueue(RedrawTrigger.Key, allVoxels: true, out int grids, out int voxels);
        Plugin.Notify("Redrawing " + grids + (grids == 1 ? " grid" : " grids") + " and the terrain nearby.", 3000);
    }

    private void Check()
    {
        Collect();
        LogKeptRedraws();
        WatchServer();
        WatchCharacter();
        WatchPlanets();
        WatchUndrawn();

        string settled = _gate.Observe(Now, Streaming(), _grids.Count);
        if (settled != null) Enqueue(settled, allVoxels: false, out _, out _);
    }

    private void Collect()
    {
        _grids.Clear();
        _voxels.Clear();
        foreach (MyEntity entity in MyEntities.GetEntities())
        {
            if (entity is MyCubeGrid grid)
            {
                if (GridRedraw.Applies(grid)) _grids.Add(grid);
            }
            else if (entity is MyVoxelBase voxel && !voxel.MarkedForClose && voxel.RootVoxel == voxel
                     && voxel.Render is MyRenderComponentVoxelMap)
            {
                _voxels.Add(voxel);
            }
        }
    }

    private void WatchServer()
    {
        ulong server = MyAPIGateway.Multiplayer?.ServerId ?? 0;
        if (server == 0 || server == _serverId) return;
        bool switched = _serverId != 0;
        _serverId = server;
        if (!switched) return;
        _undrawn.Clear();
        _queue.Clear();
        _gate.Arm(RedrawTrigger.ServerSwitch, Now);
    }

    private void WatchCharacter()
    {
        var character = MySession.Static?.LocalCharacter;
        if (character == null || character.IsDead || character.EntityId == _characterId) return;
        _characterId = character.EntityId;
        _gate.Arm(RedrawTrigger.Spawned, Now);
    }

    /// <summary>SE builds each planet untouched, then swaps in the server's edited version.</summary>
    private void WatchPlanets()
    {
        foreach (MyVoxelBase voxel in _voxels)
        {
            if (!(voxel is MyPlanet)) continue;
            object storage = voxel.Storage;
            bool known = _planetStorage.TryGetValue(voxel.EntityId, out object before);
            if (known && ReferenceEquals(before, storage)) continue;
            _planetStorage[voxel.EntityId] = storage;
            if (known) _planetDue[voxel.EntityId] = Now + PlanetDelaySeconds;
        }

        if (_planetDue.Count == 0) return;
        foreach (MyVoxelBase voxel in _voxels)
        {
            if (!_planetDue.TryGetValue(voxel.EntityId, out double due) || Now < due) continue;
            _planetDue.Remove(voxel.EntityId);
            _queue.Add(voxel.EntityId, 0, RedrawTrigger.PlanetLoaded);
        }
    }

    private void WatchUndrawn()
    {
        _present.Clear();
        foreach (MyCubeGrid grid in _grids)
        {
            _present.Add(grid.EntityId);
            switch (_undrawn.Observe(grid.EntityId, GridRedraw.NothingDrawn(grid), Now, out int attempts))
            {
                case UndrawnWatch.Verdict.Rebuild:
                    _queue.Add(grid.EntityId, 0, RedrawTrigger.NothingDrawn, attempts);
                    break;
                case UndrawnWatch.Verdict.Recovered:
                    Plugin.Log("REDRAW_RECOVERED grid=" + grid.EntityId + " attempts=" + attempts);
                    break;
                case UndrawnWatch.Verdict.GaveUp:
                    Plugin.Log("REDRAW_FAILED grid=" + grid.EntityId + " attempts=" + attempts + " "
                               + GridRedraw.Describe(grid));
                    break;
            }
        }
        _undrawn.Prune(_present);
    }

    private void LogKeptRedraws()
    {
        int kept = Patches.TerrainRedrawKeptPatch.Kept;
        if (kept == _keptSeen) return;
        Plugin.Log("TERRAIN_REDRAW_KEPT digs=" + (kept - _keptSeen));
        _keptSeen = kept;
    }

    private static int Streaming() =>
        (MyMultiplayer.Static?.ReplicationLayer as MyReplicationClient)?.PendingStreamingRelicablesCount ?? 0;

    private void Enqueue(string trigger, bool allVoxels, out int grids, out int voxels)
    {
        grids = 0;
        voxels = 0;
        Vector3D here = MySession.Static?.LocalCharacter?.PositionComp.GetPosition()
                        ?? MySector.MainCamera?.Position ?? Vector3D.Zero;
        foreach (MyCubeGrid grid in _grids)
        {
            double distance = Vector3D.Distance(here, grid.PositionComp.WorldAABB.Center);
            if (distance > NearbyMetres) continue;
            _queue.Add(grid.EntityId, distance, trigger);
            grids++;
        }
        foreach (MyVoxelBase voxel in _voxels)
        {
            if (!allVoxels && !(voxel is MyPlanet)) continue;
            if (voxel.PositionComp.WorldAABB.Distance(here) > NearbyMetres) continue;
            _queue.Add(voxel.EntityId, 0, trigger);
            voxels++;
        }
        Plugin.Log("REDRAW trigger=" + trigger + " grids=" + grids + " voxels=" + voxels);
    }

    private void Work()
    {
        int budget = BlocksPerTick;
        while (budget > 0)
        {
            if (_work == null)
            {
                RedrawQueue.Item next = _queue.Take();
                if (next == null) return;
                budget -= Start(next);
                continue;
            }
            if (_work.MoveNext()) budget -= _work.Current;
            else _work = null;
        }
    }

    private int Start(RedrawQueue.Item item)
    {
        if (!MyEntities.TryGetEntityById(item.Id, out MyEntity entity) || entity.MarkedForClose) return 1;

        if (entity is MyVoxelBase voxel)
        {
            if (!((voxel.Render as MyRenderComponentVoxelMap)?.Clipmap is { } clipmap)) return 1;
            clipmap.InvalidateAll();
            Plugin.Log("REDRAW_TERRAIN trigger=" + item.Trigger + " voxel=" + voxel.StorageName);
            return 50;
        }

        if (!(entity is MyCubeGrid grid) || !GridRedraw.Applies(grid)) return 1;
        Plugin.Log("REDRAW_GRID trigger=" + item.Trigger + " grid=" + grid.EntityId + " name=\"" + grid.DisplayName
                   + "\" dist=" + (int)item.Distance + " drawn=" + (GridRedraw.NothingDrawn(grid) ? 0 : 1) + " "
                   + GridRedraw.Describe(grid)
                   + (item.Trigger == RedrawTrigger.NothingDrawn ? " attempt=" + item.Attempt : ""));
        _work = GridRedraw.Steps(grid, clearStuck: item.Attempt > 1);
        return 10;
    }
}
