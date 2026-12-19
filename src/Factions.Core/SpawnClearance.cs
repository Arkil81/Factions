using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// A grid's rigid frame in world space, in SE's grid-local convention: X is Right, Y is Up and Z is
    /// Backward, so a block at cell c has its centre at <c>c * cellSize</c> along those axes.
    /// </summary>
    public struct ClearanceFrame
    {
        public Vec3 Origin, Right, Up, Backward;

        public ClearanceFrame(Vec3 origin, Vec3 right, Vec3 up, Vec3 backward)
        {
            Origin = origin; Right = right; Up = up; Backward = backward;
        }

        /// <summary>SE's <c>MatrixD.CreateWorld(origin, forward, up)</c>: Right = forward x up,
        /// Backward = -forward.</summary>
        public static ClearanceFrame FromForwardUp(Vec3 origin, Vec3 forward, Vec3 up)
        {
            Vec3 f = Norm(forward), u = Norm(up);
            Vec3 r = Norm(Cross(f, u));
            return new ClearanceFrame(origin, r, u, new Vec3(-f.X, -f.Y, -f.Z));
        }

        public Vec3 ToWorld(Vec3 local)
        {
            return new Vec3(
                Origin.X + Right.X * local.X + Up.X * local.Y + Backward.X * local.Z,
                Origin.Y + Right.Y * local.X + Up.Y * local.Y + Backward.Y * local.Z,
                Origin.Z + Right.Z * local.X + Up.Z * local.Y + Backward.Z * local.Z);
        }

        public Vec3 ToLocal(Vec3 world)
        {
            double dx = world.X - Origin.X, dy = world.Y - Origin.Y, dz = world.Z - Origin.Z;
            return new Vec3(dx * Right.X + dy * Right.Y + dz * Right.Z,
                            dx * Up.X + dy * Up.Y + dz * Up.Z,
                            dx * Backward.X + dy * Backward.Y + dz * Backward.Z);
        }

        /// <summary>The frame moved by <paramref name="offset"/> in world space.</summary>
        public ClearanceFrame Translated(Vec3 offset)
        {
            return new ClearanceFrame(new Vec3(Origin.X + offset.X, Origin.Y + offset.Y, Origin.Z + offset.Z),
                                      Right, Up, Backward);
        }

        internal static Vec3 Cross(Vec3 a, Vec3 b)
        {
            return new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        }

        internal static Vec3 Norm(Vec3 v)
        {
            double l = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            return l > 1e-12 ? new Vec3(v.X / l, v.Y / l, v.Z / l) : v;
        }
    }

    /// <summary>One block's extent in its grid's cells, inclusive at both ends (SE's slim-block
    /// <c>Min</c>..<c>Max</c>).</summary>
    public struct ClearanceBlock
    {
        public int MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

        public ClearanceBlock(int minX, int minY, int minZ, int maxX, int maxY, int maxZ)
        {
            MinX = Math.Min(minX, maxX); MaxX = Math.Max(minX, maxX);
            MinY = Math.Min(minY, maxY); MaxY = Math.Max(minY, maxY);
            MinZ = Math.Min(minZ, maxZ); MaxZ = Math.Max(minZ, maxZ);
        }

        public static ClearanceBlock Cell(int x, int y, int z) { return new ClearanceBlock(x, y, z, x, y, z); }
    }

    /// <summary>
    /// The cells one grid's blocks occupy, in that grid's own frame. Built once per grid from its block
    /// list; answers "is this grid-local point inside a block" by cell lookup.
    /// </summary>
    public sealed class ClearanceGrid
    {
        private const int Bias = 1 << 20;
        private readonly HashSet<long> _cells;
        private readonly List<long> _cellList;

        public ClearanceFrame Frame { get; private set; }
        public double CellSizeM { get; private set; }
        public int CellCount { get { return _cellList.Count; } }

        /// <summary>Grid-local bounds of every block, in metres, cell edges included.</summary>
        public Vec3 LocalMin { get; private set; }
        public Vec3 LocalMax { get; private set; }

        public ClearanceGrid(ClearanceFrame frame, double cellSizeM, IEnumerable<ClearanceBlock> blocks)
            : this(frame, cellSizeM, new HashSet<long>(), new List<long>())
        {
            int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue;
            int maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
            foreach (ClearanceBlock b in blocks)
            {
                for (int x = b.MinX; x <= b.MaxX; x++)
                for (int y = b.MinY; y <= b.MaxY; y++)
                for (int z = b.MinZ; z <= b.MaxZ; z++)
                {
                    long key = Key(x, y, z);
                    if (_cells.Add(key)) _cellList.Add(key);
                }
                if (b.MinX < minX) minX = b.MinX; if (b.MaxX > maxX) maxX = b.MaxX;
                if (b.MinY < minY) minY = b.MinY; if (b.MaxY > maxY) maxY = b.MaxY;
                if (b.MinZ < minZ) minZ = b.MinZ; if (b.MaxZ > maxZ) maxZ = b.MaxZ;
            }
            if (_cellList.Count == 0) { LocalMin = new Vec3(0, 0, 0); LocalMax = new Vec3(0, 0, 0); return; }
            double h = cellSizeM * 0.5;
            LocalMin = new Vec3(minX * cellSizeM - h, minY * cellSizeM - h, minZ * cellSizeM - h);
            LocalMax = new Vec3(maxX * cellSizeM + h, maxY * cellSizeM + h, maxZ * cellSizeM + h);
        }

        private ClearanceGrid(ClearanceFrame frame, double cellSizeM, HashSet<long> cells, List<long> list)
        {
            Frame = frame;
            CellSizeM = cellSizeM > 0 ? cellSizeM : 2.5;
            _cells = cells;
            _cellList = list;
        }

        /// <summary>The same blocks standing at another frame; the cell set is shared, not copied.</summary>
        public ClearanceGrid At(ClearanceFrame frame)
        {
            var g = new ClearanceGrid(frame, CellSizeM, _cells, _cellList);
            g.LocalMin = LocalMin;
            g.LocalMax = LocalMax;
            return g;
        }

        /// <summary>True when the grid-local point lies in an occupied cell.</summary>
        public bool OccupiesLocal(Vec3 local)
        {
            int x = (int)Math.Floor(local.X / CellSizeM + 0.5);
            int y = (int)Math.Floor(local.Y / CellSizeM + 0.5);
            int z = (int)Math.Floor(local.Z / CellSizeM + 0.5);
            return _cells.Contains(Key(x, y, z));
        }

        /// <summary>World-space centre of the block bounds.</summary>
        public Vec3 WorldCentre
        {
            get
            {
                return Frame.ToWorld(new Vec3((LocalMin.X + LocalMax.X) * 0.5, (LocalMin.Y + LocalMax.Y) * 0.5,
                                              (LocalMin.Z + LocalMax.Z) * 0.5));
            }
        }

        /// <summary>World-space centre of the occupied cell nearest to <paramref name="world"/>; false for a
        /// grid with no blocks. Linear in the cell count: a diagnostic, not for a per-tick path.</summary>
        public bool TryNearestCellWorld(Vec3 world, out Vec3 cellWorld)
        {
            cellWorld = new Vec3(0, 0, 0);
            if (_cellList.Count == 0) return false;
            Vec3 local = Frame.ToLocal(world);
            double best = double.MaxValue;
            for (int i = 0; i < _cellList.Count; i++)
            {
                int x, y, z;
                CellAt(i, out x, out y, out z);
                double dx = x * CellSizeM - local.X, dy = y * CellSizeM - local.Y, dz = z * CellSizeM - local.Z;
                double d2 = dx * dx + dy * dy + dz * dz;
                if (d2 < best) { best = d2; cellWorld = Frame.ToWorld(new Vec3(x * CellSizeM, y * CellSizeM, z * CellSizeM)); }
            }
            return true;
        }

        internal void CellAt(int index, out int x, out int y, out int z)
        {
            long k = _cellList[index];
            x = (int)((k >> 42) & 0x1FFFFF) - Bias;
            y = (int)((k >> 21) & 0x1FFFFF) - Bias;
            z = (int)(k & 0x1FFFFF) - Bias;
        }

        private static long Key(int x, int y, int z)
        {
            return ((long)((x + Bias) & 0x1FFFFF) << 42) | ((long)((y + Bias) & 0x1FFFFF) << 21) | (long)((z + Bias) & 0x1FFFFF);
        }
    }

    /// <summary>A grid standing near a station's spawn point, as the clearance probe sees it.</summary>
    public sealed class ClearanceCandidate
    {
        public long Id;
        public string Name;
        /// <summary>Was in the physical group of this node's previous station when it closed: connector,
        /// landing gear or merge. Such a grid never moves the spawn.</summary>
        public bool Docked;
        public ClearanceGrid Grid;
    }

    public enum ClearanceOutcome
    {
        /// <summary>No grid's blocks overlap the station's: it spawns where it stands.</summary>
        Clear = 0,
        /// <summary>A grid that was not docked to the station overlaps its blocks: the spawn moves.</summary>
        Obstructed = 1,
    }

    public sealed class ClearanceVerdict
    {
        public ClearanceOutcome Outcome;
        /// <summary>The first undocked grid whose blocks overlap the station's, when obstructed.</summary>
        public ClearanceCandidate Obstruction;
        /// <summary>Docked grids whose blocks overlap the station's; the host moves each of them out
        /// before the station spawns.</summary>
        public List<ClearanceCandidate> DockedInside = new List<ClearanceCandidate>();
        /// <summary>Grids examined, and how many of them overlap no station block.</summary>
        public int Examined;
        public int Untouched;
    }

    /// <summary>
    /// Whether a station can spawn where it stands, judged on blocks rather than boxes (FAC-690).
    ///
    /// <para>The station's footprint is every cell its design's blocks occupy, on every grid of the
    /// design, at the spawn transform. A nearby grid obstructs only when one of its blocks occupies the
    /// same space as one of the station's by more than <see cref="ContactToleranceCells"/> of a cell, so
    /// a ship in a hangar bay, between two arms or over a pad does not, and neither does a ship whose
    /// connector or landing gear meets the station's face to face. Tested both ways, so a large-grid
    /// block is caught against small-grid station parts and the reverse.</para>
    ///
    /// <para>A grid that was docked to this node's previous station is exempt from moving the spawn
    /// whatever it overlaps. When it does overlap -- it drifted or fell into the footprint after the
    /// station holding it closed -- the station still spawns in place and the ship is moved out
    /// instead (<see cref="TryPushOut"/>), so the spawn is never into it.</para>
    /// </summary>
    public static class SpawnClearance
    {
        /// <summary>Penetration tolerated before two blocks count as colliding, in cells of the grid
        /// being sampled: a face-to-face contact is not a collision.</summary>
        public const double ContactToleranceCells = 0.25;

        /// <summary>Step a docked grid is moved out by, per try.</summary>
        public const double PushStepM = 2.5;

        /// <summary>Furthest a docked grid is moved before the probe gives up and treats it as an
        /// ordinary obstruction.</summary>
        public const double MaxPushM = 200.0;

        public static ClearanceVerdict Judge(IList<ClearanceGrid> station, IList<ClearanceCandidate> candidates)
        {
            var v = new ClearanceVerdict();
            if (candidates == null) return v;
            for (int i = 0; i < candidates.Count; i++)
            {
                ClearanceCandidate c = candidates[i];
                if (c == null || c.Grid == null) continue;
                v.Examined++;
                if (!Collides(station, c.Grid)) { v.Untouched++; continue; }
                if (c.Docked) { v.DockedInside.Add(c); continue; }
                if (v.Obstruction == null) v.Obstruction = c;
            }
            v.Outcome = v.Obstruction != null ? ClearanceOutcome.Obstructed : ClearanceOutcome.Clear;
            return v;
        }

        /// <summary>True when any of <paramref name="grid"/>'s blocks overlaps a block of any station
        /// grid.</summary>
        public static bool Collides(IList<ClearanceGrid> station, ClearanceGrid grid)
        {
            if (station == null || grid == null || grid.CellCount == 0) return false;
            for (int i = 0; i < station.Count; i++)
            {
                ClearanceGrid s = station[i];
                if (s == null || s.CellCount == 0) continue;
                if (!BoundsOverlap(s, grid)) continue;
                if (AnySampleInside(grid, s) || AnySampleInside(s, grid)) return true;
            }
            return false;
        }

        /// <summary>
        /// The smallest move of <paramref name="candidate"/> straight away from the station that leaves
        /// its blocks clear of every station block: along the line from the station's first grid's
        /// origin through the candidate's centre, in <see cref="PushStepM"/> steps up to
        /// <see cref="MaxPushM"/>. False when nothing within reach is clear.
        /// </summary>
        public static bool TryPushOut(IList<ClearanceGrid> station, ClearanceCandidate candidate, out Vec3 offset)
        {
            offset = new Vec3(0, 0, 0);
            if (station == null || station.Count == 0 || candidate == null || candidate.Grid == null) return false;
            if (!Collides(station, candidate.Grid)) return true;

            Vec3 from = station[0].Frame.Origin;
            Vec3 to = candidate.Grid.WorldCentre;
            Vec3 dir = new Vec3(to.X - from.X, to.Y - from.Y, to.Z - from.Z);
            if (dir.X * dir.X + dir.Y * dir.Y + dir.Z * dir.Z < 1e-6) dir = station[0].Frame.Up;
            dir = ClearanceFrame.Norm(dir);

            int steps = (int)Math.Ceiling(MaxPushM / PushStepM);
            for (int i = 1; i <= steps; i++)
            {
                double d = i * PushStepM;
                Vec3 o = new Vec3(dir.X * d, dir.Y * d, dir.Z * d);
                ClearanceGrid moved = candidate.Grid.At(candidate.Grid.Frame.Translated(o));
                if (!Collides(station, moved)) { offset = o; return true; }
            }
            return false;
        }

        // Each occupied cell of 'src' is sampled at its centre and at the eight points a quarter cell in
        // from its corners. Any sample landing in an occupied cell of 'dst' is a collision.
        private static bool AnySampleInside(ClearanceGrid src, ClearanceGrid dst)
        {
            double cs = src.CellSizeM;
            double q = (0.5 - ContactToleranceCells) * cs;
            double margin = cs;
            Vec3 dMin = dst.LocalMin, dMax = dst.LocalMax;
            int n = src.CellCount;
            for (int i = 0; i < n; i++)
            {
                int cx, cy, cz;
                src.CellAt(i, out cx, out cy, out cz);
                Vec3 centreW = src.Frame.ToWorld(new Vec3(cx * cs, cy * cs, cz * cs));
                Vec3 c = dst.Frame.ToLocal(centreW);
                if (c.X < dMin.X - margin || c.X > dMax.X + margin
                    || c.Y < dMin.Y - margin || c.Y > dMax.Y + margin
                    || c.Z < dMin.Z - margin || c.Z > dMax.Z + margin) continue;
                if (dst.OccupiesLocal(c)) return true;
                for (int k = 0; k < 8; k++)
                {
                    double ox = (k & 1) == 0 ? -q : q;
                    double oy = (k & 2) == 0 ? -q : q;
                    double oz = (k & 4) == 0 ? -q : q;
                    Vec3 p = dst.Frame.ToLocal(src.Frame.ToWorld(new Vec3(cx * cs + ox, cy * cs + oy, cz * cs + oz)));
                    if (dst.OccupiesLocal(p)) return true;
                }
            }
            return false;
        }

        // Broad phase: the corners of b's block bounds carried into a's frame, against a's block bounds.
        private static bool BoundsOverlap(ClearanceGrid a, ClearanceGrid b)
        {
            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (int k = 0; k < 8; k++)
            {
                Vec3 l = new Vec3((k & 1) == 0 ? b.LocalMin.X : b.LocalMax.X,
                                  (k & 2) == 0 ? b.LocalMin.Y : b.LocalMax.Y,
                                  (k & 4) == 0 ? b.LocalMin.Z : b.LocalMax.Z);
                Vec3 p = a.Frame.ToLocal(b.Frame.ToWorld(l));
                if (p.X < minX) minX = p.X; if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y; if (p.Y > maxY) maxY = p.Y;
                if (p.Z < minZ) minZ = p.Z; if (p.Z > maxZ) maxZ = p.Z;
            }
            return maxX > a.LocalMin.X && minX < a.LocalMax.X
                && maxY > a.LocalMin.Y && minY < a.LocalMax.Y
                && maxZ > a.LocalMin.Z && minZ < a.LocalMax.Z;
        }
    }
}
