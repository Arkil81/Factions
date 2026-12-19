using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>A planet catalogue that also knows the shape of the ground. Optional: a catalogue
    /// without it (the offline sim, most test fixtures) routes exactly as it did before terrain
    /// was mapped.</summary>
    public interface ITerrainCatalogue
    {
        /// <summary>The ground map of <paramref name="body"/>, or null when it has none — not
        /// mapped, or not mapped yet.</summary>
        TerrainGrid TerrainFor(PlanetRecord body);
    }

    /// <summary>The lowest way across a body's ground between two points: how high the ground
    /// rises under it, and the directions (unit vectors from the body's centre) it turns at.</summary>
    public sealed class TerrainPass
    {
        /// <summary>The highest ground radius the path crosses, km from the centre — the pass.
        /// No path between the two points crosses lower ground.</summary>
        public double GroundKm;
        /// <summary>Turning points, origin first and destination last. Every great-circle arc
        /// between two consecutive ones crosses no cell whose ground stands above
        /// <see cref="GroundKm"/>.</summary>
        public List<Vec3> Directions;
        /// <summary>The searched cells the turns were picked from, origin first; null when there
        /// was no search to keep (one cell, or the straight way).</summary>
        internal List<int> Cells;
    }

    /// <summary>
    /// A body's ground as a cube-sphere grid: six faces of <see cref="CellsPerEdge"/>² cells, each
    /// holding the highest ground radius sampled inside it. Built once per body from the host's
    /// own surface reading and answering two questions after that: how low a path between two
    /// points can keep (<see cref="PassGroundKm"/>, near-constant time), and where that path goes
    /// (<see cref="Pass"/>, a search restricted to ground no higher than the pass, cached).
    ///
    /// <para><b>The pass is a property of the pair, not of the hull.</b> Every hull flying between
    /// the same two points needs to clear the same ground; what differs is whether it can hold
    /// itself up at that height with its load aboard, which the route planner and the dispatch
    /// gate judge from the one number.</para>
    ///
    /// <para><b>Lowest pass.</b> Cells are joined in rising order of ground; the height at which
    /// two cells first fall into one component is the lowest pass between them (a Kruskal
    /// reconstruction tree). Parents are always created after their children, so the meeting point
    /// of two cells is found by repeatedly lifting whichever of the two has the smaller id.</para>
    /// </summary>
    public sealed class TerrainGrid
    {
        /// <summary>How far above <see cref="TerrainPass.GroundKm"/> plus
        /// <see cref="ClearanceKm"/> a pass route's vertices may sit, km. Chords between vertices
        /// sag toward the centre; vertices are lifted so the sag never dips below the clearance,
        /// and the vertices are spaced closely enough that the lift stays within this.</summary>
        public const double VertexInflationKm = 0.05;

        /// <summary>Most pass searches remembered per body before the cache is dropped and
        /// refilled.</summary>
        public const int PassCacheLimit = 4096;

        private const double QuarterPi = Math.PI / 4.0;

        /// <summary>Centre of the body at build time, km.</summary>
        public readonly Vec3 CentreKm;
        /// <summary>Cells along one edge of one cube face.</summary>
        public readonly int CellsPerEdge;
        /// <summary>Height kept above the mapped ground, km: the margin for peaks the sampling
        /// missed and for the grid's own resolution.</summary>
        public readonly double ClearanceKm;

        private readonly float[] _ground;      // highest sampled ground radius per cell, km
        private readonly double[] _dir;        // unit direction of each cell's centre, xyz
        private readonly int[] _neighbours;    // eight per cell, -1 when absent
        private readonly int[] _treeParent;    // reconstruction tree: cells are leaves 0..n-1
        private readonly float[] _treeHeight;  // ground radius at which a tree node's children joined
        private readonly double _cellAngle;    // nominal angular width of one cell, radians

        private readonly object _searchLock = new object();
        private readonly Dictionary<long, TerrainPass> _passes = new Dictionary<long, TerrainPass>();
        private readonly Dictionary<long, double> _heights = new Dictionary<long, double>();
        private readonly Dictionary<long, TerrainPass> _fitted = new Dictionary<long, TerrainPass>();
        private float[] _cost;
        private int[] _from;
        private int[] _stamp;
        private int _generation;

        public double MinGroundKm { get; private set; }
        public double MaxGroundKm { get; private set; }
        public int CellCount { get { return _ground.Length; } }

        private TerrainGrid(Vec3 centreKm, int cellsPerEdge, double clearanceKm, float[] ground)
        {
            CentreKm = centreKm;
            CellsPerEdge = cellsPerEdge;
            ClearanceKm = Math.Max(0, clearanceKm);
            _ground = ground;
            _cellAngle = Math.PI / 2.0 / cellsPerEdge;

            int n = ground.Length;
            _dir = new double[n * 3];
            for (int c = 0; c < n; c++)
            {
                int face, i, j;
                Split(c, out face, out i, out j);
                Vec3 d = FaceDirection(face, CentreAlpha(i), CentreAlpha(j));
                _dir[c * 3] = d.X; _dir[c * 3 + 1] = d.Y; _dir[c * 3 + 2] = d.Z;
            }

            _neighbours = new int[n * 8];
            for (int c = 0; c < n; c++) FillNeighbours(c);

            double lo = double.MaxValue, hi = double.MinValue;
            for (int c = 0; c < n; c++)
            {
                if (ground[c] < lo) lo = ground[c];
                if (ground[c] > hi) hi = ground[c];
            }
            MinGroundKm = lo;
            MaxGroundKm = hi;

            _treeParent = new int[Math.Max(1, 2 * n - 1)];
            _treeHeight = new float[_treeParent.Length];
            BuildTree();
        }

        /// <summary>Cells along a face edge for a body of <paramref name="radiusKm"/> mapped at
        /// cells about <paramref name="cellKm"/> wide, clamped to [8, 256].</summary>
        public static int CellsPerEdgeFor(double radiusKm, double cellKm)
        {
            if (radiusKm <= 0 || cellKm <= 0) return 8;
            double edgeKm = radiusKm * Math.PI / 2.0;
            int n = (int)Math.Ceiling(edgeKm / cellKm);
            return n < 8 ? 8 : (n > 256 ? 256 : n);
        }

        /// <summary>Maps a body. <paramref name="groundRadiusKm"/> answers the ground radius, km
        /// from the centre, along a unit direction; it is called
        /// <paramref name="samplesPerEdge"/>² times per cell and the highest answer is kept, so a
        /// cell holds its highest ground rather than its average.</summary>
        public static TerrainGrid Build(Vec3 centreKm, int cellsPerEdge, int samplesPerEdge, double clearanceKm,
                                        Func<Vec3, double> groundRadiusKm)
        {
            if (cellsPerEdge < 1) throw new ArgumentOutOfRangeException("cellsPerEdge");
            if (groundRadiusKm == null) throw new ArgumentNullException("groundRadiusKm");
            int k = samplesPerEdge < 1 ? 1 : samplesPerEdge;
            int n = 6 * cellsPerEdge * cellsPerEdge;
            var ground = new float[n];
            for (int c = 0; c < n; c++)
            {
                int face = c / (cellsPerEdge * cellsPerEdge);
                int rest = c % (cellsPerEdge * cellsPerEdge);
                int i = rest / cellsPerEdge, j = rest % cellsPerEdge;
                double highest = double.MinValue;
                for (int p = 0; p < k; p++)
                    for (int q = 0; q < k; q++)
                    {
                        double a = ((i + (p + 0.5) / k) / cellsPerEdge) * 2.0 - 1.0;
                        double b = ((j + (q + 0.5) / k) / cellsPerEdge) * 2.0 - 1.0;
                        double r = groundRadiusKm(FaceDirection(face, a, b));
                        if (r > highest) highest = r;
                    }
                ground[c] = (float)highest;
            }
            return new TerrainGrid(centreKm, cellsPerEdge, clearanceKm, ground);
        }

        /// <summary>The cell under <paramref name="posKm"/>, by its direction from the centre.</summary>
        public int CellOf(Vec3 posKm)
        {
            return CellOfDirection(posKm.X - CentreKm.X, posKm.Y - CentreKm.Y, posKm.Z - CentreKm.Z);
        }

        /// <summary>Unit direction from the centre to <paramref name="cell"/>'s centre.</summary>
        public Vec3 Direction(int cell)
        {
            return new Vec3(_dir[cell * 3], _dir[cell * 3 + 1], _dir[cell * 3 + 2]);
        }

        /// <summary>The <paramref name="slot"/>th (0-7) cell next to <paramref name="cell"/>, or -1
        /// when that slot is empty (a cube corner has seven).</summary>
        public int Neighbour(int cell, int slot) { return _neighbours[cell * 8 + slot]; }

        /// <summary>Highest ground radius sampled inside <paramref name="cell"/>, km.</summary>
        public double GroundKm(int cell) { return _ground[cell]; }

        /// <summary>The lowest ground radius any path from <paramref name="fromKm"/> to
        /// <paramref name="toKm"/> must climb over, km from the centre. Both ends' own cells
        /// count: a route climbs out of its origin's cell and down into its destination's.</summary>
        public double PassGroundKm(Vec3 fromKm, Vec3 toKm)
        {
            int a = CellOf(fromKm), b = CellOf(toKm);
            if (a > b) { int swap = a; a = b; b = swap; }
            long key = (long)a * _ground.Length + b;
            lock (_heights)
            {
                double known;
                if (_heights.TryGetValue(key, out known)) return known;
                double pass = PassGround(a, b);
                if (_heights.Count >= PassCacheLimit * 4) _heights.Clear();
                _heights[key] = pass;
                return pass;
            }
        }

        /// <summary>The lowest path from <paramref name="fromKm"/> to <paramref name="toKm"/>,
        /// shortest among the lowest, with its turning points. The ends are the two points' own
        /// directions; the turns between are cell centres. Cached per pair of cells.</summary>
        public TerrainPass Pass(Vec3 fromKm, Vec3 toKm)
        {
            return Pass(fromKm, toKm, int.MaxValue);
        }

        /// <summary>As <see cref="Pass(Vec3, Vec3)"/>, with at most <paramref name="maxDirections"/>
        /// turning points, ends included. A path that turns more often than that is straightened
        /// by letting its legs cross higher ground, and <see cref="TerrainPass.GroundKm"/> rises to
        /// the lowest ground height at which it fits, so the clearance above every crossed cell is
        /// kept. Ground no higher than the highest on the map always fits in two.</summary>
        public TerrainPass Pass(Vec3 fromKm, Vec3 toKm, int maxDirections)
        {
            int a = CellOf(fromKm), b = CellOf(toKm);
            TerrainPass found;
            lock (_searchLock)
            {
                long key = (long)a * _ground.Length + b;
                if (!_passes.TryGetValue(key, out found))
                {
                    found = Search(a, b);
                    if (_passes.Count >= PassCacheLimit) _passes.Clear();
                    _passes[key] = found;
                }
                if (found.Directions.Count > maxDirections && maxDirections >= 2 && found.Cells != null)
                {
                    long fittedKey = key * 1024 + Math.Min(maxDirections, 1023);
                    TerrainPass fitted;
                    if (!_fitted.TryGetValue(fittedKey, out fitted))
                    {
                        fitted = Fit(found, maxDirections);
                        if (_fitted.Count >= PassCacheLimit) _fitted.Clear();
                        _fitted[fittedKey] = fitted;
                    }
                    found = fitted;
                }
            }

            var dirs = new List<Vec3>(found.Directions);
            dirs[0] = Unit(fromKm.X - CentreKm.X, fromKm.Y - CentreKm.Y, fromKm.Z - CentreKm.Z, dirs[0]);
            dirs[dirs.Count - 1] = Unit(toKm.X - CentreKm.X, toKm.Y - CentreKm.Y, toKm.Z - CentreKm.Z,
                                        dirs[dirs.Count - 1]);
            return new TerrainPass { GroundKm = found.GroundKm, Directions = dirs };
        }

        /// <summary>The lowest ceiling, to <see cref="FitToleranceKm"/>, at which
        /// <paramref name="lowest"/>'s cells pull straight into at most
        /// <paramref name="maxDirections"/> turning points.</summary>
        private TerrainPass Fit(TerrainPass lowest, int maxDirections)
        {
            double lo = lowest.GroundKm, hi = Math.Max(lowest.GroundKm, MaxGroundKm + FitToleranceKm);
            List<Vec3> best = Pull(lowest.Cells, hi);
            while (hi - lo > FitToleranceKm)
            {
                double mid = 0.5 * (lo + hi);
                List<Vec3> dirs = Pull(lowest.Cells, mid);
                if (dirs.Count <= maxDirections) { hi = mid; best = dirs; }
                else lo = mid;
            }
            return new TerrainPass { GroundKm = hi, Directions = best, Cells = lowest.Cells };
        }

        /// <summary>How finely <see cref="Fit"/> settles the raised ground height, km.</summary>
        public const double FitToleranceKm = 0.005;

        // ---- the lowest pass ------------------------------------------------------------------

        private double PassGround(int a, int b)
        {
            if (a == b) return _ground[a];
            int x = a, y = b;
            while (x != y)
            {
                if (x < y) x = _treeParent[x];
                else y = _treeParent[y];
                if (x < 0 || y < 0) return double.PositiveInfinity;
            }
            return _treeHeight[x];
        }

        private void BuildTree()
        {
            int n = _ground.Length;
            for (int i = 0; i < _treeParent.Length; i++) _treeParent[i] = -1;
            for (int c = 0; c < n; c++) _treeHeight[c] = _ground[c];

            var order = new int[n];
            var keys = new float[n];
            for (int c = 0; c < n; c++) { order[c] = c; keys[c] = _ground[c]; }
            Array.Sort(keys, order);

            var set = new int[n];      // union-find parent
            var root = new int[n];     // union-find representative -> its tree node
            var active = new bool[n];
            for (int c = 0; c < n; c++) { set[c] = c; root[c] = c; }

            int next = n;
            for (int o = 0; o < n; o++)
            {
                int c = order[o];
                active[c] = true;
                for (int k = 0; k < 8; k++)
                {
                    int m = _neighbours[c * 8 + k];
                    if (m < 0 || !active[m]) continue;
                    int rc = Find(set, c), rm = Find(set, m);
                    if (rc == rm) continue;
                    int node = next++;
                    _treeParent[root[rc]] = node;
                    _treeParent[root[rm]] = node;
                    _treeHeight[node] = _ground[c];
                    set[rm] = rc;
                    root[rc] = node;
                }
            }
        }

        private static int Find(int[] set, int x)
        {
            while (set[x] != x)
            {
                set[x] = set[set[x]];
                x = set[x];
            }
            return x;
        }

        // ---- the path -------------------------------------------------------------------------

        private TerrainPass Search(int a, int b)
        {
            double pass = PassGround(a, b);
            var result = new TerrainPass { GroundKm = pass, Directions = new List<Vec3>() };
            if (a == b || double.IsPositiveInfinity(pass))
            {
                result.Directions.Add(Direction(a));
                result.Directions.Add(Direction(b));
                return result;
            }

            List<int> cells = ShortestBelow(a, b, (float)pass);
            if (cells == null)
            {
                result.Directions.Add(Direction(a));
                result.Directions.Add(Direction(b));
                return result;
            }

            result.Cells = cells;
            result.Directions = Pull(cells, pass);
            return result;
        }

        /// <summary>The turning points of <paramref name="cells"/>: a turn is kept only where the
        /// straight way on would cross ground above <paramref name="ceiling"/>.</summary>
        private List<Vec3> Pull(List<int> cells, double ceiling)
        {
            var dirs = new List<Vec3> { Direction(cells[0]) };
            int at = 0;
            while (at < cells.Count - 1)
            {
                int reach = at + 1;
                while (reach + 1 < cells.Count && ArcBelow(cells[at], cells[reach + 1], ceiling)) reach++;
                dirs.Add(Direction(cells[reach]));
                at = reach;
            }
            return dirs;
        }

        /// <summary>A* from <paramref name="a"/> to <paramref name="b"/> over cells whose ground
        /// is no higher than <paramref name="ceiling"/>, cost the angle between cell centres.</summary>
        private List<int> ShortestBelow(int a, int b, float ceiling)
        {
            int n = _ground.Length;
            if (_cost == null)
            {
                _cost = new float[n];
                _from = new int[n];
                _stamp = new int[n];
            }
            int gen = ++_generation;
            if (gen == int.MaxValue) { Array.Clear(_stamp, 0, n); _generation = gen = 1; }

            var heap = new MinHeap();
            _stamp[a] = gen; _cost[a] = 0; _from[a] = -1;
            heap.Push(a, (float)Angle(a, b));
            while (heap.Count > 0)
            {
                float f; int c = heap.Pop(out f);
                if (c == b) break;
                float g = _cost[c];
                if (f > g + (float)Angle(c, b) + 1e-6f) continue; // stale entry
                for (int k = 0; k < 8; k++)
                {
                    int m = _neighbours[c * 8 + k];
                    if (m < 0 || _ground[m] > ceiling) continue;
                    float cost = g + (float)Angle(c, m);
                    if (_stamp[m] == gen && cost >= _cost[m]) continue;
                    _stamp[m] = gen; _cost[m] = cost; _from[m] = c;
                    heap.Push(m, cost + (float)Angle(m, b));
                }
            }
            if (_stamp[b] != gen) return null;

            var path = new List<int>();
            for (int c = b; c >= 0; c = _from[c]) path.Add(c);
            path.Reverse();
            return path;
        }

        /// <summary>Whether the great-circle arc between two cells' centres crosses only ground no
        /// higher than <paramref name="ceiling"/>, sampled every quarter cell.</summary>
        private bool ArcBelow(int a, int b, double ceiling)
        {
            double angle = Angle(a, b);
            int steps = (int)Math.Ceiling(angle / (_cellAngle * 0.25));
            if (steps < 2) return true;
            Vec3 u = Direction(a), v = Direction(b);
            for (int s = 1; s < steps; s++)
            {
                Vec3 w = Slerp(u, v, angle, (double)s / steps);
                if (_ground[CellOfDirection(w.X, w.Y, w.Z)] > ceiling) return false;
            }
            return true;
        }

        private double Angle(int a, int b)
        {
            double dot = _dir[a * 3] * _dir[b * 3] + _dir[a * 3 + 1] * _dir[b * 3 + 1] + _dir[a * 3 + 2] * _dir[b * 3 + 2];
            return Math.Acos(dot > 1 ? 1 : (dot < -1 ? -1 : dot));
        }

        /// <summary>Spherical interpolation between unit vectors <paramref name="u"/> and
        /// <paramref name="v"/>, <paramref name="angle"/> apart.</summary>
        public static Vec3 Slerp(Vec3 u, Vec3 v, double angle, double t)
        {
            double s = Math.Sin(angle);
            if (s < 1e-9) return u;
            double wu = Math.Sin((1 - t) * angle) / s, wv = Math.Sin(t * angle) / s;
            return new Vec3(u.X * wu + v.X * wv, u.Y * wu + v.Y * wv, u.Z * wu + v.Z * wv);
        }

        // ---- the cube-sphere ------------------------------------------------------------------

        private void Split(int c, out int face, out int i, out int j)
        {
            int perFace = CellsPerEdge * CellsPerEdge;
            face = c / perFace;
            int rest = c % perFace;
            i = rest / CellsPerEdge;
            j = rest % CellsPerEdge;
        }

        private double CentreAlpha(int i) { return ((i + 0.5) / CellsPerEdge) * 2.0 - 1.0; }

        /// <summary>The direction on <paramref name="face"/> at equal-angle coordinates
        /// (<paramref name="a"/>, <paramref name="b"/>) in [-1, 1]; a little outside that range
        /// lands on the neighbouring face, which is how edge cells find their neighbours.</summary>
        private static Vec3 FaceDirection(int face, double a, double b)
        {
            double s = Math.Tan(a * QuarterPi), t = Math.Tan(b * QuarterPi);
            int axis = face >> 1;
            double sign = (face & 1) == 0 ? 1.0 : -1.0;
            double x, y, z;
            if (axis == 0) { x = sign; y = s; z = t; }
            else if (axis == 1) { y = sign; z = s; x = t; }
            else { z = sign; x = s; y = t; }
            double len = Math.Sqrt(x * x + y * y + z * z);
            return new Vec3(x / len, y / len, z / len);
        }

        private int CellOfDirection(double x, double y, double z)
        {
            double ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z);
            int face;
            double major, s, t;
            if (ax >= ay && ax >= az) { face = x >= 0 ? 0 : 1; major = ax; s = y; t = z; }
            else if (ay >= az) { face = y >= 0 ? 2 : 3; major = ay; s = z; t = x; }
            else { face = z >= 0 ? 4 : 5; major = az; s = x; t = y; }
            if (major < 1e-12) return 0;
            int i = Index(Math.Atan(s / major) / QuarterPi);
            int j = Index(Math.Atan(t / major) / QuarterPi);
            return (face * CellsPerEdge + i) * CellsPerEdge + j;
        }

        private int Index(double alpha)
        {
            int i = (int)Math.Floor((alpha + 1.0) * 0.5 * CellsPerEdge);
            return i < 0 ? 0 : (i >= CellsPerEdge ? CellsPerEdge - 1 : i);
        }

        private void FillNeighbours(int c)
        {
            int face, i, j;
            Split(c, out face, out i, out j);
            int slot = 0;
            for (int di = -1; di <= 1; di++)
                for (int dj = -1; dj <= 1; dj++)
                {
                    if (di == 0 && dj == 0) continue;
                    Vec3 d = FaceDirection(face, CentreAlpha(i + di), CentreAlpha(j + dj));
                    int m = CellOfDirection(d.X, d.Y, d.Z);
                    bool seen = m == c;
                    for (int k = 0; k < slot && !seen; k++) seen = _neighbours[c * 8 + k] == m;
                    if (!seen) _neighbours[c * 8 + slot++] = m;
                }
            for (; slot < 8; slot++) _neighbours[c * 8 + slot] = -1;
        }

        private static Vec3 Unit(double x, double y, double z, Vec3 fallback)
        {
            double len = Math.Sqrt(x * x + y * y + z * z);
            return len < 1e-9 ? fallback : new Vec3(x / len, y / len, z / len);
        }

        /// <summary>Binary min-heap of (cell, key), with stale entries skipped by the caller.</summary>
        private sealed class MinHeap
        {
            private int[] _cells = new int[256];
            private float[] _keys = new float[256];
            public int Count;

            public void Push(int cell, float key)
            {
                if (Count == _cells.Length)
                {
                    Array.Resize(ref _cells, Count * 2);
                    Array.Resize(ref _keys, Count * 2);
                }
                int i = Count++;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (_keys[p] <= key) break;
                    _cells[i] = _cells[p]; _keys[i] = _keys[p];
                    i = p;
                }
                _cells[i] = cell; _keys[i] = key;
            }

            public int Pop(out float key)
            {
                int top = _cells[0];
                key = _keys[0];
                int lastCell = _cells[--Count];
                float lastKey = _keys[Count];
                int i = 0;
                while (true)
                {
                    int l = 2 * i + 1;
                    if (l >= Count) break;
                    int r = l + 1;
                    int m = r < Count && _keys[r] < _keys[l] ? r : l;
                    if (_keys[m] >= lastKey) break;
                    _cells[i] = _cells[m]; _keys[i] = _keys[m];
                    i = m;
                }
                if (Count > 0) { _cells[i] = lastCell; _keys[i] = lastKey; }
                return top;
            }
        }
    }
}
