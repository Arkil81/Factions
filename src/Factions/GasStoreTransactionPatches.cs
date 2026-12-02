using System;
using System.Reflection;
using HarmonyLib;
using Sandbox.Definitions;
using VRage.Game.Entity;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.ModAPI;
using VRage.Game.ObjectBuilders.Definitions;
using Factions.Core;

namespace Factions
{
    /// <summary>
    /// The gas sibling of <see cref="BuyPhysicalItemInternalPatch"/>, and deliberately a separate
    /// patch rather than a widening of it.
    ///
    /// <para>Both existing postfixes bail on <c>storeItem.Item == null</c>, which is true of
    /// <b>every</b> gas row by construction — a gas <c>MyStoreItem</c> carries no
    /// <c>MyDefinitionId</c> at all and is identified by its <c>ItemTypes</c>. So the existing patch
    /// is correctly inert for gas and must stay that way; relaxing that null check would let a gas
    /// row through a path that then has no item to name.</para>
    ///
    /// <para>Without this, a player's gas purchase delivers gas and moves credits in SE while
    /// <c>SpatialNode.Inventory</c> and the faction treasury never see it — the same failure
    /// <see cref="StoreTransactionPatches"/> exists to prevent on the physical-item side.</para>
    ///
    /// <para>Patched on <c>BuyGasStation</c> rather than <c>BuyGasInternal</c> because only the
    /// former carries the <see cref="IMyFactionStation"/>; the mutation it delegates to still
    /// happens inside the wrapped call, so the prefix/postfix amount diff works the same.</para>
    ///
    /// <para>The prefix also refuses a purchase into the buyer's suit that the suit cannot hold
    /// (see <c>OverfillsSuit</c>). A refused call leaves <c>Amount</c> untouched, so the postfix
    /// books nothing.</para>
    /// </summary>
    [HarmonyPatch(typeof(MyStoreBlock), "BuyGasStation")]
    static class BuyGasStationPatch
    {
        /// <summary>SE's private <c>SendBuyItemResult(long id, int amount, MyStoreBuyItemResults)</c>,
        /// which answers the requesting client. Null if it did not resolve: the refusal still stands,
        /// and the client only misses the reason.</summary>
        private static readonly MethodInfo SendBuyItemResult = AccessTools.Method(typeof(MyStoreBlock),
            "SendBuyItemResult", new[] { typeof(long), typeof(int), typeof(MyStoreBuyItemResults) });

        [HarmonyPrefix]
        static bool Prefix(MyStoreBlock __instance, MyStoreItem storeItem, int amount, MyPlayer player,
                           IMyFactionStation station, MyEntity entity, MyDefinitionId gasId,
                           out StoreTxState __state)
        {
            __state = new StoreTxState { Amount = -1, Balance = 0 };
            if (storeItem == null || station == null) return true;

            if (OverfillsSuit(amount, player, entity, gasId))
            {
                if (SendBuyItemResult != null)
                    SendBuyItemResult.Invoke(__instance,
                        new object[] { storeItem.Id, amount, MyStoreBuyItemResults.NotEnoughSpaceInTank });
                return false;
            }

            __state = new StoreTxState
            {
                Amount  = storeItem.Amount,
                Balance = StoreTransactionHelpers.GetBalance(station.FactionId),
            };
            return true;
        }

        /// <summary>A purchase aimed at the buyer's own suit that is larger than the suit's free space.
        ///
        /// <para>SE refuses a tank purchase that does not fit, but its suit branch only checks that the
        /// suit is below full, then clamps the fill, discards the rest and charges for all of it. One
        /// store unit is 1,000 L and a vanilla suit holds 30 L of oxygen, so without this every
        /// station gas purchase into a suit destroyed gas the buyer paid for. This applies SE's tank
        /// rule to the suit. A suit that a mod makes big enough still buys.</para>
        ///
        /// <para>Provenance: FAC-568.</para></summary>
        private static bool OverfillsSuit(int amount, MyPlayer player, MyEntity entity, MyDefinitionId gasId)
        {
            MyCharacter character = player != null ? player.Character : null;
            if (character == null || entity != character || character.OxygenComponent == null) return false;
            MyCharacterDefinition def = character.Definition;
            if (def == null || def.SuitResourceStorage == null) return false;
            foreach (SuitResourceDefinition storage in def.SuitResourceStorage)
            {
                if ((MyDefinitionId)storage.Id != gasId) continue;
                double fill = character.OxygenComponent.GetGasFillLevel(gasId);
                double free = Math.Max(0.0, (1.0 - fill) * storage.MaxCapacity);
                return !GasStoreUnits.Fits(amount, free);
            }
            return false;
        }

        [HarmonyPostfix]
        static void Postfix(MyStoreItem storeItem, int amount, IMyFactionStation station,
                            MyDefinitionId gasId, MyPlayer player, StoreTxState __state)
        {
            if (storeItem == null || station == null || __state.Amount < 0) return;
            // BuyGasInternal has several early returns (tank full, wrong inventory, not enough gas in
            // the source tanks) that leave Amount untouched. Only a completed purchase moves it.
            if (__state.Amount - storeItem.Amount != amount) return;

            string invKey = InventoryKeyMapper.FromTypeIdAndSubtype(
                gasId.TypeId.ToString(), gasId.SubtypeName);
            if (string.IsNullOrEmpty(invKey)) return;

            long balanceAfter = StoreTransactionHelpers.GetBalance(station.FactionId);
            long creditsDelta = balanceAfter - __state.Balance;

            // The store trades kilolitres; node inventory counts litres. Debiting the store amount
            // directly would under-debit the node by a factor of a thousand.
            long litres = GasStoreUnits.ToLitres(amount);
            if (litres <= 0 || litres > int.MaxValue) return;

            FactionsPlugin.Instance?.OnStationItemTransacted(
                station.Id, invKey, (int)litres, isBuy: true, creditsDelta: creditsDelta,
                buyerIdentityId: StoreTransactionHelpers.IdentityOf(player));
        }
    }
}
