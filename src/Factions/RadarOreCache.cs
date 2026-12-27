using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Factions.Core;
using Sandbox.Engine.Voxels;
using VRage.Voxels;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// What <see cref="RadarVoxelSweep"/> has already learned about a voxel storage (FAC-738): an asteroid's
    /// deposits, and for a planet the ore in each 16 m live-scan cell. A live scan repeats several times a
    /// second over nearly the same ground, so each part is sampled once and kept until a voxel in it
    /// changes. Entries go with their storage. Called on the mod's worker threads, two at once for one scan.
    /// </summary>
    internal static class RadarOreCache
    {
        /// <summary>A cell is read in 4 m steps: a vein a few metres thick passes between single 16 m samples.</summary>
        private const int CellSampleLod = 2;
        private const int ChunkCells = 16;
        private const int MaxPlanetCells = 200000;
        private static readonly RadarSample[] None = new RadarSample[0];

        private sealed class Rock
        {
            public volatile bool Stale = true;
            public volatile List<RadarSample> Deposits;
        }

        private sealed class Cells
        {
            public readonly Dictionary<Vector3I, RadarSample[]> Ore = new Dictionary<Vector3I, RadarSample[]>(Vector3I.Comparer);
            public int Version;
        }

        private static readonly ConditionalWeakTable<VRage.Game.Voxels.IMyStorage, Rock> Rocks =
            new ConditionalWeakTable<VRage.Game.Voxels.IMyStorage, Rock>();
        private static readonly ConditionalWeakTable<VRage.Game.Voxels.IMyStorage, Cells> Planets =
            new ConditionalWeakTable<VRage.Game.Voxels.IMyStorage, Cells>();

        [ThreadStatic] private static MyStorageData t_data;

        /// <summary>The asteroid's deposits, sampled at <paramref name="lod"/> on first use. The caller holds the
        /// storage's pin.</summary>
        internal static List<RadarSample> Deposits(VRage.Game.Voxels.IMyStorage storage, int lod, ref RadarVoxelSweep.Totals totals)
        {
            Rock rock = Rocks.GetValue(storage, s =>
            {
                var r = new Rock();
                s.RangeChanged += (min, max, what) => r.Stale = true;
                return r;
            });
            List<RadarSample> known = rock.Deposits;
            if (known != null && !rock.Stale) return known;
            // Cleared before the read: a change that lands during it marks the entry stale again.
            rock.Stale = false;
            var samples = new List<RadarSample>();
            Vector3I last = (storage.Size - Vector3I.One) >> lod;
            for (int z = 0; z <= last.Z; z += ChunkCells)
                for (int y = 0; y <= last.Y; y += ChunkCells)
                    for (int x = 0; x <= last.X; x += ChunkCells)
                    {
                        var a = new Vector3I(x, y, z);
                        Vector3I b = Vector3I.Min(a + new Vector3I(ChunkCells - 1), last);
                        totals.Chunks++;
                        var box = new BoundingBoxI(a << lod, ((b + Vector3I.One) << lod) - Vector3I.One);
                        if (storage.Intersect(ref box, 0, false) == ContainmentType.Disjoint) continue;
                        totals.ChunksRead++;
                        // Above the middle value the sample point itself is inside the rock.
                        Read(storage, lod, a, b, 128, samples, ref totals);
                    }
            known = RadarDeposits.Fold(samples, RadarDeposits.BlockM);
            rock.Deposits = known;
            return known;
        }

        /// <summary>The ores in one cell of a planet, one sample per ore, read on first use.</summary>
        internal static RadarSample[] Cell(VRage.Game.Voxels.IMyStorage storage, Vector3I cell, int cellLod, ref RadarVoxelSweep.Totals totals)
        {
            Cells cells = Planets.GetValue(storage, s =>
            {
                var c = new Cells();
                s.RangeChanged += (min, max, what) => Forget(c, min >> cellLod, max >> cellLod);
                return c;
            });
            RadarSample[] ore;
            int version;
            lock (cells.Ore)
            {
                if (cells.Ore.TryGetValue(cell, out ore)) return ore;
                version = cells.Version;
            }
            int step = cellLod - CellSampleLod;
            Vector3I a = cell << step;
            Vector3I b = Vector3I.Min(((cell + Vector3I.One) << step) - Vector3I.One, (storage.Size - Vector3I.One) >> CellSampleLod);
            var samples = new List<RadarSample>();
            Read(storage, CellSampleLod, a, b, 1, samples, ref totals);
            ore = samples.Count == 0 ? None : RadarDeposits.Fold(samples, 1 << cellLod).ToArray();
            lock (cells.Ore)
            {
                if (cells.Version != version) return ore;
                if (cells.Ore.Count >= MaxPlanetCells) cells.Ore.Clear();
                cells.Ore[cell] = ore;
            }
            return ore;
        }

        private static void Forget(Cells cells, Vector3I min, Vector3I max)
        {
            lock (cells.Ore)
            {
                cells.Version++;
                Vector3I n = max - min + Vector3I.One;
                if ((long)n.X * n.Y * n.Z > 4096) { cells.Ore.Clear(); return; }
                for (int z = min.Z; z <= max.Z; z++)
                    for (int y = min.Y; y <= max.Y; y++)
                        for (int x = min.X; x <= max.X; x++) cells.Ore.Remove(new Vector3I(x, y, z));
            }
        }

        private static void Read(VRage.Game.Voxels.IMyStorage storage, int lod, Vector3I a, Vector3I b, byte solid,
            List<RadarSample> samples, ref RadarVoxelSweep.Totals totals)
        {
            if (t_data == null) t_data = new MyStorageData();
            MyStorageData data = t_data;
            Vector3I dims = b - a + Vector3I.One;
            data.Resize(dims);
            storage.ReadRange(data, MyStorageDataTypeFlags.ContentAndMaterial, lod, a, b);
            totals.Reads += dims.Size;
            for (int z = 0; z < dims.Z; z++)
                for (int y = 0; y < dims.Y; y++)
                    for (int x = 0; x < dims.X; x++)
                    {
                        if (data.Get(MyStorageDataTypeEnum.Content, x, y, z) < solid) continue;
                        byte material = data.Get(MyStorageDataTypeEnum.Material, x, y, z);
                        if (material == byte.MaxValue || !RadarOre.IsOre(material)) continue;
                        samples.Add(new RadarSample((a.X + x) << lod, (a.Y + y) << lod, (a.Z + z) << lod, material));
                    }
        }
    }
}
