using System.Globalization;

namespace Factions.Wire
{
    /// <summary>An itemised price for buying one node, as numbers. The host fills it from the quote
    /// for <c>!factions station buy</c>; the client fills it from the station window's snapshot for
    /// its confirm box. Both then word it with <see cref="NodePurchaseText"/>.</summary>
    public struct NodePurchaseFacts
    {
        public string NodeId;
        /// <summary>The station's or node's name; empty for one with none.</summary>
        public string Name;
        public string SellerTag;
        public long Price;
        public long Ground;
        public long Station;
        public long Capabilities;
        public long Goods;
        public double Standing;
        public double Importance;
        public double Distress;
        /// <summary>The buyer's faction account, or below zero when not known.</summary>
        public long Wallet;
    }

    /// <summary>
    /// The words of a node purchase quote, shared by the chat verb and the station window's confirm
    /// so the two say the same thing. SE-free, C# 7.3, ASCII only.
    /// </summary>
    public static class NodePurchaseText
    {
        /// <summary>The facts the station window has for a node it shows as for sale.</summary>
        public static NodePurchaseFacts FromDetail(WireNodeDetail d)
        {
            return new NodePurchaseFacts
            {
                NodeId = d.Id,
                Name = d.HasStation ? d.DisplayName : null,
                SellerTag = d.PurchaseSellerTag,
                Price = d.PurchasePrice,
                Ground = d.PurchaseGround,
                Station = d.PurchaseStation,
                Capabilities = d.PurchaseCapabilities,
                Goods = d.PurchaseGoods,
                Standing = d.PurchaseStanding,
                Importance = d.PurchaseImportance,
                Distress = d.PurchaseDistress,
                Wallet = d.PurchaseWallet,
            };
        }

        /// <summary>"Ironhold (N035)", or the id alone when the node has no name of its own.</summary>
        public static string Place(NodePurchaseFacts f)
        {
            string id = f.NodeId ?? "";
            if (string.IsNullOrEmpty(f.Name) || string.Equals(f.Name, id, System.StringComparison.OrdinalIgnoreCase))
                return id;
            return f.Name + " (" + id + ")";
        }

        /// <summary>"[STCG] will sell N035 for 6,120,000 cr."</summary>
        public static string Offer(NodePurchaseFacts f)
        {
            return "[" + (f.SellerTag ?? "") + "] will sell " + Place(f) + " for " + Credits(f.Price) + ".";
        }

        /// <summary>The four book terms and the three multipliers, on one line.</summary>
        public static string Itemise(NodePurchaseFacts f)
        {
            return "ground " + Credits(f.Ground) + ", station " + Credits(f.Station)
                   + ", capabilities " + Credits(f.Capabilities) + ", goods " + Credits(f.Goods)
                   + "; x" + Factor(f.Standing) + " standing, x" + Factor(f.Importance)
                   + " importance to them, x" + Factor(f.Distress) + " their finances";
        }

        /// <summary>The faction account against the price: what it holds and what is still to deposit.
        /// Empty when the balance is not known.</summary>
        public static string AccountLine(NodePurchaseFacts f, string buyerTag)
        {
            if (f.Wallet < 0) return "";
            string held = "[" + (buyerTag ?? "") + "]'s faction account holds " + Credits(f.Wallet) + ".";
            long shortfall = f.Price - f.Wallet;
            return shortfall > 0 ? held + " Deposit at least " + Credits(shortfall) + " more to buy it." : held;
        }

        /// <summary>The station window's confirm: the offer, its terms, the account, and what buying
        /// does. Line breaks between them.</summary>
        public static string ConfirmBody(NodePurchaseFacts f, string buyerTag)
        {
            string account = AccountLine(f, buyerTag);
            return Offer(f) + "\n" + Itemise(f) + "."
                   + (account.Length > 0 ? "\n" + account : "")
                   + "\nThe node arrives at full hold with its station, stock and capabilities. The seller's"
                   + " ships fly home. Paid from the faction account; it cannot be undone.";
        }

        /// <summary>A whole-credit amount, grouped: "6,120,000 cr".</summary>
        public static string Credits(long credits)
        {
            return credits.ToString("N0", CultureInfo.InvariantCulture) + " cr";
        }

        /// <summary>The price as the Buy command's target carries it.</summary>
        public static string PriceTarget(long price)
        {
            return price.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Reads a Buy command's target; false for anything that is not a whole, non-negative
        /// number of credits.</summary>
        public static bool TryParsePriceTarget(string target, out long price)
        {
            return long.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out price);
        }

        private static string Factor(double x)
        {
            return x.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }
}
