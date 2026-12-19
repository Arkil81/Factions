using System;
using System.Collections.Generic;
using Factions.Core;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Sandbox.Game.Weapons;
using Sandbox.Game.World;
using SpaceEngineers.Game.Entities.Blocks;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Writes <c>CHARACTER_KILLED</c> (<see cref="KillReport"/>) when a human's or a bench phantom's
    /// character dies: SE's last damage record, the entity it names and its owner, the relation a
    /// turret of that owner reads toward the victim, and the armed or Factions-born grids within
    /// <see cref="KillReport.NeighbourRadiusKm"/>. FAC-687: a neutral player died by gunfire with
    /// nothing in the logs naming the shooter. One line per death, on every shard.
    /// </summary>
    internal static class DeathBlame
    {
        internal static Action<string> Sink;

        private static readonly List<MyEntity> Found = new List<MyEntity>();

        /// <summary>Session load. SE clears <c>OnCharacterDied</c> at unload, so this re-adds.</summary>
        internal static void Attach()
        {
            MyCharacter.OnCharacterDied -= OnDied;
            MyCharacter.OnCharacterDied += OnDied;
        }

        internal static void Detach()
        {
            MyCharacter.OnCharacterDied -= OnDied;
        }

        private static void OnDied(MyCharacter c)
        {
            try
            {
                Action<string> sink = Sink;
                if (sink == null || c == null || MySession.Static == null || !Sandbox.Game.Multiplayer.Sync.IsServer) return;
                long identity = c.GetPlayerIdentityId();
                bool phantom = BenchPhantoms.IsPhantomIdentity(identity);
                if (!phantom && !FactionsPlugin.IsHumanIdentity(identity)) return;
                sink(Describe(c, identity, phantom).Format());
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn("Death attribution failed: " + ex.Message);
            }
        }

        private static KillReport Describe(MyCharacter c, long identity, bool phantom)
        {
            Vector3D pos = c.PositionComp.GetPosition();
            var r = new KillReport
            {
                Identity = identity,
                Steam = MySession.Static.Players.TryGetSteamId(identity),
                Name = c.DisplayNameText,
                Phantom = phantom,
                XKm = pos.X / 1000.0, YKm = pos.Y / 1000.0, ZKm = pos.Z / 1000.0,
            };
            var stats = c.StatComp;
            if (stats != null)
            {
                MyDamageInformation last = stats.LastDamage;
                r.DamageType = last.Type.String;
                r.Damage = last.Amount;
                r.AttackerEntityId = last.AttackerId;
            }
            DescribeAttacker(r, identity);
            r.Near.AddRange(KillReport.Nearest(Neighbours(pos, identity), KillReport.MaxNeighbours));
            return r;
        }

        private static void DescribeAttacker(KillReport r, long victim)
        {
            if (r.AttackerEntityId == 0) { r.AttackerKind = "none"; return; }
            MyEntity e;
            if (!MyEntities.TryGetEntityById(r.AttackerEntityId, out e, true) || e == null) { r.AttackerKind = "gone"; return; }

            long owner = 0;
            var block = e as MyCubeBlock;
            var character = e as MyCharacter;
            var grid = e as MyCubeGrid;
            if (block != null)
            {
                r.AttackerKind = "block";
                r.AttackerBlock = block.BlockDefinition.Id.SubtypeName;
                grid = block.CubeGrid;
                owner = block.OwnerId != 0 ? block.OwnerId : BigOwner(grid);
                var turret = block as MyLargeTurretBase;
                var controller = block as MyTurretControlBlock;
                if (turret != null) r.AttackerTargets = Targets((ushort)turret.TargetFlags);
                else if (controller != null) r.AttackerTargets = Targets((ushort)controller.TargetFlags);
            }
            else if (character != null)
            {
                r.AttackerKind = "character";
                owner = character.GetPlayerIdentityId();
                r.AttackerHuman = FactionsPlugin.IsHumanIdentity(owner);
                MyCubeGrid hull = CrewPresence.CrewHull(character.EntityId);
                if (hull != null) r.AttackerCrewHull = hull.EntityId;
            }
            else if (grid != null)
            {
                r.AttackerKind = "grid";
                owner = BigOwner(grid);
            }
            else
            {
                var gun = e as IMyHandheldGunObject<MyGunBase>;
                var tool = e as IMyHandheldGunObject<MyToolBase>;
                if (gun != null) { r.AttackerKind = "tool"; owner = gun.OwnerIdentityId; }
                else if (tool != null) { r.AttackerKind = "tool"; owner = tool.OwnerIdentityId; }
                else r.AttackerKind = e.GetType().Name;
            }

            if (grid != null)
            {
                r.AttackerGridId = grid.EntityId;
                r.AttackerGridName = grid.DisplayName;
                r.AttackerSimBorn = NpcGridNaming.IsSimBornName(grid.Name);
            }
            r.AttackerOwner = owner;
            if (owner == 0) return;
            var faction = MySession.Static.Factions.TryGetPlayerFaction(owner);
            r.AttackerOwnerTag = faction != null ? faction.Tag : null;
            r.SeenRelation = MyIDModule.GetRelationPlayerPlayer(owner, victim).ToString();
            if (faction != null)
                r.Reputation = MySession.Static.Factions.GetRelationBetweenPlayerAndFaction(victim, faction.FactionId).Item2;
        }

        private static IEnumerable<KillNeighbour> Neighbours(Vector3D pos, long victim)
        {
            var sphere = new BoundingSphereD(pos, KillReport.NeighbourRadiusKm * 1000.0);
            Found.Clear();
            MyGamePruningStructure.GetAllTopMostEntitiesInSphere(ref sphere, Found);
            var result = new List<KillNeighbour>();
            var one = new List<MyCubeGrid>(1);
            foreach (MyEntity e in Found)
            {
                var grid = e as MyCubeGrid;
                if (grid == null || grid.Closed || grid.MarkedForClose) continue;
                bool simBorn = NpcGridNaming.IsSimBornName(grid.Name);
                int weapons = 0;
                foreach (MyCubeBlock b in grid.GetFatBlocks())
                    if (b is MyUserControllableGun || b is MyTurretControlBlock) weapons++;
                if (weapons == 0 && !simBorn) continue;
                long owner = BigOwner(grid);
                var faction = owner != 0 ? MySession.Static.Factions.TryGetPlayerFaction(owner) : null;
                one.Clear();
                one.Add(grid);
                string relation = owner != 0 ? MyIDModule.GetRelationPlayerPlayer(owner, victim).ToString() : null;
                int? rep = faction != null
                    ? MySession.Static.Factions.GetRelationBetweenPlayerAndFaction(victim, faction.FactionId).Item2
                    : (int?)null;
                result.Add(new KillNeighbour
                {
                    EntityId = grid.EntityId,
                    Name = grid.DisplayName,
                    OwnerTag = faction != null ? faction.Tag : null,
                    SimBorn = simBorn,
                    DistanceKm = Vector3D.Distance(pos, grid.PositionComp.GetPosition()) / 1000.0,
                    Weapons = weapons,
                    NonHostileTurrets = weapons > 0 ? NpcTurretTargeting.NonHostile(one) : 0,
                    Relation = relation,
                    Reputation = rep,
                });
            }
            Found.Clear();
            return result;
        }

        private static string Targets(ushort flags)
        {
            bool neutrals = (flags & (ushort)MyTurretTargetFlags.NotNeutrals) == 0;
            bool friends = (flags & (ushort)MyTurretTargetFlags.TargetFriends) != 0;
            return KillReport.Targets(neutrals, friends);
        }

        private static long BigOwner(MyCubeGrid grid)
        {
            return grid != null && grid.BigOwners != null && grid.BigOwners.Count > 0 ? grid.BigOwners[0] : 0;
        }
    }
}
