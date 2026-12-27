using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Sandbox.Engine.Multiplayer;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using VRage.Network;
using VRageMath;
using Factions.Core;

namespace Factions
{
    /// <summary>
    /// Keeps a player ship where it was docked while its station is not standing (<see cref="DockedShipBook"/>).
    ///
    /// <para>The ship is held by making its largest grid static, which SE saves, replicates and collides like any
    /// other station grid. Switching a grid's physics off instead crashed the server natively on a hull with a
    /// piston (<see cref="GridAssembler"/>). Rotor and piston parts stay dynamic, as when a player converts a
    /// ship to a station.</para>
    ///
    /// <para>Only ships in natural gravity are held; with no pull there is nothing to fall into. Ships of the
    /// simulation's fleets, ships somebody is flying, and grids that are already static are left alone.</para>
    ///
    /// <para>The file is per server, beside this instance's tuning: entity ids mean nothing on another shard.
    /// Game thread only.</para>
    /// </summary>
    internal static class DockedShipHold
    {
        private const string FileName = "docked_ships.json";
        private const double SampleSeconds = 5.0;
        private const double SettleSeconds = 1.0;
        private const int CheckEveryTicks = 20;

        private sealed class Release
        {
            public DateTime StartUtc;
            public bool Dynamic;
        }

        private static readonly Func<MyCubeGrid, Action> ToStatic = g => g.ConvertToStatic;
        private static readonly Func<MyCubeGrid, Action> ToDynamic = g => g.OnConvertToDynamic;

        private static DockedShipBook _book;
        private static string _path;
        private static OffThreadFileIo _io;
        private static int _tick;
        private static readonly Dictionary<string, DateTime> NextSample = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private static readonly Dictionary<long, Release> Releases = new Dictionary<long, Release>();
        private static readonly Dictionary<long, DateTime> PilotedSince = new Dictionary<long, DateTime>();
        private static readonly HashSet<long> RelockFailed = new HashSet<long>();

        private static bool On { get { return FeatureSwitch.IsOn(FeatureSwitch.HoldDocked); } }

        /// <summary>Reads the record and holds the ships whose stations did not come back with the world.</summary>
        public static void Open(string instanceDir, OffThreadFileIo io)
        {
            Close();
            _io = io;
            _path = Path.Combine(instanceDir, FileName);
            var book = new DockedShipBook();
            try
            {
                if (File.Exists(_path))
                    book.Load(JsonConvert.DeserializeObject<List<DockedShip>>(File.ReadAllText(_path)));
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, FileName + " could not be read; ships docked before this start are not held.");
            }
            _book = book;

            foreach (DockedShip ship in book.All())
            {
                try
                {
                    MyCubeGrid grid = Find(ship.Grid);
                    Vector3D at = grid != null ? grid.PositionComp.GetPosition() : Vector3D.Zero;
                    double speed = grid != null && grid.Physics != null ? grid.Physics.LinearVelocity.Length() : 0;
                    switch (DockedShipBook.AtLoad(ship, grid != null && grid.Physics != null, grid != null && grid.IsStatic,
                                                  at.X, at.Y, at.Z, speed))
                    {
                        case DockedShipLoad.AlreadyHeld:
                            book.Hold(ship);
                            break;
                        case DockedShipLoad.Hold:
                            if (On && Freeze(grid)) { book.Hold(ship); LogHold(ship, grid, "load"); }
                            else book.Forget(ship.Grid);
                            break;
                        default:
                            book.Forget(ship.Grid);
                            break;
                    }
                }
                catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "Docked ship " + ship.Grid + " could not be held at load."); }
            }
            Save();
        }

        public static void Close()
        {
            _book = null;
            NextSample.Clear();
            Releases.Clear();
            PilotedSince.Clear();
            RelockFailed.Clear();
        }

        /// <summary>True when a standing station's docked ships are due to be read again.</summary>
        public static bool SampleDue(string nodeId, DateTime nowUtc)
        {
            if (_book == null || !On) return false;
            DateTime due;
            if (NextSample.TryGetValue(nodeId, out due) && nowUtc < due) return false;
            NextSample[nodeId] = nowUtc.AddSeconds(SampleSeconds);
            return true;
        }

        public static void Sample(string nodeId, HashSet<long> docked, string design, Vector3D? stationAt)
        {
            if (_book != null) _book.SetDocked(nodeId, Ships(nodeId, docked, design, stationAt));
        }

        /// <summary>The held grids, with their rotor and piston parts, that stood at this station as it is about to
        /// stand again: the spawn's clearance check leaves them where they are. Null when there are none.</summary>
        public static HashSet<long> FittingAsBefore(string nodeId, string design, Vector3D stationAt)
        {
            if (_book == null) return null;
            HashSet<long> fitting = null;
            foreach (DockedShip ship in _book.HeldShips())
            {
                if (ship.Node != nodeId || !DockedShipBook.FitsAsBefore(ship, design, stationAt.X, stationAt.Y, stationAt.Z)) continue;
                MyCubeGrid grid = Find(ship.Grid);
                if (grid == null || !grid.IsStatic) continue;
                if (fitting == null) fitting = new HashSet<long>();
                foreach (MyCubeGrid part in Parts(grid)) fitting.Add(part.EntityId);
            }
            return fitting;
        }

        /// <summary>The player ships among the grids docked at a station. Read before the station closes: closing it
        /// takes the locks with it.</summary>
        public static List<DockedShip> Ships(string nodeId, HashSet<long> docked, string design, Vector3D? stationAt)
        {
            var ships = new List<DockedShip>();
            if (_book == null || !On || nodeId == null || docked == null) return ships;
            var seen = new HashSet<long>();
            foreach (long id in docked)
            {
                MyCubeGrid grid = Find(id);
                if (grid == null || !seen.Add(id)) continue;
                List<MyCubeGrid> parts = Parts(grid);
                MyCubeGrid main = null;
                bool ours = false, anyStatic = false;
                var locks = new List<long>();
                foreach (MyCubeGrid part in parts)
                {
                    seen.Add(part.EntityId);
                    if (SimGridMarks.IsMarked(part.EntityId)) ours = true;
                    if (part.IsStatic) anyStatic = true;
                    if (part.Physics != null && (main == null || part.BlocksCount > main.BlocksCount)) main = part;
                    foreach (MyCubeBlock block in part.GetFatBlocks())
                        if (Locked(block)) locks.Add(block.EntityId);
                }
                if (main == null || ours || anyStatic || !main.Save) continue;
                Vector3D at = main.PositionComp.GetPosition();
                if (MyGravityProviderSystem.CalculateNaturalGravityInPoint(at).LengthSquared() <= 0f) continue;
                var ship = new DockedShip { Grid = main.EntityId, Node = nodeId, X = at.X, Y = at.Y, Z = at.Z, Locks = locks };
                if (stationAt.HasValue)
                {
                    ship.Design = design;
                    ship.StationX = stationAt.Value.X;
                    ship.StationY = stationAt.Value.Y;
                    ship.StationZ = stationAt.Value.Z;
                }
                ships.Add(ship);
            }
            return ships;
        }

        /// <summary>The station has closed: holds the ships that were docked at it.</summary>
        public static void StationClosed(string nodeId, List<DockedShip> ships)
        {
            if (_book == null || nodeId == null) return;
            NextSample.Remove(nodeId);
            foreach (DockedShip held in _book.HeldShips())
                if (held.Node == nodeId) Interrupt(held);
            foreach (DockedShip ship in ships)
            {
                MyCubeGrid grid = Find(ship.Grid);
                if (grid == null || Piloted(grid)) continue;
                if (!Freeze(grid)) { FactionsPlugin.Log.Warn("DOCKED_HOLD_FAILED node=" + nodeId + " grid=" + ship.Grid); continue; }
                _book.Hold(ship);
                LogHold(ship, grid, "station_closed");
            }
            _book.SetDocked(nodeId, null);
            Save();
        }

        /// <summary>The station stands: its held ships are released and locked to it again.</summary>
        public static void StationStood(string nodeId)
        {
            if (_book == null) return;
            foreach (DockedShip ship in _book.HeldShips())
                if (ship.Node == nodeId)
                {
                    RelockFailed.Remove(ship.Grid);
                    Releases[ship.Grid] = new Release { StartUtc = DateTime.UtcNow.AddSeconds(SettleSeconds) };
                }
        }

        public static void Tick(DateTime nowUtc)
        {
            if (_book == null || _book.Count == 0) return;
            bool check = ++_tick % CheckEveryTicks == 0;
            if (!check && Releases.Count == 0) return;
            foreach (DockedShip ship in _book.HeldShips())
            {
                try
                {
                    Release release;
                    if (Releases.TryGetValue(ship.Grid, out release)) StepRelease(ship, release, check, nowUtc);
                    else if (check) Watch(ship, nowUtc);
                }
                catch (Exception ex)
                {
                    FactionsPlugin.Log.Warn(ex, "Held ship " + ship.Grid + " at " + ship.Node + " failed; it is no longer tracked.");
                    Drop(ship);
                }
            }
            if (check) Save();
        }

        private static void Watch(DockedShip ship, DateTime nowUtc)
        {
            MyCubeGrid grid = Find(ship.Grid);
            if (grid == null) { Finish(ship, "gone"); return; }
            if (!grid.IsStatic) { Finish(ship, "converted"); return; }
            if (!Piloted(grid)) { PilotedSince.Remove(ship.Grid); return; }
            DateTime since;
            if (!PilotedSince.TryGetValue(ship.Grid, out since)) PilotedSince[ship.Grid] = since = nowUtc;
            if (!DockedShipBook.ReleaseToPilot((nowUtc - since).TotalSeconds, RelockFailed.Contains(ship.Grid))) return;
            Thaw(grid);
            Finish(ship, "piloted");
        }

        private static void StepRelease(DockedShip ship, Release release, bool check, DateTime nowUtc)
        {
            if (nowUtc < release.StartUtc) return;
            MyCubeGrid grid = Find(ship.Grid);
            if (grid == null) { Finish(ship, "gone"); return; }
            if (!release.Dynamic)
            {
                Thaw(grid);
                release.Dynamic = true;
                release.StartUtc = nowUtc;
            }
            Still(grid);
            if (!check) return;

            int open = 0;
            foreach (long id in ship.Locks)
            {
                MyCubeBlock block;
                if (!MyEntities.TryGetEntityById(id, out block, false) || Locked(block)) continue;
                open++;
                Lock(block);
            }
            // One lock holds a ship; the others may have been on something that is no longer there.
            bool locked = open < ship.Locks.Count && AnyLocked(ship.Locks);
            switch (DockedShipBook.Releasing(locked && (open == 0 || (nowUtc - release.StartUtc).TotalSeconds > DockedShipBook.RelockSeconds / 2),
                                             Piloted(grid), (nowUtc - release.StartUtc).TotalSeconds))
            {
                case DockedShipRelease.Relocked:
                    Finish(ship, "relocked");
                    break;
                case DockedShipRelease.Piloted:
                    Finish(ship, "piloted");
                    break;
                case DockedShipRelease.HoldAgain:
                    Releases.Remove(ship.Grid);
                    RelockFailed.Add(ship.Grid);
                    if (Freeze(grid)) LogHold(ship, grid, "not_relocked");
                    else FactionsPlugin.Log.Warn("DOCKED_HOLD_FAILED node=" + ship.Node + " grid=" + ship.Grid);
                    break;
            }
        }

        /// <summary>The station closed again while the ship was being released.</summary>
        private static void Interrupt(DockedShip ship)
        {
            if (!Releases.Remove(ship.Grid)) return;
            MyCubeGrid grid = Find(ship.Grid);
            if (grid != null && !grid.IsStatic) Freeze(grid);
        }

        private static void Finish(DockedShip ship, string outcome)
        {
            FactionsPlugin.Log.Info("DOCKED_RELEASE node=" + ship.Node + " grid=" + ship.Grid + " outcome=" + outcome);
            Drop(ship);
        }

        private static void Drop(DockedShip ship)
        {
            Releases.Remove(ship.Grid);
            PilotedSince.Remove(ship.Grid);
            RelockFailed.Remove(ship.Grid);
            if (_book != null) _book.Forget(ship.Grid);
        }

        private static void LogHold(DockedShip ship, MyCubeGrid grid, string reason)
        {
            FactionsPlugin.Log.Info("DOCKED_HOLD node=" + ship.Node + " grid=" + ship.Grid + " name='" + grid.DisplayName
                + "' locks=" + ship.Locks.Count + " reason=" + reason);
        }

        private static void Save()
        {
            if (_book == null || !_book.Dirty || _io == null) return;
            _book.Dirty = false;
            _io.ReplaceAtomically(_path, JsonConvert.SerializeObject(_book.All()));
        }

        // ---- the game ------------------------------------------------------------------------------

        private static MyCubeGrid Find(long id)
        {
            MyCubeGrid grid;
            return MyEntities.TryGetEntityById(id, out grid, false) && !grid.Closed && !grid.MarkedForClose ? grid : null;
        }

        private static List<MyCubeGrid> Parts(MyCubeGrid grid)
        {
            var parts = new List<MyCubeGrid>();
            if (MyCubeGridGroups.Static != null && MyCubeGridGroups.Static.Mechanical != null)
                MyCubeGridGroups.Static.Mechanical.GetGroupNodes(grid, parts);
            if (parts.Count == 0) parts.Add(grid);
            return parts;
        }

        private static void Still(MyCubeGrid grid)
        {
            foreach (MyCubeGrid part in Parts(grid))
            {
                if (part.Physics == null || part.IsStatic) continue;
                part.Physics.LinearVelocity = Vector3.Zero;
                part.Physics.AngularVelocity = Vector3.Zero;
            }
        }

        private static bool Freeze(MyCubeGrid grid)
        {
            if (grid.IsStatic) return true;
            if (grid.Physics == null) return false;
            Still(grid);   // SE refuses to convert a moving grid
            MyMultiplayer.RaiseEvent(grid, ToStatic);
            if (!grid.IsStatic) grid.ConvertToStatic();
            return grid.IsStatic;
        }

        private static void Thaw(MyCubeGrid grid)
        {
            if (!grid.IsStatic || grid.Physics == null) return;
            MyMultiplayer.RaiseEvent(grid, ToDynamic);
            if (grid.IsStatic) grid.OnConvertToDynamic();
            GridAssembler.RegroupThrust(grid);
        }

        private static bool Piloted(MyCubeGrid grid)
        {
            if (MySession.Static == null || MySession.Static.Players == null) return false;
            List<MyCubeGrid> parts = null;
            foreach (MyPlayer player in MySession.Static.Players.GetOnlinePlayers())
            {
                var seat = player != null && player.Controller != null ? player.Controller.ControlledEntity as MyShipController : null;
                if (seat == null || !seat.EnableShipControl) continue;
                if (parts == null) parts = Parts(grid);
                if (parts.Contains(seat.CubeGrid)) return true;
            }
            return false;
        }

        private static bool AnyLocked(List<long> blocks)
        {
            foreach (long id in blocks)
            {
                MyCubeBlock block;
                if (MyEntities.TryGetEntityById(id, out block, false) && Locked(block)) return true;
            }
            return false;
        }

        private static bool Locked(MyCubeBlock block)
        {
            var gear = block as SpaceEngineers.Game.ModAPI.IMyLandingGear;
            if (gear != null) return gear.LockMode == SpaceEngineers.Game.ModAPI.Ingame.LandingGearMode.Locked;
            var connector = block as MyShipConnector;
            return connector != null && connector.Connected;
        }

        private static void Lock(MyCubeBlock block)
        {
            var gear = block as SpaceEngineers.Game.ModAPI.IMyLandingGear;
            if (gear != null) { gear.Lock(); return; }
            // A connector first has to find its partner, which SE does on its own every 40 ticks.
            var connector = block as MyShipConnector;
            if (connector != null && connector.InConstraint) connector.TryConnect();
        }
    }
}
