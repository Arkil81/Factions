using System;
using System.Collections.Generic;
using System.Text;
using NLog;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.EntityComponents;      // MyAiBlockComponent
using Sandbox.Game.Weapons;               // MyLargeTurretBase, MyTurretTargetFlags
using SpaceEngineers.Game.Entities.Blocks; // MyTurretControlBlock, MySearchlight
using SpaceEngineers.Game.EntityComponents.Blocks; // MySearchEnemyComponent
using VRage.Game;

namespace Factions
{
    /// <summary>
    /// Restricts a Factions hull's target filters to its faction's enemies
    /// (<see cref="NpcTurretTargetRule"/>, FAC-675, FAC-687): turrets, custom turret controllers,
    /// searchlights, and every block carrying SE's <c>SearchEnemyComponent</c> — the AI Offensive and
    /// Defensive combat blocks, whose lock also picks what the fixed guns they drive fire at. The
    /// object-builder pass runs before an assembled hull's first block exists; the live pass runs in
    /// the spawn callback for every route a hull reaches the world by (SE's <c>SpawnPrefab</c>, a
    /// captured design, or the assembly), so it also covers a block whose builder carries no flags and
    /// takes its definition's defaults. Station grids of NPC factions take the same live pass.
    ///
    /// <para>Not covered: a programmable block's script, a mod weapon with its own targeting, and a
    /// sensor's detect-neutral filter (it triggers toolbar actions, not a target lock).</para>
    /// </summary>
    internal static class NpcTurretTargeting
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        private const ushort NotNeutrals = (ushort)MyTurretTargetFlags.NotNeutrals;
        private const ushort TargetFriends = (ushort)MyTurretTargetFlags.TargetFriends;

        private static bool _warned;

        /// <summary>AI blocks the spawn switched off on a fleet hull, by block entity id. A manoeuvre's
        /// release leaves them off whatever their state was when it took the hull over.</summary>
        private static readonly HashSet<long> HeldOff = new HashSet<long>();

        /// <summary>Switches off the AI component of every combat block (a block with a search component)
        /// in <paramref name="grids"/>, before the first block exists. Returns how many were on.</summary>
        internal static int SwitchOffCombatAi(MyObjectBuilder_CubeGrid[] grids)
        {
            if (grids == null) return 0;
            int off = 0;
            foreach (MyObjectBuilder_CubeGrid g in grids)
            {
                if (g == null || g.CubeBlocks == null) continue;
                foreach (MyObjectBuilder_CubeBlock b in g.CubeBlocks)
                {
                    if (b == null || b.ComponentContainer == null || b.ComponentContainer.Components == null) continue;
                    bool combat = false;
                    foreach (var data in b.ComponentContainer.Components)
                        if (data != null && data.Component is MyObjectBuilder_SearchEnemyComponent) { combat = true; break; }
                    if (!combat) continue;
                    foreach (var data in b.ComponentContainer.Components)
                    {
                        var ai = data != null ? data.Component as MyObjectBuilder_AiBlockComponent : null;
                        if (ai != null && ai.IsActivated) { ai.IsActivated = false; off++; }
                    }
                }
            }
            return off;
        }

        /// <summary>Switches off every combat AI component on the spawned grids and, with
        /// <paramref name="taskAndMove"/>, every task and movement AI component too (a hull the autopilot
        /// flies through its remote control), and holds them off against a manoeuvre's release. Returns
        /// how many combat components were on; <paramref name="taskOff"/> the task and movement ones.
        /// Never throws.</summary>
        internal static int SwitchOffAi(IList<MyCubeGrid> grids, bool taskAndMove, out int taskOff)
        {
            taskOff = 0;
            if (grids == null) return 0;
            int off = 0;
            // Block ids of closed hulls are never removed one by one; a bound keeps the set small.
            if (HeldOff.Count > 50000) HeldOff.Clear();
            try
            {
                foreach (MyCubeGrid grid in grids)
                {
                    if (grid == null || grid.MarkedForClose) continue;
                    foreach (MyCubeBlock block in grid.GetFatBlocks())
                    {
                        MyAiBlockComponent ai;
                        if (block.Components == null || !block.Components.TryGet<MyAiBlockComponent>(out ai) || ai == null) continue;
                        bool combat = ai.AiBlockType == VRage.Game.ModAPI.MyAiBlockType.Combat;
                        if (!combat && !taskAndMove) continue;
                        HeldOff.Add(block.EntityId);
                        if (!ai.IsActivated) continue;
                        ai.IsActivated = false;
                        if (combat) off++; else taskOff++;
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_warned) { _warned = true; Log.Warn("Spawn: switching off prefab AI failed (" + ex.Message + ")."); }
            }
            return off;
        }

        /// <summary>True for an AI block the spawn switched off and holds off.</summary>
        internal static bool IsHeldOff(MyCubeBlock block)
        {
            return block != null && HeldOff.Contains(block.EntityId);
        }

        /// <summary>How many combat AI components on <paramref name="grids"/> are switched on.</summary>
        internal static int CombatAiOn(IList<MyCubeGrid> grids)
        {
            if (grids == null) return 0;
            int on = 0;
            foreach (MyCubeGrid grid in grids)
            {
                if (grid == null || grid.MarkedForClose) continue;
                foreach (MyCubeBlock block in grid.GetFatBlocks())
                {
                    MyAiBlockComponent ai;
                    if (block.Components != null && block.Components.TryGet<MyAiBlockComponent>(out ai) && ai != null
                        && ai.AiBlockType == VRage.Game.ModAPI.MyAiBlockType.Combat && ai.IsActivated) on++;
                }
            }
            return on;
        }

        /// <summary>Clears the neutral and friend targeting of every turret, turret controller,
        /// searchlight and combat block in <paramref name="grids"/>. Returns how many blocks had either
        /// set.</summary>
        internal static int HostileOnly(MyObjectBuilder_CubeGrid[] grids)
        {
            int combatAi;
            return HostileOnly(grids, out combatAi);
        }

        /// <summary><see cref="HostileOnly(MyObjectBuilder_CubeGrid[])"/>; <paramref name="combatAi"/> is how
        /// many of the blocks it changed were combat blocks' search components.</summary>
        internal static int HostileOnly(MyObjectBuilder_CubeGrid[] grids, out int combatAi)
        {
            combatAi = 0;
            if (grids == null) return 0;
            int changed = 0;
            foreach (MyObjectBuilder_CubeGrid g in grids)
            {
                if (g == null || g.CubeBlocks == null) continue;
                foreach (MyObjectBuilder_CubeBlock b in g.CubeBlocks)
                {
                    if (b == null) continue;
                    combatAi += HostileOnlyLocks(b);
                    MyObjectBuilder_TargetingFlags flags = null;
                    var turret = b as MyObjectBuilder_TurretBase;
                    if (turret != null) flags = turret.Flags;
                    else
                    {
                        var controller = b as MyObjectBuilder_TurretControlBlock;
                        if (controller != null) flags = controller.Flags;
                        else
                        {
                            var light = b as MyObjectBuilder_Searchlight;
                            if (light != null) flags = light.Flags;
                        }
                    }
                    if (flags != null && NpcTurretTargetRule.HostileOnly(ref flags.TargetNeutrals, ref flags.TargetFriends))
                        changed++;
                }
            }
            return changed + combatAi;
        }

        /// <summary>The search components in a block builder's component container, restricted. Returns
        /// how many changed.</summary>
        private static int HostileOnlyLocks(MyObjectBuilder_CubeBlock b)
        {
            if (b.ComponentContainer == null || b.ComponentContainer.Components == null) return 0;
            int changed = 0;
            foreach (var data in b.ComponentContainer.Components)
            {
                var search = data != null ? data.Component as MyObjectBuilder_SearchEnemyComponent : null;
                if (search == null) continue;
                byte now = NpcTurretTargetRule.HostileOnlyLock(search.TargetingLockOptions);
                if (now != search.TargetingLockOptions) { search.TargetingLockOptions = now; changed++; }
            }
            return changed;
        }

        /// <summary>Clears the neutral and friend targeting of every turret, turret controller,
        /// searchlight and combat block on the spawned grids. Returns how many blocks had either set.
        /// Never throws: a failure here must not lose the spawn.</summary>
        internal static int HostileOnly(IList<MyCubeGrid> grids)
        {
            int combatAi;
            return HostileOnly(grids, out combatAi);
        }

        /// <summary><see cref="HostileOnly(IList{MyCubeGrid})"/>; <paramref name="combatAi"/> is how many of
        /// the blocks it changed were combat blocks.</summary>
        internal static int HostileOnly(IList<MyCubeGrid> grids, out int combatAi)
        {
            combatAi = 0;
            if (grids == null) return 0;
            int changed = 0;
            try
            {
                foreach (MyCubeGrid grid in grids)
                {
                    if (grid == null || grid.MarkedForClose) continue;
                    foreach (MyCubeBlock block in grid.GetFatBlocks())
                    {
                        if (HostileOnlyLock(block)) { combatAi++; continue; }
                        ushort was, now;
                        var turret = block as MyLargeTurretBase;
                        if (turret != null)
                        {
                            was = (ushort)turret.TargetFlags;
                            now = NpcTurretTargetRule.HostileOnly(was, NotNeutrals, TargetFriends);
                            if (now != was) { turret.TargetFlags = (MyTurretTargetFlags)now; changed++; }
                            continue;
                        }
                        var controller = block as MyTurretControlBlock;
                        if (controller != null)
                        {
                            was = (ushort)controller.TargetFlags;
                            now = NpcTurretTargetRule.HostileOnly(was, NotNeutrals, TargetFriends);
                            if (now != was) { controller.TargetFlags = (MyTurretTargetFlags)now; changed++; }
                            continue;
                        }
                        var light = block as MySearchlight;
                        if (light != null)
                        {
                            was = (ushort)light.TargetFlags;
                            now = NpcTurretTargetRule.HostileOnly(was, NotNeutrals, TargetFriends);
                            if (now != was) { light.TargetFlags = (MyTurretTargetFlags)now; changed++; }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (!_warned) { _warned = true; Log.Warn("Spawn: restricting target filters failed (" + ex.Message + ")."); }
            }
            return changed + combatAi;
        }

        /// <summary>Restricts <paramref name="block"/>'s search component, when it has one. True when it
        /// changed. <see cref="FleetFlightController"/> calls it for every AI block it switches back on, so
        /// a release cannot hand a hull back to a combat block that locks neutrals.</summary>
        internal static bool HostileOnlyLock(MyCubeBlock block)
        {
            MySearchEnemyComponent search;
            if (block == null || block.Components == null || !block.Components.TryGet<MySearchEnemyComponent>(out search) || search == null)
                return false;
            byte was = (byte)search.TargetingLockOptions;
            byte now = NpcTurretTargetRule.HostileOnlyLock(was);
            if (now == was) return false;
            search.TargetingLockOptions = (VRage.Game.ModAPI.Ingame.MyGridTargetingRelationFiltering)now;
            return true;
        }

        /// <summary>How many turrets, turret controllers and searchlights on <paramref name="grids"/> still
        /// target neutrals or friends. The operator's assembly test reports it; it reads zero once
        /// <see cref="HostileOnly(IList{MyCubeGrid})"/> has run.</summary>
        internal static int NonHostile(IList<MyCubeGrid> grids)
        {
            if (grids == null) return 0;
            int count = 0;
            foreach (MyCubeGrid grid in grids)
            {
                if (grid == null || grid.MarkedForClose) continue;
                foreach (MyCubeBlock block in grid.GetFatBlocks())
                {
                    ushort flags;
                    var turret = block as MyLargeTurretBase;
                    if (turret != null) flags = (ushort)turret.TargetFlags;
                    else
                    {
                        var controller = block as MyTurretControlBlock;
                        if (controller != null) flags = (ushort)controller.TargetFlags;
                        else
                        {
                            var light = block as MySearchlight;
                            if (light == null) continue;
                            flags = (ushort)light.TargetFlags;
                        }
                    }
                    if (NpcTurretTargetRule.HostileOnly(flags, NotNeutrals, TargetFriends) != flags) count++;
                }
            }
            return count;
        }

        /// <summary>How many combat blocks on <paramref name="grids"/> still lock neutrals or friends, and
        /// each one's live <c>TargetingLockOptions</c> read back from its search component as
        /// <c>subtype:value</c>, comma-separated; <c>none</c> when the grids carry no combat block.</summary>
        internal static int NonHostileCombatBlocks(IList<MyCubeGrid> grids, out string locks)
        {
            locks = "none";
            if (grids == null) return 0;
            int count = 0;
            StringBuilder sb = null;
            foreach (MyCubeGrid grid in grids)
            {
                if (grid == null || grid.MarkedForClose) continue;
                foreach (MyCubeBlock block in grid.GetFatBlocks())
                {
                    MySearchEnemyComponent search;
                    if (block.Components == null || !block.Components.TryGet<MySearchEnemyComponent>(out search) || search == null)
                        continue;
                    byte value = (byte)search.TargetingLockOptions;
                    if (NpcTurretTargetRule.HostileOnlyLock(value) != value) count++;
                    if (sb == null) sb = new StringBuilder(); else sb.Append(',');
                    sb.Append(block.BlockDefinition != null ? block.BlockDefinition.Id.SubtypeName : "?").Append(':').Append(value);
                }
            }
            if (sb != null) locks = sb.ToString();
            return count;
        }

        /// <summary>The combat AI on <paramref name="grids"/>, for the operator's bench: per grid its speed,
        /// and per combat block whether it works, whether its AI component is switched on and is the
        /// grid's active one, its lock, and the entity its search last found.</summary>
        internal static string DescribeCombat(IList<MyCubeGrid> grids)
        {
            var sb = new StringBuilder();
            if (grids == null) return "no grids";
            foreach (MyCubeGrid grid in grids)
            {
                if (grid == null || grid.MarkedForClose) continue;
                sb.Append(" grid=").Append(grid.EntityId)
                  .Append(" speed=").Append(grid.Physics != null ? grid.Physics.LinearVelocity.Length().ToString("F1", System.Globalization.CultureInfo.InvariantCulture) : "-");
                foreach (MyCubeBlock block in grid.GetFatBlocks())
                {
                    MySearchEnemyComponent search;
                    if (block.Components == null || !block.Components.TryGet<MySearchEnemyComponent>(out search) || search == null)
                        continue;
                    MyAiBlockComponent ai;
                    bool hasAi = block.Components.TryGet<MyAiBlockComponent>(out ai) && ai != null;
                    bool active = hasAi && grid.GridSystems != null && grid.GridSystems.AiBlockSystem != null
                                  && ReferenceEquals(grid.GridSystems.AiBlockSystem.GetActiveAiComponent(ai.AiBlockType), ai);
                    VRage.Game.Entity.MyEntity found = search.FoundEnemy;
                    sb.Append(" [").Append(block.BlockDefinition != null ? block.BlockDefinition.Id.SubtypeName : "?")
                      .Append(" working=").Append(block.IsWorking ? 1 : 0)
                      .Append(" activated=").Append(hasAi && ai.IsActivated ? 1 : 0)
                      .Append(" active=").Append(active ? 1 : 0)
                      .Append(" lock=").Append((byte)search.TargetingLockOptions)
                      .Append(" found=").Append(found != null ? found.GetType().Name + ":" + found.EntityId + ":" + found.DisplayName : "none")
                      .Append(']');
                }
            }
            return sb.Length > 0 ? sb.ToString().Trim() : "no grids";
        }
    }
}
