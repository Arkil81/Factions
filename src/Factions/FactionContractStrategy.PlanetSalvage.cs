using System;
using System.Collections.Generic;
using System.Globalization;
using Factions.Core;
using Sandbox.Definitions;
using Sandbox.Game.Contracts;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.World;
using Sandbox.Game.World.Generator;
using VRage;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Game.ObjectBuilders.Components.Contracts;
using VRage.Library.Utils;
using VRage.ObjectBuilders;
using VRageMath;

namespace Factions
{
    internal sealed partial class FactionContractStrategy
    {
        /// <summary>The Factions day log. One line per planet Salvage contract placed near a station:
        /// generation runs only for a station whose grid is spawned, so only with a player nearby, and
        /// this line is how a production log tells placement working from never having run.</summary>
        internal static Action<string> PlanetSalvageSink;

        /// <summary>Flat-ground test SE's own planet Salvage generator applies to a candidate site.</summary>
        private const float PlanetSalvageSlopeDotLimit = 0.85f;
        private const int PlanetSalvagePlacementTries = 20;

        /// <summary>Whether this wrapper is a planet Salvage type (its definition sets
        /// <c>MaxPlanetRange</c>) that Factions places near the station under <paramref name="tuning"/>.</summary>
        private bool IsNearStationPlanetSalvage(FactionTuning tuning)
        {
            var def = m_contractTypeDefinition as MyContractTypeSalvageDefinition;
            return _vanilla is MyContractTypeSalvageStrategy
                && def != null && def.MaxPlanetRange.HasValue
                && tuning != null
                && PlanetSalvagePolicy.IsEnabled(tuning.PlanetSalvageMinDistanceKm, tuning.PlanetSalvageMaxDistanceKm);
        }

        /// <summary>
        /// Planet Salvage near the station. Reimplements the planet branch of
        /// <c>MyContractTypeSalvageStrategy.GenerateContract</c> (decompiled 1.211.017) with the wreck on
        /// the body whose gravity well holds the station, within the tuned ground band of the point
        /// below it, and a reward of <c>MinimumMoney + metres x PlanetSalvageRewardPerM</c>. Spawn-group
        /// filtering by planet and voxel material, the salvage item, and the contract object are
        /// vanilla's, so <c>MyContractSalvage</c> spawns and tracks it unchanged. See
        /// <see cref="PlanetSalvagePolicy"/>.
        /// </summary>
        private MyContractCreationResults GenerateNearStationPlanetSalvage(
            out MyContract contract, long factionId, long stationId, MyMinimalPriceCalculator calculator,
            MyFaction faction, FactionTuning tuning)
        {
            contract = null;
            var def = (MyContractTypeSalvageDefinition)m_contractTypeDefinition;
            IMyFactionStation station = faction.GetStationById(stationId);
            if (station == null) return MyContractCreationResults.Error;
            if (def.SpawnGroups == null || def.SpawnGroups.Count == 0) return MyContractCreationResults.Fail_Common;
            if (def.SalvageItemIds == null || def.SalvageItemIds.Count == 0) return MyContractCreationResults.Fail_Common;

            Vector3D stationPos = station.Position;
            MyPlanet planet = HostPlanet(stationPos);
            if (planet == null) return MyContractCreationResults.Fail_Impossible;

            List<MySpawnGroupDefinition> groups = PlanetSpawnGroups(def, planet);
            if (groups.Count == 0) return MyContractCreationResults.Fail_Common;

            Vector3D centre = planet.PositionComp.GetPosition();
            double radiusKm = planet.AverageRadius / 1000.0;
            Vec3 centreKm = new Vec3(centre.X / 1000.0, centre.Y / 1000.0, centre.Z / 1000.0);
            Vec3 stationKm = new Vec3(stationPos.X / 1000.0, stationPos.Y / 1000.0, stationPos.Z / 1000.0);

            Vector3D site = Vector3D.Zero;
            MySpawnGroupDefinition chosen = null;
            var usable = new List<MySpawnGroupDefinition>();
            for (int i = 0; i < PlanetSalvagePlacementTries && chosen == null; i++)
            {
                Vec3 dir = PlanetSalvagePolicy.SiteDirection(centreKm, radiusKm, stationKm,
                    tuning.PlanetSalvageMinDistanceKm, tuning.PlanetSalvageMaxDistanceKm,
                    MyRandom.Instance.NextDouble(), MyRandom.Instance.NextDouble());
                Vector3D surface = planet.GetClosestSurfacePointGlobal(
                    centre + new Vector3D(dir.X, dir.Y, dir.Z) * planet.AverageRadius);
                Vector3D normal;
                if (!planet.IsSurfaceFlat(surface, PlanetSalvageSlopeDotLimit, out normal)) continue;
                FilterByVoxelMaterial(groups, planet, ref surface, usable);
                if (usable.Count == 0) continue;
                site = surface;
                chosen = usable[MyRandom.Instance.Next(0, usable.Count)];
            }
            if (chosen == null) return MyContractCreationResults.Fail_Common;

            string prefabName = chosen.Prefabs[MyRandom.Instance.Next(0, chosen.Prefabs.Count)].SubtypeId;
            if (ExceedsPiratePcuLimit(calculator, prefabName)) return MyContractCreationResults.Fail_Common;

            SerializableDefinitionId itemId = def.SalvageItemIds[MyRandom.Instance.Next(0, def.SalvageItemIds.Count)];
            MyPhysicalItemDefinition item = MyDefinitionManager.Static.GetPhysicalItemDefinition(itemId);
            if (item == null) return MyContractCreationResults.Error;

            double distance = (site - stationPos).Length();
            long reward = PlanetSalvagePolicy.Reward(def.MinimumMoney, distance, tuning.PlanetSalvageRewardPerM);
            long contractId = MyEntityIdentifier.AllocateId(MyEntityIdentifier.ID_OBJECT_TYPE.CONTRACT);
            var condition = new MyObjectBuilder_ContractConditionDeliverItems
            {
                Id = MyEntityIdentifier.AllocateId(MyEntityIdentifier.ID_OBJECT_TYPE.CONTRACT_CONDITION),
                ContractId = contractId,
                FactionEndId = factionId,
                StationEndId = stationId,
                BlockEndId = 0L,
                SubId = 0,
                IsFinished = false,
                ItemType = itemId,
                ItemAmount = 1,
                ItemVolume = item.Volume,
                TransferItems = false
            };
            MyObjectBuilder_ContractSalvage ob = CreateCommonOb<MyObjectBuilder_ContractSalvage>(def, contractId, factionId, station, reward);
            ob.GridPosition = site;
            ob.PrefabName = prefabName;
            ob.GridEntityId = 0L;
            ob.GridDistance = distance;
            ob.PlanetEntityId = planet.EntityId;
            ob.SpawnGroupSubtypeId = chosen.Id.SubtypeId.String;
            ob.ContractCondition = condition;
            ob.ContractTypeDefinitionId = def.Id;

            var salvage = new MyContractSalvage();
            salvage.Init(ob);
            contract = salvage;

            Action<string> sink = PlanetSalvageSink;
            if (sink != null)
            {
                double groundKm = PlanetSalvagePolicy.GroundDistanceBetweenKm(centreKm, radiusKm, stationKm,
                    new Vec3(site.X / 1000.0, site.Y / 1000.0, site.Z / 1000.0));
                sink("PLANET_SALVAGE_POSTED contract=" + contractId + " faction=" + faction.Tag + " station=" + stationId
                    + " planet=" + planet.Generator.Id.SubtypeName
                    + " groundKm=" + groundKm.ToString("0.0", CultureInfo.InvariantCulture)
                    + " distanceM=" + distance.ToString("0", CultureInfo.InvariantCulture)
                    + " reward=" + reward + " prefab=" + prefabName);
            }
            return MyContractCreationResults.Success;
        }

        /// <summary>The live body <see cref="PlanetSalvagePolicy.HostBody"/> picks for
        /// <paramref name="stationPos"/>, among bodies that allow contract spawns. Where the world
        /// model has a record for the body, its <see cref="PlanetRecord.AllowsSurfaceStations"/> (the
        /// recipe's ruling) decides whether wrecks may land on it; otherwise SE's generator flag does.</summary>
        private MyPlanet HostPlanet(Vector3D stationPos)
        {
            List<MyPlanet> live = MyPlanets.GetPlanets();
            if (live == null || live.Count == 0) return null;

            var known = new Dictionary<string, PlanetRecord>();
            IPlanetCatalogue catalogue = _world != null ? _world.Planets : null;
            if (catalogue != null && catalogue.Planets != null)
                foreach (PlanetRecord r in catalogue.Planets)
                    if (r != null && r.Id != null) known[r.Id] = r;

            var records = new List<PlanetRecord>();
            var bodies = new Dictionary<string, MyPlanet>();
            foreach (MyPlanet planet in live)
            {
                if (planet == null || planet.Generator == null || !planet.Generator.AllowContractSpawns) continue;
                var gravity = planet.Components.Get<MyGravityProviderComponent>();
                string id = planet.EntityId.ToString();
                Vector3D c = planet.PositionComp.GetPosition();
                PlanetRecord rec;
                bool surface = known.TryGetValue(id, out rec) ? rec.AllowsSurfaceStations : planet.Generator.AllowSurfaceEconomyStations;
                records.Add(new PlanetRecord
                {
                    Id = id,
                    Center = new Vec3(c.X / 1000.0, c.Y / 1000.0, c.Z / 1000.0),
                    SurfaceRadius = planet.AverageRadius / 1000.0,
                    GravityRadius = gravity != null ? gravity.GravityLimit / 1000.0 : 0,
                    AllowsSurfaceStations = surface,
                });
                bodies[id] = planet;
            }

            PlanetRecord host = PlanetSalvagePolicy.HostBody(records,
                new Vec3(stationPos.X / 1000.0, stationPos.Y / 1000.0, stationPos.Z / 1000.0));
            MyPlanet found;
            return host != null && bodies.TryGetValue(host.Id, out found) ? found : null;
        }

        /// <summary>The definition's spawn groups that may appear on <paramref name="planet"/>: as
        /// SE's generator, a group naming no planets fits every body.</summary>
        private static List<MySpawnGroupDefinition> PlanetSpawnGroups(MyContractTypeSalvageDefinition def, MyPlanet planet)
        {
            var result = new List<MySpawnGroupDefinition>();
            foreach (string name in def.SpawnGroups)
            {
                var id = new MyDefinitionId(typeof(MyObjectBuilder_SpawnGroupDefinition), name);
                var group = MyDefinitionManager.Static.GetDefinition(id) as MySpawnGroupDefinition;
                if (group == null || group.Prefabs == null || group.Prefabs.Count == 0) continue;
                List<string> planets = group.PlanetaryInstallationSettings.Planets;
                if (planets == null || planets.Count == 0) { result.Add(group); continue; }
                foreach (string p in planets)
                    if (planet.Name != null && planet.Name.Contains(p)) { result.Add(group); break; }
            }
            return result;
        }

        /// <summary>SE's voxel-material filter for a planetary spawn group, as its generator applies it.</summary>
        private static void FilterByVoxelMaterial(List<MySpawnGroupDefinition> groups, MyPlanet planet,
                                                  ref Vector3D surface, List<MySpawnGroupDefinition> result)
        {
            result.Clear();
            MyVoxelMaterialDefinition material = planet.GetMaterialAt(ref surface);
            string type = material != null ? material.MaterialTypeName : null;
            foreach (MySpawnGroupDefinition g in groups)
            {
                List<string> materials = g.PlanetaryInstallationSettings.VoxelMaterials;
                if (materials == null || materials.Count == 0) result.Add(g);
                else if (type != null && materials.Contains(type)) result.Add(g);
            }
        }
    }
}
