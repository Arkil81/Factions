using System.Collections.Generic;

namespace Factions.Wire
{
    /// <summary>
    /// Which of SE's own HUD markers a Factions scanner contact stands for, so the client can draw
    /// the contact and drop the vanilla marker instead of printing both on one object.
    ///
    /// <para>SE adds three kinds of marker that can describe something the scanner also shows: a
    /// broadcasting block on a streamed grid, a broadcaster too far away to be streamed (a proxy at
    /// a position), and a GPS. A contact covers:</para>
    /// <list type="bullet">
    /// <item>a grid whose id is the contact's entity id, always;</item>
    /// <item>a <b>static</b> grid within <see cref="PlaceToleranceM"/> of a place contact that has a
    /// structure (station, outpost, refinery, fuel depot) -- a node's anchor and its station grid
    /// are not the same point;</item>
    /// <item>a moving grid, a proxy or a GPS within the tolerance of the contact's class.</item>
    /// </list>
    ///
    /// <para><b>Ownership must agree</b> for grids and proxies: a contact the viewer owns covers only
    /// the viewer's own markers, and one the viewer does not own covers only markers the viewer does
    /// not own. That keeps a player's own base beside an NPC station on the HUD. Only that one line
    /// is drawn, because SE's relation and the Factions relation are computed separately and need not
    /// agree on neutral against hostile. A GPS is the player's own whatever it marks, so it is
    /// matched on position alone.</para>
    /// </summary>
    public sealed class HudOverride
    {
        /// <summary>How far a station grid or a GPS may sit from the node it belongs to.</summary>
        public const double PlaceToleranceM = 2000.0;

        /// <summary>How far a moving contact's drawn position may sit from the vanilla marker for the
        /// same hull: dead reckoning against SE's synced broadcaster position.</summary>
        public const double MobileToleranceM = 1000.0;

        private struct Entry
        {
            public double X, Y, Z;
            public long EntityId;
            public byte Kind;
            public bool Own;
        }

        private readonly List<Entry> _entries = new List<Entry>();

        public int Count { get { return _entries.Count; } }

        public void Clear() { _entries.Clear(); }

        /// <summary>Records one contact the HUD is showing, at the position it is drawn.</summary>
        public void Add(double x, double y, double z, long entityId, byte kind, byte relation)
        {
            _entries.Add(new Entry
            {
                X = x, Y = y, Z = z, EntityId = entityId, Kind = kind, Own = relation == (byte)WireRelation.Own,
            });
        }

        /// <summary>A node rather than something that moves: station, outpost, field, refinery,
        /// fuel depot (<c>ScannerContactKind</c> 0-6).</summary>
        public static bool IsPlace(byte kind) { return kind <= 6; }

        /// <summary>A place that is built rather than a field, and so can have a grid of its own.</summary>
        public static bool HasStructure(byte kind) { return kind == 0 || kind == 1 || kind == 5 || kind == 6; }

        /// <summary>Whether a broadcasting block on grid <paramref name="gridId"/>, at the given
        /// position, is already shown by a contact.</summary>
        public bool CoversGrid(long gridId, double x, double y, double z, bool isStatic, bool ownedByViewer)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (gridId != 0 && e.EntityId == gridId) return true;
                if (e.Own != ownedByViewer) continue;
                if (isStatic)
                {
                    if (HasStructure(e.Kind) && Within(e, x, y, z, PlaceToleranceM)) return true;
                }
                else if (!IsPlace(e.Kind) && e.EntityId == 0 && Within(e, x, y, z, MobileToleranceM))
                {
                    // A contact with an entity id is a streamed grid, and that grid was not this one.
                    return true;
                }
            }
            return false;
        }

        /// <summary>Whether a marker at a bare position (a proxy broadcaster, a GPS) is already shown
        /// by a contact. <paramref name="ownedByViewer"/> null skips the ownership check.</summary>
        public bool CoversPoint(double x, double y, double z, bool? ownedByViewer)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (ownedByViewer.HasValue && e.Own != ownedByViewer.Value) continue;
                if (Within(e, x, y, z, IsPlace(e.Kind) ? PlaceToleranceM : MobileToleranceM)) return true;
            }
            return false;
        }

        /// <summary>The held contact nearest a position, for diagnostics: false when the set is empty.</summary>
        public bool Nearest(double x, double y, double z, out double distanceM, out byte kind, out bool own, out long entityId)
        {
            distanceM = double.MaxValue; kind = 0; own = false; entityId = 0;
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                double dx = e.X - x, dy = e.Y - y, dz = e.Z - z;
                double d = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (d < distanceM) { distanceM = d; kind = e.Kind; own = e.Own; entityId = e.EntityId; }
            }
            return _entries.Count > 0;
        }

        private static bool Within(Entry e, double x, double y, double z, double tolerance)
        {
            double dx = e.X - x, dy = e.Y - y, dz = e.Z - z;
            return dx * dx + dy * dy + dz * dz <= tolerance * tolerance;
        }
    }
}
