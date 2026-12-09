using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Why a player faction's purchase did not happen. <see cref="None"/> is the success case.</summary>
    public enum PlayerNodePurchaseRefusal
    {
        None = 0,
        /// <summary>The owner will not sell; <see cref="NodePurchaseQuote.Refusal"/> says why.</summary>
        NotForSale,
        NoFaction,
        /// <summary>No SE economy to charge (offline sim, banking not loaded).</summary>
        EconomyUnavailable,
        /// <summary>SE refused the debit: the faction account would have gone below zero. Nothing moved.</summary>
        ChargeRefused,
        /// <summary>No standing quote for this node from this player.</summary>
        NoQuote,
        /// <summary>The price rose since the quote, or above the price the window showed; the new quote
        /// now stands.</summary>
        PriceRose,
        /// <summary>The charge went through and the transfer did not; the charge was returned.</summary>
        TransferFailed,
    }

    /// <summary>Everything the host resolves before a purchase can be decided.</summary>
    public sealed class PlayerNodePurchaseRequest
    {
        /// <summary>The buying player faction's tag.</summary>
        public string FactionTag;
        /// <summary>Its roster state, or null when it has never been registered.</summary>
        public FactionState Buyer;
        /// <summary>SE faction id: the account that pays.</summary>
        public long FactionIdentityId;
        /// <summary>The player asking. Quotes are remembered per player.</summary>
        public long PlayerIdentityId;
        public string NodeId;
        /// <summary>The roster state of the node's owner, or null.</summary>
        public FactionState Seller;
        /// <summary>The stores the buyer sees the world through -- the player's own detections and
        /// their faction's, the union the map draws. Only a node on that map can be bought. Null
        /// knows the buyer's own estate and its birthright and nothing else.</summary>
        public IList<FactionKnowledge> Knowledge;
    }

    public sealed class PlayerNodePurchaseResult
    {
        public PlayerNodePurchaseRefusal Refusal;
        public NodePurchaseQuote Quote;
        /// <summary>What the faction account holds, or -1 when there is no economy to ask.</summary>
        public long WalletBalance = -1;
        /// <summary>Who held the node; set on success.</summary>
        public string PriorOwner;
        /// <summary>The price a <see cref="PlayerNodePurchaseRefusal.PriceRose"/> was quoted at.</summary>
        public long QuotedPrice;
        public bool Ok { get { return Refusal == PlayerNodePurchaseRefusal.None; } }

        /// <summary>Credits still to deposit before the purchase can be paid; 0 when it can, or when
        /// the balance is unknown.</summary>
        public long Shortfall
        {
            get { return WalletBalance < 0 || Quote == null ? 0 : Math.Max(0L, Quote.Price - WalletBalance); }
        }
    }

    /// <summary>
    /// A player faction buying a node from the NPC faction that holds it. Design:
    /// docs/economy-territory.md → "Buying a node — the peaceful conquest".
    ///
    /// <para><b>Quote, then confirm.</b> <see cref="Quote"/> remembers the price it gave each player for
    /// <see cref="FactionTuning.NodePurchaseQuoteMinutes"/>; <see cref="Commit"/> buys only against a
    /// standing quote for the same node, and refuses a price that has risen since (a fall is charged at
    /// the lower price). The act spends the faction's money and cannot be undone, so a confirm must not
    /// be able to spend more than the player was shown.</para>
    ///
    /// <para>A window that shows the quote itself confirms with <see cref="CommitAtShownPrice"/>
    /// instead: the price it showed is the ceiling, so no standing quote is needed and the same rule
    /// holds -- nothing above what the player saw is ever charged.</para>
    ///
    /// <para><b>Only a node on the buyer's map, whose owner they have identified, is for sale</b>
    /// (<see cref="PlayerNodePurchaseRequest.Knowledge"/>, <see cref="NodePurchaseKnowledge.Gate"/>); any
    /// other is refused as <see cref="NodeSaleRefusal.NotKnown"/> or
    /// <see cref="NodeSaleRefusal.NotIdentified"/>, with no seller and no price, on the quote and on the
    /// confirm alike.</para>
    ///
    /// <para><b>Charge, then commit</b>, as <see cref="PlayerExpandService"/>: SE's own refusal of a
    /// below-zero debit is the gate, the ledger moves with the wallet, and the seller is paid only by
    /// <see cref="WorldModel.SellNode"/>.</para>
    ///
    /// <para>One instance per session: the quotes live in it. Not persisted -- a restart drops them and
    /// the player asks again.</para>
    /// </summary>
    public sealed class PlayerNodePurchaseService
    {
        private struct StandingQuote
        {
            public string NodeId;
            public long Price;
            public DateTime AtUtc;
        }

        private readonly WorldModel _world;
        private readonly IEconomyGateway _economy;
        private readonly Action<string> _log;
        private readonly Dictionary<long, StandingQuote> _quotes = new Dictionary<long, StandingQuote>();

        public PlayerNodePurchaseService(WorldModel world, IEconomyGateway economy, Action<string> log)
        {
            if (world == null) throw new ArgumentNullException("world");
            _world = world;
            _economy = economy;
            _log = log;
        }

        /// <summary>The price and verdict for <paramref name="req"/>'s node, remembered for the player
        /// when the node is for sale.</summary>
        public PlayerNodePurchaseResult Quote(PlayerNodePurchaseRequest req)
        {
            if (req == null) throw new ArgumentNullException("req");
            PlayerNodePurchaseResult result = Evaluate(req);
            if (result.Quote.ForSale && req.PlayerIdentityId != 0)
                _quotes[req.PlayerIdentityId] = new StandingQuote
                {
                    NodeId = req.NodeId, Price = result.Quote.Price, AtUtc = _world.UtcNow,
                };
            else if (!result.Quote.ForSale)
                result.Refusal = PlayerNodePurchaseRefusal.NotForSale;
            return result;
        }

        /// <summary>The price and verdict, as <see cref="Quote"/>, remembered for nobody: what a window
        /// shows before the player has asked for anything. Charges nothing and logs nothing.</summary>
        public PlayerNodePurchaseResult Preview(PlayerNodePurchaseRequest req)
        {
            if (req == null) throw new ArgumentNullException("req");
            PlayerNodePurchaseResult result = Evaluate(req);
            if (!result.Quote.ForSale) result.Refusal = PlayerNodePurchaseRefusal.NotForSale;
            return result;
        }

        /// <summary>Charges for and transfers the node. <paramref name="ensureRegistered"/> brings the
        /// buyer onto the roster and runs only after the money has moved.</summary>
        public PlayerNodePurchaseResult Commit(PlayerNodePurchaseRequest req, Func<FactionState> ensureRegistered)
        {
            return Commit(req, ensureRegistered, null);
        }

        /// <summary>As <see cref="Commit(PlayerNodePurchaseRequest, Func{FactionState})"/>, for a window
        /// that showed the player <paramref name="shownPrice"/>: buys at the current price when it is
        /// no higher, and otherwise refuses with <see cref="PlayerNodePurchaseRefusal.PriceRose"/> and
        /// charges nothing.</summary>
        public PlayerNodePurchaseResult CommitAtShownPrice(PlayerNodePurchaseRequest req, Func<FactionState> ensureRegistered,
                                                           long shownPrice)
        {
            return Commit(req, ensureRegistered, shownPrice);
        }

        private PlayerNodePurchaseResult Commit(PlayerNodePurchaseRequest req, Func<FactionState> ensureRegistered,
                                                long? shownPrice)
        {
            if (req == null) throw new ArgumentNullException("req");
            PlayerNodePurchaseResult result = Evaluate(req);
            NodePurchaseQuote q = result.Quote;

            if (string.IsNullOrEmpty(req.FactionTag) || req.FactionIdentityId == 0)
                return Refuse(result, PlayerNodePurchaseRefusal.NoFaction);
            if (!q.ForSale)
            {
                _quotes.Remove(req.PlayerIdentityId);
                return Refuse(result, PlayerNodePurchaseRefusal.NotForSale);
            }

            long ceiling;
            if (shownPrice.HasValue)
            {
                ceiling = shownPrice.Value;
            }
            else
            {
                StandingQuote standing;
                double maxAgeMinutes = Math.Max(0.0, _world.Tuning.NodePurchaseQuoteMinutes);
                if (!_quotes.TryGetValue(req.PlayerIdentityId, out standing)
                    || !string.Equals(standing.NodeId, req.NodeId, StringComparison.Ordinal)
                    || (_world.UtcNow - standing.AtUtc).TotalMinutes > maxAgeMinutes)
                    return Refuse(result, PlayerNodePurchaseRefusal.NoQuote);
                ceiling = standing.Price;
            }
            if (q.Price > ceiling)
            {
                result.QuotedPrice = ceiling;
                _quotes[req.PlayerIdentityId] = new StandingQuote { NodeId = req.NodeId, Price = q.Price, AtUtc = _world.UtcNow };
                return Refuse(result, PlayerNodePurchaseRefusal.PriceRose);
            }

            if (q.Price > 0)
            {
                if (_economy == null) return Refuse(result, PlayerNodePurchaseRefusal.EconomyUnavailable);
                if (!_economy.ChangeFactionBalance(req.FactionIdentityId, -q.Price))
                    return Refuse(result, PlayerNodePurchaseRefusal.ChargeRefused);
            }

            // The wallet has moved; the ledger moves with it, or the mirror's next push hands the
            // charge back. A faction registering now starts its ledger from the wallet as it stands
            // after the charge, so it is not debited twice.
            FactionState buyer = req.Buyer;
            if (buyer != null && q.Price > 0) _world.Spend(req.FactionTag, q.Price, MoneyCause.NodePurchase, req.NodeId, q.SellerTag);
            if (buyer == null && ensureRegistered != null) buyer = ensureRegistered();

            string prior = _world.SellNode(req.FactionTag, req.NodeId, req.Seller, q.Price);
            if (prior == null)
            {
                if (q.Price > 0)
                {
                    _economy.ChangeFactionBalance(req.FactionIdentityId, q.Price);
                    _world.AddTreasury(req.FactionTag, q.Price, MoneyCause.Refund, req.NodeId);
                }
                return Refuse(result, PlayerNodePurchaseRefusal.TransferFailed);
            }

            _quotes.Remove(req.PlayerIdentityId);
            result.PriorOwner = prior;
            if (_log != null)
            {
                SpatialNode node;
                _world.Graph.Nodes.TryGetValue(req.NodeId, out node);
                _log("NODE_SOLD " + prior + " node=" + req.NodeId + " to=" + req.FactionTag
                     + " price=" + q.Price + Terms(q) + " identity=" + req.PlayerIdentityId
                     + (node != null ? NodeHoldings.Of(node).Suffix() : ""));
            }
            return result;
        }

        private PlayerNodePurchaseResult Evaluate(PlayerNodePurchaseRequest req)
        {
            long balance;
            return new PlayerNodePurchaseResult
            {
                Quote = QuoteWithinKnowledge(req),
                WalletBalance = _economy != null && req.FactionIdentityId != 0
                                && _economy.TryGetFactionBalance(req.FactionIdentityId, out balance) ? balance : -1,
            };
        }

        /// <summary>The Core quote for a node the buyer knows and has identified
        /// (<see cref="NodePurchaseKnowledge.Gate"/>); otherwise a refusal carrying no seller, no terms and
        /// no price. A node that does not exist reads as not known.</summary>
        private NodePurchaseQuote QuoteWithinKnowledge(PlayerNodePurchaseRequest req)
        {
            SpatialNode node;
            NodeSaleRefusal gate = req.NodeId != null && _world.Graph.Nodes.TryGetValue(req.NodeId, out node)
                ? NodePurchaseKnowledge.Gate(_world, req.FactionTag, req.Knowledge, node)
                : NodeSaleRefusal.NotKnown;
            if (gate != NodeSaleRefusal.None)
                return new NodePurchaseQuote { NodeId = req.NodeId, BuyerTag = req.FactionTag, Refusal = gate };
            return NodePurchasePricing.Quote(_world, req.NodeId, req.Seller, req.FactionTag, req.Buyer);
        }

        private PlayerNodePurchaseResult Refuse(PlayerNodePurchaseResult result, PlayerNodePurchaseRefusal reason)
        {
            result.Refusal = reason;
            NodePurchaseQuote q = result.Quote;
            if (_log != null)
                _log("NODE_SALE_REFUSED " + (q.SellerTag ?? "-") + " node=" + (q.NodeId ?? "-")
                     + " to=" + (q.BuyerTag ?? "-") + " reason=" + reason
                     + (reason == PlayerNodePurchaseRefusal.NotForSale ? " why=" + q.Refusal : "")
                     + " price=" + q.Price + Terms(q));
            return result;
        }

        private static string Terms(NodePurchaseQuote q)
        {
            return " ground=" + q.Ground + " station=" + q.Station + " caps=" + q.Capabilities + " goods=" + q.Goods
                   + " standing=" + q.Standing.ToString("0.00", CultureInfo.InvariantCulture)
                   + " importance=" + q.Importance.ToString("0.00", CultureInfo.InvariantCulture)
                   + " distress=" + q.Distress.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }
}
