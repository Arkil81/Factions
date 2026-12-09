using Factions.Core;
using Factions.Wire;

namespace Factions
{
    /// <summary>
    /// What a player is told about buying a node, for the chat verb and the station window alike, so
    /// the two never disagree. The figures are worded by <see cref="NodePurchaseText"/>, which the
    /// client also uses for its confirm box. Design: docs/economy-territory.md → "Buying a node — the
    /// peaceful conquest".
    /// </summary>
    internal static class NodePurchaseReplies
    {
        /// <summary>The quote's figures, with the node's name and the buyer's account balance.</summary>
        internal static NodePurchaseFacts Facts(PlayerNodePurchaseResult r, string name)
        {
            NodePurchaseQuote q = r.Quote;
            return new NodePurchaseFacts
            {
                NodeId = q.NodeId,
                Name = name,
                SellerTag = q.SellerTag,
                Price = q.Price,
                Ground = q.Ground,
                Station = q.Station,
                Capabilities = q.Capabilities,
                Goods = q.Goods,
                Standing = q.Standing,
                Importance = q.Importance,
                Distress = q.Distress,
                Wallet = r.WalletBalance,
            };
        }

        /// <summary>Why the node cannot be bought, as one sentence. A node off the buyer's map and a
        /// node that does not exist read the same, so the answer cannot be used to walk the map.</summary>
        internal static string NotForSale(NodePurchaseQuote q)
        {
            string id = q.NodeId ?? "";
            switch (q.Refusal)
            {
                case NodeSaleRefusal.NotKnown:
                case NodeSaleRefusal.NoSuchNode:
                    return id + " is not on your map. Only a node your faction has seen can be bought.";
                case NodeSaleRefusal.NotIdentified:
                    return "You have not identified who holds " + id + ". Get a closer look before buying it.";
                case NodeSaleRefusal.Unowned: return "Nobody holds " + id + ". Claim it instead.";
                case NodeSaleRefusal.PlayerOwned: return id + " belongs to a player faction and is not for sale.";
                case NodeSaleRefusal.OwnNode: return id + " is already yours.";
                case NodeSaleRefusal.NoSeller: return "The owner of " + id + " is not trading.";
                case NodeSaleRefusal.Implacable: return "[" + q.SellerTag + "] makes no agreements and will not sell " + id + ".";
                case NodeSaleRefusal.TradeBarred:
                    return "[" + q.SellerTag + "] will not trade with you (hostile standing, war or an embargo).";
                case NodeSaleRefusal.LastNode: return id + " is the last node [" + q.SellerTag + "] holds.";
                case NodeSaleRefusal.HomeNode: return id + " is [" + q.SellerTag + "]'s home.";
                case NodeSaleRefusal.UnderAttack:
                    return id + " is under attack or contested, or was attacked by players recently.";
            }
            return id + " is not for sale (" + q.Refusal + ").";
        }

        /// <summary>The chat quote: the offer and its terms, then how to pay or how to confirm.</summary>
        internal static string ChatQuote(string tag, PlayerNodePurchaseResult r, string name)
        {
            NodePurchaseQuote q = r.Quote;
            if (!q.ForSale) return NotForSale(q);
            NodePurchaseFacts f = Facts(r, name);
            string text = NodePurchaseText.Offer(f) + " " + NodePurchaseText.Itemise(f) + ". ";
            if (r.Shortfall > 0) return text + HowToFund(tag, r);
            return text + "Say '!factions station buy " + q.NodeId + " confirm' within the next few minutes to buy it"
                   + " from [" + tag + "]'s faction account.";
        }

        /// <summary>The answer to a confirm, from chat or from the window.</summary>
        internal static string Result(string tag, PlayerNodePurchaseResult r, bool window)
        {
            NodePurchaseQuote q = r.Quote;
            switch (r.Refusal)
            {
                case PlayerNodePurchaseRefusal.None:
                    return "[" + tag + "] now holds " + q.NodeId + ", bought from [" + r.PriorOwner + "] for "
                           + NodePurchaseText.Credits(q.Price) + ". It arrives at full hold; the seller's ships are flying home.";
                case PlayerNodePurchaseRefusal.NotForSale:
                    return NotForSale(q) + " Nothing was charged.";
                case PlayerNodePurchaseRefusal.NoQuote:
                    return "Ask for a price first: '!factions station buy " + q.NodeId + "'. Nothing was charged.";
                case PlayerNodePurchaseRefusal.PriceRose:
                    return "The price has risen from " + NodePurchaseText.Credits(r.QuotedPrice) + " to "
                           + NodePurchaseText.Credits(q.Price) + ". Nothing was charged; "
                           + (window ? "press Buy again to see the new price."
                                     : "say '!factions station buy " + q.NodeId + " confirm' again to buy at the new price.");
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

        private static string HowToFund(string tag, PlayerNodePurchaseResult r)
        {
            string held = r.WalletBalance >= 0
                ? "[" + tag + "]'s faction account holds " + NodePurchaseText.Credits(r.WalletBalance) + "; "
                : "";
            long need = r.Shortfall > 0 ? r.Shortfall : r.Quote.Price;
            return held + "deposit at least " + NodePurchaseText.Credits(need)
                   + " into it: K (terminal) > Factions > [" + tag + "] > Deposit.";
        }
    }
}
