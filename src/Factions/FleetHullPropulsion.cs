using System;
using System.Collections.Generic;
using NLog;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Cube;      // MyFunctionalBlock
using Sandbox.Game.EntityComponents;
using VRage.Game.Entity;

namespace Factions
{
    /// <summary>
    /// Switches on what pushes a fleet hull, and what feeds it, the moment it spawns (FAC-585).
    ///
    /// <para>A prefab is saved the way its designer left it, and a player's design often parks a
    /// fuel type: the Cepheus TX-80 Journeyman ships all 14 of its hydrogen thrusters and its
    /// hydrogen engine switched off, for a pilot to switch on in space. Nothing on the fleet path
    /// switched a block on (the flight controller sets only the thrust component), so the hull flew
    /// its whole life on atmospheric thrust alone, which does not hold it up on Tellus: every
    /// Cepheus give-up on production Main on 2026-12-02 read <c>h2On=0</c> against
    /// <c>h2Powered=14</c>. An autopilot has no pilot to make that choice, so every thruster, every
    /// hydrogen engine and every hydrogen tank comes on, and no hydrogen tank is left stockpiling.</para>
    ///
    /// <para>Game thread only. Never throws: a failure here must not lose the spawn.</para>
    /// </summary>
    internal static class FleetHullPropulsion
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);

        /// <summary>Switches on every thruster, hydrogen engine and hydrogen tank on
        /// <paramref name="grids"/>, and takes every hydrogen tank off stockpile. Answers how many
        /// blocks it changed.</summary>
        internal static int SwitchOn(IList<MyCubeGrid> grids)
        {
            if (grids == null) return 0;
            int changed = 0;
            try
            {
                foreach (MyCubeGrid grid in grids)
                {
                    if (grid == null || grid.MarkedForClose) continue;
                    foreach (MyCubeBlock block in grid.GetFatBlocks())
                    {
                        var functional = block as MyFunctionalBlock;
                        if (functional == null) continue;

                        var tank = block as MyGasTank;
                        if (tank != null)
                        {
                            if (tank.BlockDefinition == null
                                || tank.BlockDefinition.StoredGasId != MyResourceDistributorComponent.HydrogenId) continue;
                            bool tankChanged = false;
                            if (!tank.Enabled) { tank.Enabled = true; tankChanged = true; }
                            var api = (Sandbox.ModAPI.Ingame.IMyGasTank)tank;
                            if (api.Stockpile) { api.Stockpile = false; tankChanged = true; }
                            if (tankChanged) changed++;
                            continue;
                        }

                        if (functional.Enabled) continue;
                        if (block is MyThrust || IsHydrogenEngine(block))
                        {
                            functional.Enabled = true;
                            changed++;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "Fleet spawn: switching on propulsion failed after " + changed + " block(s).");
            }
            return changed;
        }

        // By type name, as HullThrustProbe reads it: MyHydrogenEngine lives in SpaceEngineers.Game.
        private static bool IsHydrogenEngine(MyCubeBlock block)
        {
            return block.BlockDefinition != null
                && block.BlockDefinition.Id.TypeId.ToString().EndsWith("HydrogenEngine", StringComparison.Ordinal);
        }
    }
}
