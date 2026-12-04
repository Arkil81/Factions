using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NLog;
using Sandbox;
using Sandbox.Definitions;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Planet;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.Entity;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Buys a player-scanned hull from a store. SE's grid purchase (<c>MyStoreBlock.BuyPrefabInternal</c>)
    /// looks the offer's <c>PrefabName</c> up with <c>GetPrefabDefinition</c> and dereferences the
    /// result with no null check, and so does the spawner it hands off to. A capture is never an SE
    /// prefab definition (<see cref="CustomPrefabSpawner"/>), so without this the purchase of a
    /// scanned shelf hull throws on the server before anything spawns (FAC-557).
    ///
    /// <para>A prefix that takes over only when the offer names no SE definition. It runs SE's own
    /// steps in SE's order: the PCU check, the world limits, the free place near the store (above the
    /// planet for an outpost), then the spawn and the payment. Only the grids' source and the spawn
    /// differ: the grids come from <see cref="Captures"/>, and the spawn is
    /// <see cref="CustomPrefabSpawner.TrySpawnAt"/>, which is synchronous. The payment is taken before
    /// the spawn rather than after it, and refunded if the spawn fails.</para>
    ///
    /// <para>SE's spawner announces a prefab spawn on <c>MyVisualScriptLogicProvider.PrefabSpawnedDetailed</c>;
    /// this raises the same event with the first grid and the prefab name, so
    /// <see cref="StoreShipSaleMarks"/> confirms the sale exactly as it does for a vanilla hull.</para>
    ///
    /// <para>An offer that names neither a definition nor a capture is refused with
    /// <c>SpawnFailed</c>, where SE would have thrown.</para>
    /// </summary>
    internal static class StoreCapturePurchase
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);

        /// <summary>Where captured hulls are resolved: the authority's store, or a Nexus agent's copy.
        /// Null, or a null answer, hands every purchase to SE.</summary>
        internal static Func<CustomPrefabStore> Captures;

        private static MethodInfo _sendResult;

        internal static bool Bound { get; private set; }

        internal static void TryPatch(Harmony harmony)
        {
            if (harmony == null) return;
            try
            {
                MethodInfo target = AccessTools.Method(typeof(MyStoreBlock), "BuyPrefabInternal");
                _sendResult = AccessTools.Method(typeof(MyStoreBlock), "SendBuyItemResult",
                    new[] { typeof(long), typeof(string), typeof(long), typeof(int), typeof(MyStoreBuyItemResults) });
                if (target == null || _sendResult == null)
                {
                    Log.Info("StoreCapturePurchase: MyStoreBlock.BuyPrefabInternal or SendBuyItemResult not found; a scanned hull cannot be bought from a store.");
                    return;
                }
                // Low priority, so StoreShipSaleMarks' prefix has noted the purchase before this one
                // skips the original.
                var prefix = new HarmonyMethod(typeof(StoreCapturePurchase)
                    .GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.Low };
                harmony.Patch(target, prefix: prefix);
                Bound = true;
                Log.Info("StoreCapturePurchase: bound; a scanned hull can be bought from a store.");
            }
            catch (Exception ex)
            {
                Log.Info("StoreCapturePurchase: could not patch the grid purchase: " + ex.Message);
            }
        }

        private static bool Prefix(MyStoreBlock __instance, MyStoreItem storeItem, int amount, MyPlayer player,
            MyFaction faction, Vector3D storePosition, long safezoneId, MyStationTypeEnum stationType, long totalPrice)
        {
            try
            {
                if (storeItem == null || string.IsNullOrEmpty(storeItem.PrefabName) || MyDefinitionManager.Static == null)
                    return true;
                if (MyDefinitionManager.Static.GetPrefabDefinition(storeItem.PrefabName) != null) return true;

                MyObjectBuilder_CubeGrid[] grids = null;
                CustomPrefabStore captures = Captures != null ? Captures() : null;
                if (captures == null || !captures.TryGetGrids(storeItem.PrefabName, out grids) || grids == null || grids.Length == 0)
                {
                    Log.Warn("STORE_BUY_REFUSED prefab=" + storeItem.PrefabName + " reason=no-definition-or-capture");
                    Send(__instance, storeItem, amount, totalPrice, MyStoreBuyItemResults.SpawnFailed);
                    return false;
                }

                Buy(__instance, storeItem, amount, player, faction, storePosition, safezoneId, stationType, totalPrice, grids);
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "StoreCapturePurchase: a scanned hull's purchase failed.");
                TrySend(__instance, storeItem, amount, totalPrice, MyStoreBuyItemResults.SpawnFailed);
            }
            return false;
        }

        private static void Buy(MyStoreBlock block, MyStoreItem storeItem, int amount, MyPlayer player, MyFaction faction,
            Vector3D storePosition, long safezoneId, MyStationTypeEnum stationType, long totalPrice,
            MyObjectBuilder_CubeGrid[] grids)
        {
            long buyer = player.Identity.IdentityId;

            bool pcuOk = true;
            if (!MyBlockLimits.IsUserIgnoringPcuLimits(buyer))
            {
                switch (MySession.Static.BlockLimitsEnabled)
                {
                    case MyBlockLimitsEnabledEnum.NONE:
                        break;
                    case MyBlockLimitsEnabledEnum.GLOBALLY:
                    case MyBlockLimitsEnabledEnum.PER_FACTION:
                    case MyBlockLimitsEnabledEnum.PER_PLAYER:
                        pcuOk = player.Identity.BlockLimits.PCU >= storeItem.PrefabTotalPcu || MySession.Static.TotalPCU == 0;
                        break;
                    default:
                        pcuOk = false;
                        break;
                }
            }
            if (faction == null)
            {
                Send(block, storeItem, amount, 0, MyStoreBuyItemResults.StoreNotOwnedByFaction);
                return;
            }
            if (!pcuOk)
            {
                Send(block, storeItem, amount, 0, MyStoreBuyItemResults.NotEnoughPCU);
                return;
            }

            var perType = new Dictionary<string, int>();
            int pcu, totalBlocks;
            bool overLimits;
            MyBlockLimits.GetBlockLimits(grids, perType, out pcu, out totalBlocks, out overLimits);
            string failedBlockType;
            MySession.LimitResult limit = MySession.Static.IsWithinWorldLimits(out failedBlockType, buyer, null, pcu,
                totalBlocks, overLimits ? MySession.Static.MaxGridSize + 1 : 0, perType);
            if (limit != MySession.LimitResult.Passed)
            {
                Send(block, storeItem, amount, 0, LimitError(limit));
                return;
            }

            MatrixD rootWorld;
            if (!TryPlace(grids, storePosition, safezoneId, stationType, out rootWorld))
            {
                Send(block, storeItem, amount, 0, MyStoreBuyItemResults.FreePositionNotFound);
                return;
            }

            if (!MyBankingSystem.ChangeBalance(buyer, -totalPrice))
            {
                Send(block, storeItem, amount, 0, MyStoreBuyItemResults.NotEnoughMoney);
                return;
            }

            List<MyCubeGrid> spawned;
            if (!CustomPrefabSpawner.TrySpawnAt(grids, rootWorld, buyer, out spawned) || spawned == null || spawned.Count == 0)
            {
                MyBankingSystem.ChangeBalance(buyer, totalPrice);
                Log.Warn("STORE_BUY_SPAWN_FAILED prefab=" + storeItem.PrefabName + " buyer=" + buyer);
                Send(block, storeItem, amount, totalPrice, MyStoreBuyItemResults.SpawnFailed);
                return;
            }

            storeItem.Amount -= amount;
            MyBankingSystem.ChangeBalance(faction.FactionId, totalPrice);
            Send(block, storeItem, amount, totalPrice, MyStoreBuyItemResults.Success);

            var announce = MyVisualScriptLogicProvider.PrefabSpawnedDetailed;
            if (announce != null) announce(spawned[0].EntityId, storeItem.PrefabName);
        }

        /// <summary>SE's placement: a free spot near the store, or for an outpost a spot above the
        /// planet with the hull's up away from it. The root grid is put where SE would put a prefab
        /// whose bounding sphere is centred on that spot.</summary>
        private static bool TryPlace(MyObjectBuilder_CubeGrid[] grids, Vector3D storePosition, long safezoneId,
            MyStationTypeEnum stationType, out MatrixD rootWorld)
        {
            rootWorld = MatrixD.Identity;

            MyEntity safezone = null;
            if (safezoneId != 0L) MyEntities.TryGetEntityById(safezoneId, out safezone);

            BoundingBox box = BoundingBox.CreateInvalid();
            foreach (MyObjectBuilder_CubeGrid grid in grids)
                if (grid != null) box.Include(grid.CalculateBoundingBox());
            BoundingSphere sphere = BoundingSphere.CreateFromBoundingBox(box);

            Vector3D forward = Vector3D.Forward;
            Vector3D up = Vector3D.Up;
            Vector3D? place;
            if (stationType != MyStationTypeEnum.Outpost)
            {
                place = MyEntities.FindFreePlace(storePosition, 60f, 20, 5, 1f, safezone);
            }
            else
            {
                MyPlanet planet = MyPlanets.Static.GetClosestPlanet(storePosition);
                if (planet == null) return false;
                var info = new SpawnInfo
                {
                    CollisionRadius = sphere.Radius,
                    Planet = planet,
                    PlanetDeployAltitude = sphere.Radius * 1.05f,
                };
                place = MyRespawnComponentBase.FindPositionAbovePlanet(storePosition, ref info, false, 1, 30, 60f, safezone);
                up = Vector3D.Normalize(storePosition - planet.PositionComp.GetPosition());
                forward = Vector3D.CalculatePerpendicularVector(up);
            }
            if (!place.HasValue) return false;

            MatrixD world = MatrixD.CreateWorld(place.Value, forward, up);
            Vector3D centre = Vector3D.TransformNormal((Vector3D)sphere.Center, world);
            rootWorld = MatrixD.CreateWorld(place.Value - centre, forward, up);
            return true;
        }

        private static MyStoreBuyItemResults LimitError(MySession.LimitResult result)
        {
            switch (result)
            {
                case MySession.LimitResult.MaxGridSize: return MyStoreBuyItemResults.LimitsGridSize;
                case MySession.LimitResult.NoFaction: return MyStoreBuyItemResults.LimitsNoFaction;
                case MySession.LimitResult.BlockTypeLimit: return MyStoreBuyItemResults.LimitsPerBlockType;
                case MySession.LimitResult.MaxBlocksPerPlayer: return MyStoreBuyItemResults.LimitsPlayer;
                default: return MyStoreBuyItemResults.NotEnoughPCU;
            }
        }

        private static void Send(MyStoreBlock block, MyStoreItem item, int amount, long price, MyStoreBuyItemResults result)
        {
            _sendResult.Invoke(block, new object[] { item.Id, item.PrefabName ?? "", price, amount, result });
        }

        private static void TrySend(MyStoreBlock block, MyStoreItem item, int amount, long price, MyStoreBuyItemResults result)
        {
            try
            {
                if (block != null && item != null && _sendResult != null) Send(block, item, amount, price, result);
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "StoreCapturePurchase: could not answer a failed purchase.");
            }
        }
    }
}
