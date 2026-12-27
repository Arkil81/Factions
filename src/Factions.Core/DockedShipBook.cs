using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One player ship docked at a materialised station, or held still because that station closed.</summary>
    public sealed class DockedShip
    {
        /// <summary>The largest grid of the ship's mechanical group: the one that is held.</summary>
        public long Grid;
        public string Node;
        public double X, Y, Z;
        /// <summary>Landing gear and connectors that were locked, to be locked again on release.</summary>
        public List<long> Locks = new List<long>();
        /// <summary>The ship was made static by us and is still owed a release.</summary>
        public bool Held;
        /// <summary>The station's design and where it stood; null when that is not known.</summary>
        public string Design;
        public double StationX, StationY, StationZ;
    }

    /// <summary>What to do with a recorded ship when its world loads.</summary>
    public enum DockedShipLoad
    {
        /// <summary>No such grid: drop the record.</summary>
        Forget,
        /// <summary>The grid is not where it was recorded, or it is moving: leave it alone and drop the record.</summary>
        LeaveAlone,
        /// <summary>Make it static.</summary>
        Hold,
        /// <summary>The save already has it static: keep the record so that it is released.</summary>
        AlreadyHeld,
    }

    public enum DockedShipRelease
    {
        /// <summary>Keep the ship at rest and keep trying its locks.</summary>
        Wait,
        /// <summary>Every lock took.</summary>
        Relocked,
        /// <summary>A pilot has the controls.</summary>
        Piloted,
        /// <summary>The locks did not take in time and nobody is flying it.</summary>
        HoldAgain,
    }

    /// <summary>
    /// The player ships docked at this server's materialised stations. A station's grid is closed when nobody is
    /// near it and is never saved, so a ship locked to it is left with nothing to hang from, on a despawn and
    /// again on every server restart; in natural gravity it falls. The host holds such a ship static until the
    /// station stands again or a pilot takes it. This is the record of which ships those are; it must outlive
    /// the process, because a restart saves the ship and not the station.
    /// </summary>
    public sealed class DockedShipBook
    {
        /// <summary>A loaded ship this far from where it was recorded is not the ship at the dock.</summary>
        public const double SamePlaceM = 5.0;
        public const double AtRestMps = 1.0;
        public const double SameStationM = 0.1;
        /// <summary>A pilot found in the seat of a held ship has it released only after this long. A player who
        /// logged off in the seat is back in it before the station stands.</summary>
        public const double PilotGraceSeconds = 15.0;
        /// <summary>How long a released ship is kept at rest while its locks are retried.</summary>
        public const double RelockSeconds = 5.0;

        private readonly Dictionary<long, DockedShip> _ships = new Dictionary<long, DockedShip>();

        /// <summary>Set by any change; the host clears it when it writes the file.</summary>
        public bool Dirty { get; set; }
        public int Count { get { return _ships.Count; } }

        public void Load(IEnumerable<DockedShip> ships)
        {
            _ships.Clear();
            if (ships != null)
                foreach (DockedShip s in ships)
                {
                    if (s == null || s.Grid == 0) continue;
                    if (s.Locks == null) s.Locks = new List<long>();
                    _ships[s.Grid] = s;
                }
            Dirty = false;
        }

        public List<DockedShip> All() { return new List<DockedShip>(_ships.Values); }

        public List<DockedShip> HeldShips()
        {
            var held = new List<DockedShip>();
            foreach (DockedShip s in _ships.Values) if (s.Held) held.Add(s);
            return held;
        }

        /// <summary>What is docked at a standing station now. Replaces the node's earlier docked ships; a held ship
        /// is never replaced, as it is still owed its release.</summary>
        public void SetDocked(string node, IList<DockedShip> docked)
        {
            if (node == null) return;
            var now = new HashSet<long>();
            if (docked != null)
                foreach (DockedShip s in docked)
                {
                    if (s == null || s.Grid == 0) continue;
                    now.Add(s.Grid);
                    DockedShip old;
                    if (_ships.TryGetValue(s.Grid, out old) && (old.Held || Same(old, s, node))) continue;
                    s.Node = node;
                    s.Held = false;
                    _ships[s.Grid] = s;
                    Dirty = true;
                }

            List<long> gone = null;
            foreach (DockedShip s in _ships.Values)
                if (!s.Held && s.Node == node && !now.Contains(s.Grid)) (gone ?? (gone = new List<long>())).Add(s.Grid);
            if (gone != null) foreach (long id in gone) Forget(id);
        }

        public void Hold(DockedShip ship)
        {
            if (ship == null || ship.Grid == 0) return;
            ship.Held = true;
            _ships[ship.Grid] = ship;
            Dirty = true;
        }

        public void Forget(long grid)
        {
            if (_ships.Remove(grid)) Dirty = true;
        }

        public static DockedShipLoad AtLoad(DockedShip ship, bool exists, bool isStatic, double x, double y, double z,
                                            double speedMps)
        {
            if (!exists) return DockedShipLoad.Forget;
            // Only a moving ship is ever recorded as docked, so a static one was held by us after the last write.
            if (isStatic) return DockedShipLoad.AlreadyHeld;
            double dx = x - ship.X, dy = y - ship.Y, dz = z - ship.Z;
            if (dx * dx + dy * dy + dz * dz > SamePlaceM * SamePlaceM || speedMps > AtRestMps)
                return DockedShipLoad.LeaveAlone;
            return DockedShipLoad.Hold;
        }

        /// <summary>Whether a held ship whose station is not standing is released to its pilot.</summary>
        public static bool ReleaseToPilot(double pilotedSeconds, bool relockFailed)
        {
            return pilotedSeconds >= (relockFailed ? 0.0 : PilotGraceSeconds);
        }

        public static DockedShipRelease Releasing(bool allLocked, bool piloted, double elapsedSeconds)
        {
            if (allLocked) return DockedShipRelease.Relocked;
            if (elapsedSeconds < RelockSeconds) return DockedShipRelease.Wait;
            return piloted ? DockedShipRelease.Piloted : DockedShipRelease.HoldAgain;
        }

        /// <summary>The station coming back is the one the ship was docked at, in the same place. The ship has not
        /// moved since, so it is not in that station's way however close its blocks are: a locked ship touches.</summary>
        public static bool FitsAsBefore(DockedShip ship, string design, double x, double y, double z)
        {
            if (ship == null || !ship.Held || ship.Design == null || ship.Design != design) return false;
            double dx = x - ship.StationX, dy = y - ship.StationY, dz = z - ship.StationZ;
            return dx * dx + dy * dy + dz * dz <= SameStationM * SameStationM;
        }

        private static bool Same(DockedShip a, DockedShip b, string node)
        {
            if (a.Node != node || a.Locks.Count != b.Locks.Count || a.Design != b.Design) return false;
            if (a.StationX != b.StationX || a.StationY != b.StationY || a.StationZ != b.StationZ) return false;
            double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
            if (dx * dx + dy * dy + dz * dz > 1.0) return false;
            for (int i = 0; i < a.Locks.Count; i++) if (!b.Locks.Contains(a.Locks[i])) return false;
            return true;
        }
    }
}
