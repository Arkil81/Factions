using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using Factions.Core;
using HarmonyLib;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using Sandbox.Game.Entities.Blocks;
using VRage;
using VRage.Game;
using VRage.Game.Entity;
using VRage.ObjectBuilders;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// <c>factions bench dock</c>: a small ship locked by landing gear to a standing station, so what happens to a
    /// docked ship when its station closes can be seen with nobody online. Park a phantom at the node first; the
    /// station must be standing. The ship carries a turning rotor: Havok puts a hull with nothing moving on it to
    /// sleep, and a sleeping hull hangs in gravity where an awake one falls. Unlike other bench grids the ship is saved, since a restart is one of the cases.
    /// It is found again by its name, so <c>clear</c> works after one.
    /// </summary>
    internal static class BenchDock
    {
        private const string Usage = "bench dock add <node> | bench dock lock | bench dock status | bench dock clear";
        private const string Name = "bench-dock";
        private const int ClearCells = 8;

        private static readonly MethodInfo AddTop = AccessTools.Method(typeof(MyMechanicalConnectionBlockBase), "DoRecreateTop");

        internal static string Handle(string[] t)
        {
            string sub = t.Length > 3 ? t[3].ToLowerInvariant() : "status";
            if (MySession.Static == null) return "bench dock: no session loaded.";
            switch (sub)
            {
                case "add": return t.Length > 4 ? Add(t[4]) : Usage;
                case "lock": return Lock();
                case "status": return Status();
                case "clear": return Clear();
                default: return Usage;
            }
        }

        private static string Add(string nodeId)
        {
            FactionRuntime rt = FactionsPlugin.Instance != null ? FactionsPlugin.Instance.Runtime : null;
            if (rt == null) return "bench dock: no session loaded.";
            MyCubeGrid station;
            if (!MyEntities.TryGetEntityById(rt.BenchStationGridId(nodeId), out station, false))
                return "bench dock: no station stands at '" + nodeId + "'.";
            if (station.GridSizeEnum != MyCubeSize.Large) return "bench dock: that station is not a large grid.";

            Vector3I cell;
            if (!FreeTop(station, out cell)) return "bench dock: no block of that station has clear space above it.";
            MatrixD at = station.WorldMatrix;
            at.Translation = station.GridIntegerToWorld(cell + Vector3I.Up);

            var blocks = new List<MyObjectBuilder_CubeBlock>
            {
                Block(typeof(MyObjectBuilder_LandingGear), "LargeBlockLandingGear", Vector3I.Zero),
                Block(typeof(MyObjectBuilder_CubeBlock), "LargeBlockArmorBlock", new Vector3I(0, 1, 0)),
                Block(typeof(MyObjectBuilder_CubeBlock), "LargeBlockArmorBlock", new Vector3I(0, 2, 0)),
                Block(typeof(MyObjectBuilder_BatteryBlock), "LargeBlockBatteryBlock", new Vector3I(0, 3, 0)),
                Block(typeof(MyObjectBuilder_MotorStator), "LargeStator", new Vector3I(0, 4, 0)),
            };
            var builder = new MyObjectBuilder_CubeGrid
            {
                EntityId = MyEntityIdentifier.AllocateId(),
                GridSizeEnum = MyCubeSize.Large,
                IsStatic = false,
                PersistentFlags = MyPersistentEntityFlags2.InScene | MyPersistentEntityFlags2.Enabled,
                PositionAndOrientation = new MyPositionAndOrientation(at),
                DisplayName = Name,
                CubeBlocks = blocks,
                GridGeneralDamageModifier = 0f,   // SE's trash cleaner skips an indestructible grid
            };
            var grid = MyEntities.CreateFromObjectBuilderAndAdd(builder, true) as MyCubeGrid;
            if (grid == null) return "bench dock: the ship did not spawn.";
            foreach (MyCubeBlock b in grid.GetFatBlocks())
                if (b is MyMotorStator && AddTop != null) AddTop.Invoke(b, new object[] { 0L, MyMechanicalConnectionBlockBase.MyTopBlockSize.Normal, true });
            return "bench dock: spawned " + grid.EntityId + " on " + station.EntityId + " at " + nodeId + ". " + Lock();
        }

        /// <summary>The highest cell of the station with clear space above it.</summary>
        private static bool FreeTop(MyCubeGrid station, out Vector3I best)
        {
            best = Vector3I.Zero;
            bool found = false;
            foreach (MySlimBlock b in station.GetBlocks())
            {
                if (b.FatBlock != null) continue;   // armour: a full face for the gear to stand on
                Vector3I c = b.Max;
                if (found && c.Y <= best.Y) continue;
                bool clear = true;
                for (int x = -1; x <= 1 && clear; x++)
                    for (int z = -1; z <= 1 && clear; z++)
                        for (int y = 1; y <= ClearCells && clear; y++)
                            if (station.GetCubeBlock(c + new Vector3I(x, y, z)) != null) clear = false;
                if (!clear) continue;
                best = c;
                found = true;
            }
            return found;
        }

        private static MyObjectBuilder_CubeBlock Block(Type type, string subtype, Vector3I min)
        {
            var b = (MyObjectBuilder_CubeBlock)MyObjectBuilderSerializer.CreateNewObject(type, subtype);
            b.SubtypeName = subtype;
            b.EntityId = MyEntityIdentifier.AllocateId();
            b.Min = min;
            b.BlockOrientation = new SerializableBlockOrientation(Base6Directions.Direction.Forward, Base6Directions.Direction.Up);
            var battery = b as MyObjectBuilder_BatteryBlock;
            if (battery != null) { battery.CurrentStoredPower = 1f; battery.ProducerEnabled = true; }
            var gear = b as MyObjectBuilder_LandingGear;
            if (gear != null) gear.AutoLock = false;   // an auto-locking gear takes the new station by itself
            var rotor = b as MyObjectBuilder_MotorStator;
            if (rotor != null) { rotor.TargetVelocity = 0.5f; rotor.Torque = 1e6f; rotor.BrakingTorque = 0f; rotor.Enabled = true; }
            return b;
        }

        private static string Lock()
        {
            foreach (MyCubeGrid g in Ships())
                foreach (MyCubeBlock b in g.GetFatBlocks())
                {
                    var gear = b as SpaceEngineers.Game.ModAPI.IMyLandingGear;
                    if (gear != null) gear.Lock();
                }
            return Status();
        }

        private static string Status()
        {
            var sb = new StringBuilder("bench dock:");
            foreach (MyCubeGrid g in Ships())
            {
                Vector3D p = g.PositionComp.GetPosition();
                sb.Append(" grid=").Append(g.EntityId).Append(" static=").Append(g.IsStatic)
                  .Append(" pos=").Append(F(p.X)).Append(',').Append(F(p.Y)).Append(',').Append(F(p.Z))
                  .Append(" speed=").Append(F(g.Physics != null ? g.Physics.LinearVelocity.Length() : 0));
                sb.Append(" awake=").Append(g.Physics != null && g.Physics.RigidBody != null && g.Physics.RigidBody.IsActive);
                foreach (MyCubeBlock b in g.GetFatBlocks())
                {
                    var stator = b as MyMotorStator;
                    if (stator != null) sb.Append(" rotor=").Append(stator.TopGrid != null ? F(stator.TopGrid.Physics != null ? stator.TopGrid.Physics.AngularVelocity.Length() : -1) : "bare");
                    var gear = b as SpaceEngineers.Game.ModAPI.IMyLandingGear;
                    if (gear == null) continue;
                    var to = gear.GetAttachedEntity();
                    sb.Append(" gear=").Append(gear.LockMode).Append(" to=").Append(to != null ? to.EntityId : 0);
                }
            }
            return sb.Length == 11 ? "bench dock: none out." : sb.ToString();
        }

        private static string Clear()
        {
            int closed = 0;
            foreach (MyCubeGrid g in Ships())
            {
                foreach (MyCubeBlock b in g.GetFatBlocks())
                {
                    var stator = b as MyMotorStator;
                    if (stator != null && stator.TopGrid != null) stator.TopGrid.Close();
                }
                g.Close();
                closed++;
            }
            return "bench dock: closed " + closed + ".";
        }

        private static List<MyCubeGrid> Ships()
        {
            var ships = new List<MyCubeGrid>();
            foreach (MyEntity e in MyEntities.GetEntities())
            {
                var g = e as MyCubeGrid;
                if (g != null && !g.Closed && !g.MarkedForClose && g.DisplayName == Name) ships.Add(g);
            }
            return ships;
        }

        private static string F(double v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
    }
}
