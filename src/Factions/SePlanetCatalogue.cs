using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.GameSystems;
using VRageMath;
using Factions.Core;

namespace Factions
{
    /// <summary>
    /// SE-backed implementation of <see cref="IPlanetCatalogue"/>.
    /// Wraps <c>MyGamePruningStructure</c>, <c>MyGravityProviderSystem</c>, and
    /// <c>MyPlanet</c> APIs to provide planet-aware zone classification and surface
    /// snapping to <see cref="WorldModel.ExpandFrom"/>.
    ///
    /// Must only be called from the SE game thread.
    /// All positions exchanged with Core are in km; SE world coords are in metres.
    /// </summary>
    internal sealed class SePlanetCatalogue : IPlanetCatalogue, ITerrainCatalogue
    {
        // Authored per-body surface rule. Never null -- an empty policy defers every body to SE's
        // own flag, which is the shipped behaviour when no recipe is present.
        private readonly SurfaceNodePolicy _surfacePolicy;

        internal SePlanetCatalogue(SurfaceNodePolicy surfacePolicy)
        {
            if (surfacePolicy == null)
            {
                string ignored;
                SurfaceNodePolicy.TryBuild(null, out surfacePolicy, out ignored);
            }
            _surfacePolicy = surfacePolicy;
        }

        // Built once, on first read, and never rebuilt. Planets do not move and do not change, so
        // there is nothing to keep in sync -- and this property is read twice per
        // ShipPool.RouteEnvironment.From, which is the hottest call in the plugin (FAC-265).
        private List<PlanetRecord> _cache;

        // The live body behind each record, keyed by PlanetRecord.Id. Built with _cache.
        private Dictionary<string, MyPlanet> _bodies;

        /// <summary>Live bodies, mapped to Core's SE-free record. The list is built on the first
        /// read and reused for the life of the session.
        /// <para>Never enumerate <c>MyEntities.GetEntities()</c> to find planets: that walks every
        /// entity in the world -- thousands of asteroid voxel maps -- under the entity set's spin
        /// lock, to reject all but four. <see cref="MyPlanets"/> keeps the list SE itself maintains.
        /// </para></summary>
        public IEnumerable<PlanetRecord> Planets
        {
            get { return _cache ?? Build(); }
        }

        /// <summary>Drops the built list so the next read rebuilds it. The only caller is the
        /// <c>factions world apply</c> path, which is the one thing in this process that can create
        /// a planet after boot (<c>WorldBuilder.Apply</c> -> <c>MyWorldGenerator.AddPlanet</c>).
        /// Nothing else invalidates, because nothing else can.</summary>
        internal void Invalidate()
        {
            _cache = null;
            _bodies = null;
            // A body created after boot is mapped with the rest on the next build; a mapping still
            // running against the old list publishes nothing.
            Interlocked.Increment(ref _mappingGeneration);
            _mappingStarted = false;
            _terrain = new Dictionary<string, TerrainGrid>();
        }

        // ---- ground maps ------------------------------------------------------------------------

        private sealed class MappingSettings
        {
            public double CellKm;
            public int SamplesPerEdge;
            public double ClearanceKm;
        }

        // Replaced whole, never mutated, so the sim reads it without a lock while the mapping
        // thread publishes one body at a time.
        private volatile Dictionary<string, TerrainGrid> _terrain = new Dictionary<string, TerrainGrid>();
        private MappingSettings _mapping;
        private bool _mappingStarted;
        private int _mappingGeneration;

        /// <summary>Maps the ground of every body with an atmosphere that allows surface stations,
        /// on a background thread, once the planet list is first built. Each body's map is
        /// published as it completes; until then legs across it keep the arc that ignores the
        /// hills. Nothing when <paramref name="cellKm"/> is not positive.</summary>
        internal void MapTerrain(double cellKm, int samplesPerEdge, double clearanceKm)
        {
            if (cellKm <= 0) return;
            _mapping = new MappingSettings { CellKm = cellKm, SamplesPerEdge = samplesPerEdge, ClearanceKm = clearanceKm };
            if (_cache != null) StartMapping(_cache, _bodies);
        }

        public TerrainGrid TerrainFor(PlanetRecord body)
        {
            if (body == null || body.Id == null) return null;
            TerrainGrid grid;
            return _terrain.TryGetValue(body.Id, out grid) ? grid : null;
        }

        private void StartMapping(List<PlanetRecord> records, Dictionary<string, MyPlanet> bodies)
        {
            MappingSettings settings = _mapping;
            if (settings == null || _mappingStarted || records == null || bodies == null) return;
            _mappingStarted = true;

            var jobs = new List<KeyValuePair<PlanetRecord, MyPlanet>>();
            foreach (PlanetRecord record in records)
            {
                MyPlanet planet;
                if (!record.HasAtmosphere || !record.AllowsSurfaceStations || record.AtmosphereRadius <= 0) continue;
                if (bodies.TryGetValue(record.Id, out planet) && planet != null)
                    jobs.Add(new KeyValuePair<PlanetRecord, MyPlanet>(record, planet));
            }
            if (jobs.Count == 0) return;

            int generation = Volatile.Read(ref _mappingGeneration);
            var thread = new Thread(() => Map(jobs, settings, generation))
            {
                IsBackground = true,
                Name = "Factions terrain map",
                Priority = ThreadPriority.BelowNormal,
            };
            thread.Start();
        }

        /// <summary>Reads SE's own surface for each body: <c>GetClosestSurfacePointLocal</c> projects
        /// onto the planet's heightmap without touching voxel storage, so it answers for ground no
        /// player is near and is safe off the game thread.</summary>
        private void Map(List<KeyValuePair<PlanetRecord, MyPlanet>> jobs, MappingSettings settings, int generation)
        {
            foreach (KeyValuePair<PlanetRecord, MyPlanet> job in jobs)
            {
                PlanetRecord record = job.Key;
                MyPlanet planet = job.Value;
                try
                {
                    var watch = Stopwatch.StartNew();
                    int perEdge = TerrainGrid.CellsPerEdgeFor(record.SurfaceRadius, settings.CellKm);
                    double radiusM = planet.AverageRadius;
                    double floorKm = record.SurfaceRadius * 0.5;
                    TerrainGrid grid = TerrainGrid.Build(record.Center, perEdge, settings.SamplesPerEdge,
                        settings.ClearanceKm, dir =>
                        {
                            var local = new Vector3((float)(dir.X * radiusM), (float)(dir.Y * radiusM), (float)(dir.Z * radiusM));
                            double groundKm = planet.GetClosestSurfacePointLocal(ref local).Length() / 1000.0;
                            if (!(groundKm > floorKm))
                                throw new InvalidOperationException("no ground reading at " + dir);
                            return groundKm;
                        });
                    if (Volatile.Read(ref _mappingGeneration) != generation) return;

                    var next = new Dictionary<string, TerrainGrid>(_terrain);
                    next[record.Id] = grid;
                    _terrain = next;
                    FactionsPlugin.Log.Info(string.Format(CultureInfo.InvariantCulture,
                        "Terrain: {0} mapped -- {1:N0} cells, {2} a face edge ({3:0.00} km), ground {4:+0.00;-0.00} to {5:+0.00;-0.00} km about the average radius, atmosphere to {6:+0.00} km, {7} ms.",
                        record.Name, grid.CellCount, perEdge, record.SurfaceRadius * Math.PI / 2.0 / perEdge,
                        grid.MinGroundKm - record.SurfaceRadius, grid.MaxGroundKm - record.SurfaceRadius,
                        record.AtmosphereRadius - record.SurfaceRadius, watch.ElapsedMilliseconds));
                }
                catch (Exception ex)
                {
                    FactionsPlugin.Log.Warn(ex, "Terrain: " + record.Name
                        + " not mapped; legs across its ground keep the arc that ignores the hills.");
                }
            }
        }

        private List<PlanetRecord> Build()
        {
            var records = new List<PlanetRecord>();
            var bodies = new Dictionary<string, MyPlanet>();
            List<MyPlanet> live = MyPlanets.GetPlanets();
            if (live == null || live.Count == 0)
                // Not cached. An empty answer here is far more likely to mean MyPlanets has not
                // registered its bodies yet than to mean the world has none, and caching that would
                // classify every node as DeepSpace for the rest of the session with nothing to heal
                // it. Retrying costs a Count check, not a scan.
                return records;

            for (int i = 0; i < live.Count; i++)
            {
                MyPlanet planet = live[i];
                if (planet == null) continue;
                Vector3D c = planet.PositionComp.GetPosition();
                float gLimit = 0f;
                var gravComp = planet.Components.Get<MyGravityProviderComponent>();
                if (gravComp != null) gLimit = gravComp.GravityLimit;
                var record = new PlanetRecord
                {
                    Id            = planet.EntityId.ToString(),
                    Name          = planet.DisplayName ?? "Planet",
                    Generator     = planet.Generator == null ? "Unknown" : planet.Generator.Id.SubtypeName,
                    Center        = ToKm(c),
                    SurfaceRadius = planet.AverageRadius / 1000.0,
                    MaximumRadius = planet.MaximumRadius / 1000.0,
                    GravityRadius = gLimit / 1000.0,
                    AtmosphereRadius = (planet.AverageRadius + planet.AtmosphereAltitude) / 1000.0,
                    HasAtmosphere = planet.Generator != null && planet.Generator.HasAtmosphere,
                    BreathableOxygen = planet.Generator != null && planet.Generator.HasAtmosphere
                        && planet.Generator.Atmosphere.Breathable
                        ? planet.Generator.Atmosphere.Density * planet.Generator.Atmosphere.OxygenDensity : 0.0,
                    AllowsOrbitalStations = planet.Generator == null || planet.Generator.AllowOrbitalEconomyStations,
                };

                // Every authored per-body rule is stamped in one Core-side place, so a Core test
                // can cover the hop from policy to PlanetRecord -- this project cannot be reached
                // from the test suite. Vanilla's own station generator filters its planet list on
                // AllowSurfaceEconomyStations before placing outposts vs orbitals, so a body that
                // refuses surface stations there must refuse our nodes too; a planet with no
                // generator definition keeps PlanetRecord's permissive defaults rather than being
                // silently treated as forbidden.
                _surfacePolicy.ApplyTo(record,
                    planet.Generator == null ? null : planet.Generator.Id.SubtypeName,
                    planet.Generator == null || planet.Generator.AllowSurfaceEconomyStations);
                records.Add(record);
                bodies[record.Id] = planet;
            }

            _bodies = bodies;
            _cache = records;
            StartMapping(records, bodies);
            return records;
        }

        /// <summary>The live body behind <see cref="PlanetGeometry.GroundBody"/>'s answer, or null
        /// outside every body's reach.</summary>
        private MyPlanet GroundPlanet(Vec3 posKm)
        {
            PlanetRecord record = PlanetGeometry.GroundBody(this, posKm);
            if (record == null || _bodies == null) return null;
            MyPlanet planet;
            return _bodies.TryGetValue(record.Id, out planet) ? planet : null;
        }

        public double GravityAt(Vec3 posKm)
        {
            float gMult;
            MyGravityProviderSystem.CalculateNaturalGravityInPoint(ToM(posKm), out gMult);
            return gMult;
        }

        /// <summary>The terrain point under <paramref name="posKm"/>, projected radially onto the body
        /// <see cref="PlanetGeometry.GroundBody"/> names, from anywhere in its gravity well. The
        /// input unchanged outside every body's reach.</summary>
        public Vec3 NearestSurfacePoint(Vec3 posKm)
        {
            Vector3D worldPos = ToM(posKm);
            MyPlanet planet = GroundPlanet(posKm);
            if (planet == null) return posKm;
            return ToKm(planet.GetClosestSurfacePointGlobal(worldPos));
        }

        public Vec3 SurfaceNormal(Vec3 posKm)
        {
            Vector3D worldPos = ToM(posKm);
            MyPlanet planet = GroundPlanet(posKm);
            if (planet == null) return new Vec3(0, 1, 0);
            Vector3D normal = Vector3D.Normalize(worldPos - planet.PositionComp.GetPosition());
            return new Vec3(normal.X, normal.Y, normal.Z);
        }

        private static Vector3D ToM(Vec3 km)
        {
            return new Vector3D(km.X * 1000.0, km.Y * 1000.0, km.Z * 1000.0);
        }

        private static Vec3 ToKm(Vector3D m)
        {
            return new Vec3(m.X / 1000.0, m.Y / 1000.0, m.Z / 1000.0);
        }
    }
}
