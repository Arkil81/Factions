using System;
using System.Globalization;
using Sandbox.Game.World;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;
using Factions.Core;

namespace Factions.Commands
{
    /// <summary>
    /// The chat half of a player faction buying a node from the NPC faction that holds it (FAC-566;
    /// docs/economy-territory.md → "Buying a node — the peaceful conquest"). Acts on the node the caller
    /// is standing at, so it needs neither a node id nor the client plugin.
    ///
    /// <para><b>Two verbs, as Expand.</b> A bare call quotes and remembers the price for the caller;
    /// only <c>confirm</c> charges, and only against that quote.</para>
    /// </summary>
    public class PlayerBuyNodeCommands : CommandModule
    {
        [Command("factions station buy", "Buy the NPC node you are standing at for your faction: !factions station buy [confirm]")]
        [Permission(MyPromoteLevel.None)]
        public void Buy(string confirm = null)
        {
            bool commit = string.Equals(confirm, "confirm", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(confirm) && !commit)
            {
                Context.Respond("Usage: !factions station buy (quote) or !factions station buy confirm (buy).");
                return;
            }

            MyFaction seFaction;
            FactionState buyer;
            string error;
            if (!PlayerCommandHelpers.TryResolveCallerSeFaction(Context, out seFaction, out buyer, out error))
            {
                Context.Respond(error);
                return;
            }
            Vec3 posKm;
            if (!PlayerCommandHelpers.TryResolvePositionKm(Context, out posKm, out error))
            {
                Context.Respond(error);
                return;
            }

            FactionRuntime runtime = FactionsPlugin.Instance.Runtime;
            SpatialNode node = runtime.NodeForSaleNear(posKm, seFaction.Tag);
            if (node == null)
            {
                Context.Respond("No node held by another faction within "
                                + runtime.World.Tuning.NodePurchaseRadiusKm.ToString("0.#", CultureInfo.InvariantCulture)
                                + " km of you. Fly to the station or site you want to buy.");
                return;
            }

            long playerIdentityId = PlayerCommandHelpers.CallerIdentity(Context);
            if (!commit)
            {
                PlayerNodePurchaseResult quote = runtime.QuoteNodeForPlayer(
                    buyer, seFaction.Tag, playerIdentityId, seFaction.FactionId, node.Id);
                Context.Respond(quote == null ? "Factions runtime not ready." : DescribeQuote(seFaction.Tag, quote));
                return;
            }

            string refusal = PlayerAuthority.SpendRefusal(playerIdentityId, seFaction.Tag);
            if (refusal != null) { Context.Respond(refusal); return; }

            PlayerNodePurchaseResult result = runtime.BuyNodeForPlayer(
                buyer, seFaction.Tag, playerIdentityId, seFaction.FactionId, node.Id);
            Context.Respond(result == null ? "Factions runtime not ready." : DescribeResult(seFaction.Tag, result));
        }

        private static string DescribeQuote(string tag, PlayerNodePurchaseResult r)
        {
            NodePurchaseQuote q = r.Quote;
            if (!q.ForSale) return q.NodeId + " is not for sale: " + Why(q) + ".";
            string text = "[" + q.SellerTag + "] will sell " + q.NodeId + " for " + Cr(q.Price) + " — "
                          + Itemise(q) + ". ";
            if (r.Shortfall > 0) return text + HowToFund(tag, r);
            return text + "Say '!factions station buy confirm' within "
                   + "the next few minutes to buy it from [" + tag + "]'s faction account.";
        }

        private static string DescribeResult(string tag, PlayerNodePurchaseResult r)
        {
            NodePurchaseQuote q = r.Quote;
            switch (r.Refusal)
            {
                case PlayerNodePurchaseRefusal.None:
                    return "[" + tag + "] now holds " + q.NodeId + ", bought from [" + r.PriorOwner + "] for "
                           + Cr(q.Price) + ". It arrives at full hold; the seller's ships are flying home.";
                case PlayerNodePurchaseRefusal.NotForSale:
                    return q.NodeId + " is not for sale: " + Why(q) + ". Nothing was charged.";
                case PlayerNodePurchaseRefusal.NoQuote:
                    return "Ask for a price first: '!factions station buy'. Nothing was charged.";
                case PlayerNodePurchaseRefusal.PriceRose:
                    return "The price has risen from " + Cr(r.QuotedPrice) + " to " + Cr(q.Price)
                           + ". Nothing was charged; say '!factions station buy confirm' again to buy at the new price.";
                case PlayerNodePurchaseRefusal.ChargeRefused:
                    return "Not enough in the faction account. Nothing was charged. " + HowToFund(tag, r);
                case PlayerNodePurchaseRefusal.EconomyUnavailable:
                    return "The economy isn't available right now. Nothing was charged.";
                case PlayerNodePurchaseRefusal.NoFaction:
                    return "You are not in a faction.";
                case PlayerNodePurchaseRefusal.TransferFailed:
                    return "The sale could not be completed; the charge was returned to the faction account.";
            }
            return r.Refusal.ToString();
        }

        private static string Why(NodePurchaseQuote q)
        {
            switch (q.Refusal)
            {
                case NodeSaleRefusal.Unowned: return "nobody holds it — claim it instead";
                case NodeSaleRefusal.PlayerOwned: return "a player faction's node is not for sale";
                case NodeSaleRefusal.OwnNode: return "it is already yours";
                case NodeSaleRefusal.NoSeller: return "its owner is not trading";
                case NodeSaleRefusal.Implacable: return "[" + q.SellerTag + "] makes no agreements";
                case NodeSaleRefusal.TradeBarred: return "[" + q.SellerTag + "] will not trade with you (hostile standing or an embargo)";
                case NodeSaleRefusal.LastNode: return "it is the last node [" + q.SellerTag + "] holds";
                case NodeSaleRefusal.HomeNode: return "it is [" + q.SellerTag + "]'s home";
                case NodeSaleRefusal.UnderAttack: return "it is under attack or contested";
                case NodeSaleRefusal.SellerCooldown:
                    return "[" + q.SellerTag + "] sold a node recently and will sell again in "
                           + Hours(q.SellerCooldownUntilUtc - FactionsPlugin.Instance.Runtime.World.UtcNow);
                case NodeSaleRefusal.NoSuchNode: return "no such node";
            }
            return q.Refusal.ToString();
        }

        private static string Itemise(NodePurchaseQuote q)
        {
            return "ground " + Cr(q.Ground) + ", station " + Cr(q.Station) + ", capabilities " + Cr(q.Capabilities)
                   + ", goods " + Cr(q.Goods) + "; ×" + q.Standing.ToString("0.00", CultureInfo.InvariantCulture)
                   + " standing, ×" + q.Importance.ToString("0.00", CultureInfo.InvariantCulture)
                   + " importance to them, ×" + q.Distress.ToString("0.00", CultureInfo.InvariantCulture) + " their finances";
        }

        private static string HowToFund(string tag, PlayerNodePurchaseResult r)
        {
            string held = r.WalletBalance >= 0
                ? "[" + tag + "]'s faction account holds " + Cr(r.WalletBalance) + "; "
                : "";
            long need = r.Shortfall > 0 ? r.Shortfall : r.Quote.Price;
            return held + "deposit at least " + Cr(need) + " into it: K (terminal) > Factions > [" + tag + "] > Deposit.";
        }

        private static string Cr(long credits)
        {
            return credits.ToString("N0", CultureInfo.InvariantCulture) + " cr";
        }

        private static string Hours(TimeSpan span)
        {
            double h = Math.Max(0.0, span.TotalHours);
            return h >= 1.0 ? h.ToString("0.#", CultureInfo.InvariantCulture) + " h"
                            : Math.Ceiling(span.TotalMinutes).ToString("0", CultureInfo.InvariantCulture) + " min";
        }
    }
}
