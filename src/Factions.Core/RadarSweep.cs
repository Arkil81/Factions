using System;

namespace Factions.Core
{
    /// <summary>
    /// Chooses which coarse cells of a Resource Radar sweep get a precise voxel read (FAC-717).
    ///
    /// <para>The mod (Workshop 3749868699) samples one voxel per 32 m (ping) or 16 m (live scan) cell
    /// across the whole cube around the ship: about 6.6 million single-voxel reads per ore ping, most of
    /// them sky or deep rock. Its read asks for material only, and SE answers a material-only read of an
    /// empty planet voxel with the surface layer's material, so the sky above a surface whose ore name
    /// lacks "stone" counts as ore. The host reads the content of the same cells in bulk at the cell's
    /// own LOD first; this class turns that coarse content grid into the cells worth reading.</para>
    ///
    /// <para>A cell is a candidate when it holds any solid voxel and lies within
    /// <c>k</c> cells (Chebyshev) of a cell that is not full, i.e. near a surface. Ore on a planet sits
    /// within a known depth of the local surface (the generator's ore mappings), so nothing deeper can
    /// be ore. <c>k &lt; 0</c> means the depth is unbounded (asteroids, or a planet whose subsurface
    /// material is itself ore): every solid cell is a candidate.</para>
    /// </summary>
    public static class RadarSweep
    {
        public const byte Full = 255;

        /// <summary>Cells of dilation that reach ore lying up to <paramref name="maxDepthM"/> below the
        /// local surface, one cell of margin included; -1 when the depth is unbounded.</summary>
        public static int DepthCells(double maxDepthM, double cellM)
        {
            if (double.IsNaN(maxDepthM) || double.IsInfinity(maxDepthM) || maxDepthM < 0) return -1;
            if (cellM <= 0 || double.IsNaN(cellM)) return -1;
            return (int)Math.Ceiling(maxDepthM / cellM) + 1;
        }

        /// <summary>Marks <paramref name="near"/>[i] = 1 for every candidate cell of an
        /// <paramref name="nx"/> x <paramref name="ny"/> x <paramref name="nz"/> content grid (index
        /// <c>x + nx * (y + ny * z)</c>) and returns how many there are. <paramref name="near"/> and
        /// <paramref name="scratch"/> must hold at least <c>nx * ny * nz</c> bytes; they are pooled by the
        /// caller because a ping's grid is several megabytes.</summary>
        public static int MarkCandidates(byte[] content, int nx, int ny, int nz, int k, byte[] near, byte[] scratch)
        {
            if (content == null || near == null || scratch == null) throw new ArgumentNullException();
            if (nx <= 0 || ny <= 0 || nz <= 0) return 0;
            int n = nx * ny * nz;
            if (content.Length < n || near.Length < n || scratch.Length < n) throw new ArgumentException("grid buffers are smaller than the grid");
            int count = 0;
            if (k < 0)
            {
                for (int i = 0; i < n; i++)
                {
                    byte c = content[i] > 0 ? (byte)1 : (byte)0;
                    near[i] = c;
                    count += c;
                }
                return count;
            }
            for (int i = 0; i < n; i++) scratch[i] = content[i] < Full ? (byte)1 : (byte)0;
            // Separable dilation: a Chebyshev ball is the product of three 1-D windows.
            DilateAxis(scratch, near, nx, ny, nz, 0, k);
            DilateAxis(near, scratch, nx, ny, nz, 1, k);
            DilateAxis(scratch, near, nx, ny, nz, 2, k);
            for (int i = 0; i < n; i++)
            {
                byte c = near[i] != 0 && content[i] > 0 ? (byte)1 : (byte)0;
                near[i] = c;
                count += c;
            }
            return count;
        }

        /// <summary>dst[i] = 1 when any src cell within <paramref name="k"/> along one axis is set.</summary>
        private static void DilateAxis(byte[] src, byte[] dst, int nx, int ny, int nz, int axis, int k)
        {
            int length, stride, outerA, outerB;
            if (axis == 0) { length = nx; stride = 1; outerA = ny; outerB = nz; }
            else if (axis == 1) { length = ny; stride = nx; outerA = nx; outerB = nz; }
            else { length = nz; stride = nx * ny; outerA = nx; outerB = ny; }
            for (int b = 0; b < outerB; b++)
            {
                for (int a = 0; a < outerA; a++)
                {
                    int start;
                    if (axis == 0) start = nx * (a + ny * b);
                    else if (axis == 1) start = a + nx * ny * b;
                    else start = a + nx * b;
                    int window = 0;
                    int preload = Math.Min(k, length - 1);
                    for (int j = 0; j <= preload; j++) window += src[start + j * stride];
                    for (int i = 0; i < length; i++)
                    {
                        dst[start + i * stride] = window > 0 ? (byte)1 : (byte)0;
                        int enter = i + k + 1;
                        if (enter < length) window += src[start + enter * stride];
                        int leave = i - k;
                        if (leave >= 0) window -= src[start + leave * stride];
                    }
                }
            }
        }
    }
}
