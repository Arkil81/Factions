using System;
using System.Collections.Generic;
using Factions.Core;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Engine.Voxels;
using Sandbox.Engine.Voxels.Planet;
using Sandbox.Game.Entities;
using VRage.Game;
using VRage.Game.Voxels;
using VRage.Voxels;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// The voxel sampler behind <see cref="ResourceRadarPatch"/>: finds the ore a Resource Radar scan
    /// would find, with a few thousand voxel reads instead of millions (FAC-717).
    ///
    /// <para>The mod reads one voxel per coarse cell of the whole cube around the ship, each read behind
    /// its own lock, pin and closure. This reads the same cells' content in bulk at the cell's own LOD,
    /// skips every 16-cell chunk the storage reports as empty or solid, and then reads one voxel at the
    /// centre of each cell <see cref="RadarSweep"/> keeps, inside the scan sphere and the caller's filter.
    /// One pin covers the sweep; <c>ReadRange</c> takes the storage's own lock.</para>
    ///
    /// <para>The read asks for content and material, so an empty voxel reads as no material. The mod's
    /// material-only read returns the surface layer's material for an empty planet voxel, which is why
    /// the mod sees ore in the sky over some surfaces.</para>
    /// </summary>
    internal static class RadarVoxelSweep
    {
        internal struct Hit
        {
            public Vector3D World;
            public byte Material;
        }

        internal struct Totals
        {
            public long GridCells;
            public int Chunks;
            public int ChunksRead;
            public int Candidates;
            public int Reads;
            public int Hits;

            public void Add(Totals o)
            {
                GridCells += o.GridCells;
                Chunks += o.Chunks;
                ChunksRead += o.ChunksRead;
                Candidates += o.Candidates;
                Reads += o.Reads;
                Hits += o.Hits;
            }
        }

        private const int ChunkCells = 16;

        /// <summary>The live scan's 16 m cells, which on a planet are read in 4 m steps through
        /// <see cref="RadarOreCache"/>; the 360 ping keeps one read per 32 m cell.</summary>
        private const int LiveLodShift = 4;

        /// <summary>The largest coarse grid swept here. A 3 km ping at 32 m is 189 cells a side (6.8 M);
        /// anything larger is not a shape the mod produces, and the caller falls back to the mod's code.</summary>
        private const long MaxGridCells = 16L * 1024 * 1024;

        [ThreadStatic] private static byte[] t_content;
        [ThreadStatic] private static byte[] t_near;
        [ThreadStatic] private static byte[] t_scratch;
        [ThreadStatic] private static MyStorageData t_chunk;
        [ThreadStatic] private static MyStorageData t_voxel;

        /// <summary>Adds every ore voxel of <paramref name="map"/> found within <paramref name="range"/>
        /// metres of <paramref name="center"/> to <paramref name="hits"/>. Cells are
        /// <c>2^lodShift</c> metres; <paramref name="depthCells"/> bounds how far below a surface ore can
        /// lie (negative: anywhere solid). Returns false only when the grid is too large to sweep, so the
        /// caller can run the mod's own code instead.</summary>
        internal static bool Sweep(MyVoxelBase map, Vector3D center, double range, int lodShift, int depthCells,
            Func<Vector3D, bool> keep, List<Hit> hits, ref Totals totals)
        {
            if (map == null || map.MarkedForClose) return true;
            VRage.Game.Voxels.IMyStorage storage = map.Storage;
            if (storage == null) return true;
            Vector3I size = storage.Size;
            if (size == Vector3I.Zero) return true;

            Vector3I shift = map.StorageMin;
            Vector3D bottom = map.PositionLeftBottomCorner;
            Vector3D reachVector = new Vector3D(range);
            Vector3D minWorld = center - reachVector, maxWorld = center + reachVector;
            Vector3I minVoxel, maxVoxel;
            MyVoxelCoordSystems.WorldPositionToVoxelCoord(bottom, ref minWorld, out minVoxel);
            MyVoxelCoordSystems.WorldPositionToVoxelCoord(bottom, ref maxWorld, out maxVoxel);
            minVoxel += shift;
            maxVoxel += shift;
            Vector3I maxValid = size - Vector3I.One;
            var planet = map as MyPlanet;
            if (maxVoxel.X < 0 || maxVoxel.Y < 0 || maxVoxel.Z < 0) return true;
            if (minVoxel.X > maxValid.X || minVoxel.Y > maxValid.Y || minVoxel.Z > maxValid.Z) return true;

            int rockLod = planet != null ? -1 : RadarDeposits.RockLod(Math.Max(size.X, Math.Max(size.Y, size.Z)));
            if (rockLod >= 0)
            {
                SweepRock(storage, bottom, shift, center, range, rockLod, keep, hits, ref totals);
                return true;
            }
            bool cells4M = planet != null && lodShift == LiveLodShift;

            int pad = Math.Max(depthCells, 0);
            Vector3I lodMaxValid = maxValid >> lodShift;
            Vector3I lo = Vector3I.Clamp((Vector3I.Clamp(minVoxel, Vector3I.Zero, maxValid) >> lodShift) - new Vector3I(pad), Vector3I.Zero, lodMaxValid);
            Vector3I hi = Vector3I.Clamp((Vector3I.Clamp(maxVoxel, Vector3I.Zero, maxValid) >> lodShift) + new Vector3I(pad), Vector3I.Zero, lodMaxValid);
            int nx = hi.X - lo.X + 1, ny = hi.Y - lo.Y + 1, nz = hi.Z - lo.Z + 1;
            long cells = (long)nx * ny * nz;
            if (cells <= 0) return true;
            if (cells > MaxGridCells) return false;
            int n = (int)cells;
            totals.GridCells += cells;

            if (t_content == null || t_content.Length < n)
            {
                t_content = new byte[n];
                t_near = new byte[n];
                t_scratch = new byte[n];
            }
            if (t_chunk == null) t_chunk = new MyStorageData();
            if (t_voxel == null) t_voxel = new MyStorageData();
            byte[] content = t_content;
            double cellM = 1 << lodShift;
            double relevant = range + (pad + 1) * cellM;
            double relevantSq = relevant * relevant;

            using (StoragePin pin = storage.Pin())
            {
                if (!pin.Valid) return true;

                for (int cz = lo.Z; cz <= hi.Z; cz += ChunkCells)
                    for (int cy = lo.Y; cy <= hi.Y; cy += ChunkCells)
                        for (int cx = lo.X; cx <= hi.X; cx += ChunkCells)
                        {
                            Vector3I a = new Vector3I(cx, cy, cz);
                            Vector3I b = Vector3I.Min(a + new Vector3I(ChunkCells - 1), hi);
                            totals.Chunks++;
                            byte fill;
                            Vector3I lod0Min = a << lodShift;
                            Vector3I lod0Max = ((b + Vector3I.One) << lodShift) - Vector3I.One;
                            if (DistanceSq(bottom, shift, lod0Min, lod0Max, center) > relevantSq) fill = RadarSweep.Full;
                            else
                            {
                                var box = new BoundingBoxI(lod0Min, lod0Max);
                                ContainmentType ct = storage.Intersect(ref box, 0, false);
                                if (ct == ContainmentType.Disjoint) fill = 0;
                                else if (ct == ContainmentType.Contains) fill = RadarSweep.Full;
                                else
                                {
                                    Vector3I dims = b - a + Vector3I.One;
                                    t_chunk.Resize(dims);
                                    storage.ReadRange(t_chunk, MyStorageDataTypeFlags.Content, lodShift, a, b);
                                    totals.ChunksRead++;
                                    for (int z = 0; z < dims.Z; z++)
                                        for (int y = 0; y < dims.Y; y++)
                                        {
                                            int row = (a.X - lo.X) + nx * ((a.Y - lo.Y + y) + ny * (a.Z - lo.Z + z));
                                            for (int x = 0; x < dims.X; x++)
                                                content[row + x] = t_chunk.Get(MyStorageDataTypeEnum.Content, x, y, z);
                                        }
                                    continue;
                                }
                            }
                            for (int z = a.Z; z <= b.Z; z++)
                                for (int y = a.Y; y <= b.Y; y++)
                                {
                                    int row = (a.X - lo.X) + nx * ((y - lo.Y) + ny * (z - lo.Z));
                                    for (int x = 0; x <= b.X - a.X; x++) content[row + x] = fill;
                                }
                        }

                totals.Candidates += RadarSweep.MarkCandidates(content, nx, ny, nz, depthCells, t_near, t_scratch);

                byte[] near = t_near;
                int half = lodShift > 0 ? 1 << (lodShift - 1) : 0;
                double rangeSq = range * range;
                t_voxel.Resize(Vector3I.One);
                for (int i = 0; i < n; i++)
                {
                    if (near[i] == 0) continue;
                    int x = i % nx, rest = i / nx, y = rest % ny, z = rest / ny;
                    Vector3I voxel = Vector3I.Min((new Vector3I(lo.X + x, lo.Y + y, lo.Z + z) << lodShift) + new Vector3I(half), maxValid);
                    Vector3I local = voxel - shift;
                    Vector3D world;
                    MyVoxelCoordSystems.VoxelCoordToWorldPosition(bottom, ref local, out world);
                    if (Vector3D.DistanceSquared(world, center) > rangeSq) continue;
                    if (keep != null && !keep(world)) continue;
                    if (cells4M)
                    {
                        foreach (RadarSample s in RadarOreCache.Cell(storage, new Vector3I(lo.X + x, lo.Y + y, lo.Z + z), lodShift, ref totals))
                        {
                            Vector3I at = new Vector3I(s.X, s.Y, s.Z) - shift;
                            MyVoxelCoordSystems.VoxelCoordToWorldPosition(bottom, ref at, out world);
                            hits.Add(new Hit { World = world, Material = s.Material });
                            totals.Hits++;
                        }
                        if (map.MarkedForClose || map.Storage == null) break;
                        continue;
                    }
                    storage.ReadRange(t_voxel, MyStorageDataTypeFlags.ContentAndMaterial, 0, voxel, voxel);
                    totals.Reads++;
                    if ((totals.Reads & 4095) == 0 && (map.MarkedForClose || map.Storage == null)) break;
                    if (t_voxel.Get(MyStorageDataTypeEnum.Content, 0) == 0) continue;
                    byte material = t_voxel.Get(MyStorageDataTypeEnum.Material, 0);
                    if (material == byte.MaxValue || !RadarOre.IsOre(material)) continue;
                    hits.Add(new Hit { World = world, Material = material });
                    totals.Hits++;
                }
            }
            return true;
        }

        /// <summary>An asteroid of up to 512 m: its deposits come from <see cref="RadarOreCache"/>, sampled on a
        /// grid sized to the rock (FAC-738).</summary>
        private static void SweepRock(VRage.Game.Voxels.IMyStorage storage, Vector3D bottom, Vector3I shift, Vector3D center,
            double range, int lod, Func<Vector3D, bool> keep, List<Hit> hits, ref Totals totals)
        {
            List<RadarSample> deposits;
            using (StoragePin pin = storage.Pin())
            {
                if (!pin.Valid) return;
                deposits = RadarOreCache.Deposits(storage, lod, ref totals);
            }
            double rangeSq = range * range;
            foreach (RadarSample s in deposits)
            {
                Vector3I local = new Vector3I(s.X, s.Y, s.Z) - shift;
                Vector3D world;
                MyVoxelCoordSystems.VoxelCoordToWorldPosition(bottom, ref local, out world);
                totals.Candidates++;
                if (Vector3D.DistanceSquared(world, center) > rangeSq) continue;
                if (keep != null && !keep(world)) continue;
                hits.Add(new Hit { World = world, Material = s.Material });
                totals.Hits++;
            }
        }

        private static double DistanceSq(Vector3D bottom, Vector3I shift, Vector3I lod0Min, Vector3I lod0Max, Vector3D p)
        {
            Vector3I a = lod0Min - shift, b = lod0Max - shift + Vector3I.One;
            Vector3D wa, wb;
            MyVoxelCoordSystems.VoxelCoordToWorldPosition(bottom, ref a, out wa);
            MyVoxelCoordSystems.VoxelCoordToWorldPosition(bottom, ref b, out wb);
            var box = new BoundingBoxD(Vector3D.Min(wa, wb), Vector3D.Max(wa, wb));
            Vector3D c = Vector3D.Clamp(p, box.Min, box.Max);
            return Vector3D.DistanceSquared(c, p);
        }

        /// <summary>How many cells below a surface ore can lie on <paramref name="map"/>, at cells of
        /// <c>2^lodShift</c> m; -1 when unbounded. A planet's ore sits within its effective ore table's
        /// deepest <c>Start + Depth</c> of the local surface, and its surface materials within their layer
        /// depths; anything else (an asteroid, or a planet whose subsurface is itself ore) is unbounded.</summary>
        internal static int DepthCells(MyVoxelBase map, int lodShift)
        {
            var planet = map as MyPlanet;
            if (planet == null) return -1;
            return RadarSweep.DepthCells(RadarOre.PlanetDepthM(planet), 1 << lodShift);
        }
    }

    /// <summary>Which voxel materials Resource Radar calls ore, and what it calls them. The mod's rule:
    /// a material whose <c>MinedOre</c> is set and does not contain "stone", named with its first letter
    /// upper-case and the rest lower-case.</summary>
    internal static class RadarOre
    {
        private static readonly string[] Names = new string[256];
        private static readonly byte[] State = new byte[256];
        private static readonly Dictionary<long, double> PlanetDepths = new Dictionary<long, double>();

        private static readonly AccessTools.FieldRef<MyPlanetMaterialProvider, Dictionary<byte, List<MyPlanetMaterialProvider.PlanetOre>>> OresRef =
            TryOresRef();

        private static AccessTools.FieldRef<MyPlanetMaterialProvider, Dictionary<byte, List<MyPlanetMaterialProvider.PlanetOre>>> TryOresRef()
        {
            try { return AccessTools.FieldRefAccess<MyPlanetMaterialProvider, Dictionary<byte, List<MyPlanetMaterialProvider.PlanetOre>>>("m_ores"); }
            catch (Exception) { return null; }
        }

        internal static bool IsOre(byte index)
        {
            byte s = State[index];
            if (s == 0) s = Resolve(index);
            return s == 1;
        }

        internal static string Name(byte index)
        {
            return IsOre(index) ? Names[index] : null;
        }

        private static byte Resolve(byte index)
        {
            MyVoxelMaterialDefinition def = MyDefinitionManager.Static != null ? MyDefinitionManager.Static.GetVoxelMaterialDefinition(index) : null;
            byte s = 2;
            if (def != null && !string.IsNullOrWhiteSpace(def.MinedOre) && def.MinedOre.IndexOf("stone", StringComparison.OrdinalIgnoreCase) < 0)
            {
                string ore = def.MinedOre;
                Names[index] = ore.Length > 1 ? char.ToUpper(ore[0]) + ore.Substring(1).ToLower() : ore;
                s = 1;
            }
            State[index] = s;
            return s;
        }

        private static bool IsOre(string materialName)
        {
            if (string.IsNullOrEmpty(materialName) || MyDefinitionManager.Static == null) return false;
            MyVoxelMaterialDefinition def = MyDefinitionManager.Static.GetVoxelMaterialDefinition(materialName);
            return def != null && IsOre(def.Index);
        }

        /// <summary>See <see cref="RadarVoxelSweep.DepthCells"/>. Read once per planet: the ore table is
        /// the provider's own, which is where Factions' authored ore map lives after load (the generator
        /// definition gets its original back, see <c>PlanetOreControl</c>).</summary>
        internal static double PlanetDepthM(MyPlanet planet)
        {
            lock (PlanetDepths)
            {
                double cached;
                if (PlanetDepths.TryGetValue(planet.EntityId, out cached)) return cached;
            }
            double depth = ComputeDepthM(planet);
            lock (PlanetDepths) PlanetDepths[planet.EntityId] = depth;
            return depth;
        }

        private static double ComputeDepthM(MyPlanet planet)
        {
            try
            {
                var storage = planet.Storage as MyStorageBase;
                var provider = storage != null ? storage.DataProvider as MyPlanetStorageProvider : null;
                MyPlanetGeneratorDefinition gen = planet.Generator;
                if (provider == null || provider.Material == null || gen == null || OresRef == null) return double.PositiveInfinity;
                if (Visible(gen.DefaultSubSurfaceMaterial)) return double.PositiveInfinity;
                double depth = 0;
                Dictionary<byte, List<MyPlanetMaterialProvider.PlanetOre>> ores = OresRef(provider.Material);
                if (ores != null)
                    foreach (List<MyPlanetMaterialProvider.PlanetOre> list in ores.Values)
                        foreach (MyPlanetMaterialProvider.PlanetOre ore in list)
                            if (ore.Material != null && IsOre(ore.Material.Index)) depth = Math.Max(depth, ore.Start + ore.Depth);
                depth = Math.Max(depth, SurfaceDepth(gen.DefaultSurfaceMaterial, gen.MinimumSurfaceLayerDepth));
                if (gen.SurfaceMaterialTable != null)
                    foreach (MyPlanetMaterialDefinition m in gen.SurfaceMaterialTable) depth = Math.Max(depth, SurfaceDepth(m, gen.MinimumSurfaceLayerDepth));
                if (gen.MaterialGroups != null)
                    foreach (MyPlanetMaterialGroup g in gen.MaterialGroups)
                        if (g != null && g.MaterialRules != null)
                            foreach (MyPlanetMaterialPlacementRule r in g.MaterialRules) depth = Math.Max(depth, SurfaceDepth(r, gen.MinimumSurfaceLayerDepth));
                return depth;
            }
            catch (Exception) { return double.PositiveInfinity; }
        }

        private static bool Visible(MyPlanetMaterialDefinition m)
        {
            if (m == null) return false;
            if (m.Layers != null && m.Layers.Length > 0)
            {
                foreach (MyPlanetMaterialLayer layer in m.Layers) if (IsOre(layer.Material)) return true;
                return false;
            }
            return IsOre(m.Material);
        }

        private static double SurfaceDepth(MyPlanetMaterialDefinition m, float minimumLayer)
        {
            if (!Visible(m)) return 0;
            double depth = Math.Max(m.MaxDepth, minimumLayer);
            if (m.Layers != null)
            {
                double sum = 0;
                foreach (MyPlanetMaterialLayer layer in m.Layers) sum += Math.Max(0f, layer.Depth);
                depth = Math.Max(depth, Math.Max(sum, minimumLayer));
            }
            return depth;
        }
    }
}
