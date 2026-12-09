using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Why an NPC faction will not sell a node. <see cref="None"/> is for sale.</summary>
    public enum NodeSaleRefusal
    {
        None = 0,
        NoSuchNode,
        /// <summary>Unowned or derelict ground: it is claimed, not bought.</summary>
        Unowned,
        /// <summary>A player faction's node is not for sale.</summary>
        PlayerOwned,
        /// <summary>The buyer already holds it.</summary>
        OwnNode,
        /// <summary>The owner's tag has no state in the roster: there is nobody to pay.</summary>
        NoSeller,
        /// <summary>The owner makes no agreements (<see cref="Diplomacy.IsImplacable"/>).</summary>
        Implacable,
        /// <summary><see cref="Diplomacy.TradeBarred"/> either way, which covers war.</summary>
        TradeBarred,
        LastNode,
        /// <summary>The seller's capital, or its highest-scoring station when it has no capital.</summary>
        HomeNode,
        /// <summary>A siege, presence raid, unanswered conquer offer, recent player aggression, or an
        /// open contested window.</summary>
        UnderAttack,
        /// <summary>The node is not on the buyer's map (<see cref="KnowledgeGate.TryBelief"/>). Set by
        /// <see cref="PlayerNodePurchaseService"/>, which carries the buyer's knowledge; a quote refused
        /// for it names no seller and no price, so it says nothing a missing node would not.</summary>
        NotKnown,
        /// <summary>The node is on the buyer's map but their intel has not identified who holds it
        /// (<see cref="IntelGrade.ShowsIdentity"/>). Refused like <see cref="NotKnown"/>, naming no
        /// seller and no price: a quote would give away the owner of a node known only as a contact.</summary>
        NotIdentified,
    }

    /// <summary>What a buyer must know about a node before it can be priced for them: that it is on
    /// their map, and who holds it. One rule for the chat verb, the station window and the nearest-node
    /// lookup, read the way the map reads it.</summary>
    public static class NodePurchaseKnowledge
    {
        /// <summary><see cref="NodeSaleRefusal.None"/> when the buyer may be quoted
        /// <paramref name="node"/>; otherwise <see cref="NodeSaleRefusal.NotKnown"/> (off their map, or no
        /// such node) or <see cref="NodeSaleRefusal.NotIdentified"/>. Null <paramref name="sources"/> knows
        /// the buyer's own estate and its birthright.</summary>
        public static NodeSaleRefusal Gate(WorldModel world, string buyerTag, IList<FactionKnowledge> sources,
                                           SpatialNode node)
        {
            if (world == null || node == null) return NodeSaleRefusal.NotKnown;
            FactionTuning t = world.Tuning;
            IList<FactionKnowledge> stores = sources ?? NoKnowledge;
            NodeBelief belief;
            if (!KnowledgeGate.TryBelief(world.Graph, buyerTag, stores, node, world.UtcNow,
                                         t.DiscoveryHorizon, t.BirthrightRangeKm, out belief))
                return NodeSaleRefusal.NotKnown;
            KnownNode grade = KnowledgeView.GradeOf(buyerTag, stores, node, world.UtcNow, t.DiscoveryHorizon);
            return IntelGrade.ShowsIdentity(grade.Tier) ? NodeSaleRefusal.None : NodeSaleRefusal.NotIdentified;
        }

        private static readonly FactionKnowledge[] NoKnowledge = new FactionKnowledge[0];
    }

    /// <summary>An itemised price for one node, and whether its owner will sell it.</summary>
    public sealed class NodePurchaseQuote
    {
        public string NodeId;
        public string SellerTag;
        public string BuyerTag;
        public NodeSaleRefusal Refusal;

        /// <summary>Full-hold, full-control item income × <see cref="FactionTuning.NodePurchaseYieldHours"/>.</summary>
        public long Ground;
        /// <summary>Station prefab book value × <see cref="FactionTuning.NodePurchaseStationShare"/>; 0 unfounded.</summary>
        public long Station;
        /// <summary>Per installed level, <see cref="FactionTuning.DevelopCost"/> plus the install BOM at book.</summary>
        public long Capabilities;
        /// <summary>Inventory and collected build components at book × <see cref="FactionTuning.NodePurchaseGoodsShare"/>.</summary>
        public long Goods;

        public double Standing = 1.0;
        public double Importance = 1.0;
        public double Distress = 1.0;

        public long Book { get { return Ground + Station + Capabilities + Goods; } }
        public long Price;
        public bool ForSale { get { return Refusal == NodeSaleRefusal.None; } }
    }

    /// <summary>
    /// What an NPC faction asks for one of its nodes, and whether it sells at all. The single rule the
    /// host's <c>!factions station buy</c> and the offline tools run. See docs/economy-territory.md →
    /// "Buying a node — the peaceful conquest".
    ///
    /// <para><c>price = (ground + station + capabilities + goods) × standing × importance × distress</c>.
    /// The book terms are computed even on a refusal, so a refused quote can still say what the node
    /// is worth.</para>
    /// </summary>
    public static class NodePurchasePricing
    {
        /// <summary>Quotes <paramref name="nodeId"/> to <paramref name="buyerTag"/>.
        /// <paramref name="seller"/> is the roster state for the node's owner (null when it has none);
        /// <paramref name="buyer"/> the buyer's, null for a faction not yet registered, which reads as
        /// neutral standing and embargoes nobody.</summary>
        public static NodePurchaseQuote Quote(WorldModel world, string nodeId, FactionState seller,
            string buyerTag, FactionState buyer)
        {
            if (world == null) throw new ArgumentNullException("world");
            FactionTuning t = world.Tuning;
            var q = new NodePurchaseQuote { NodeId = nodeId, BuyerTag = buyerTag };

            SpatialNode n;
            if (nodeId == null || !world.Graph.Nodes.TryGetValue(nodeId, out n))
            {
                q.Refusal = NodeSaleRefusal.NoSuchNode;
                return q;
            }
            q.SellerTag = n.OwnerFactionTag;

            q.Ground = GroundValue(world, n);
            q.Station = Economy.HasPhysicalStation(n) && n.StationBookValue.HasValue
                ? Share(n.StationBookValue.Value, t.NodePurchaseStationShare) : 0;
            q.Capabilities = CapabilityValue(world, n);
            q.Goods = Share(world.NodeGoodsBookValue(n), t.NodePurchaseGoodsShare);

            q.Refusal = Refusal(world, n, seller, buyerTag, buyer);
            if (seller != null && string.Equals(seller.Tag, n.OwnerFactionTag, StringComparison.Ordinal))
            {
                q.Standing = StandingPremium(seller, buyerTag, t);
                q.Importance = ImportancePremium(world, n, seller.Tag);
                q.Distress = DistressDiscount(world.GetTreasury(seller.Tag), t);
            }
            double price = q.Book * q.Standing * q.Importance * q.Distress;
            q.Price = price >= long.MaxValue ? long.MaxValue : (long)Math.Round(price, MidpointRounding.AwayFromZero);
            return q;
        }

        private static NodeSaleRefusal Refusal(WorldModel world, SpatialNode n, FactionState seller,
            string buyerTag, FactionState buyer)
        {
            FactionTuning t = world.Tuning;
            string owner = n.OwnerFactionTag;
            if (owner == null || NeutralFaction.IsClaimable(owner)) return NodeSaleRefusal.Unowned;
            if (string.Equals(owner, buyerTag, StringComparison.OrdinalIgnoreCase)) return NodeSaleRefusal.OwnNode;
            if (seller == null || !string.Equals(seller.Tag, owner, StringComparison.Ordinal)) return NodeSaleRefusal.NoSeller;
            if (seller.IsPlayerFaction) return NodeSaleRefusal.PlayerOwned;
            if (Diplomacy.IsImplacable(seller)) return NodeSaleRefusal.Implacable;
            if (Diplomacy.TradeBarred(seller, buyer, t)
                || seller.RelationTo(buyerTag) < t.HostileRelationThreshold) return NodeSaleRefusal.TradeBarred;
            if (UnderAttack(world, n)) return NodeSaleRefusal.UnderAttack;

            int owned = 0;
            foreach (SpatialNode o in world.Graph.OwnedBy(owner)) owned++;
            if (owned <= 1) return NodeSaleRefusal.LastNode;
            if (string.Equals(HomeNodeId(world, owner), n.Id, StringComparison.Ordinal)) return NodeSaleRefusal.HomeNode;
            return NodeSaleRefusal.None;
        }

        /// <summary>Whether anything is attacking the node now: no grinding hold down and buying the wreck.</summary>
        public static bool UnderAttack(WorldModel world, SpatialNode n)
        {
            return PlayerSiege.HasStationSiege(n)
                || PlayerSiege.IsPresenceRaid(n)
                || n.PlayerRaidSucceededUtc != default(DateTime)
                || world.IsUnderPlayerAttack(n)
                || n.ContestedUntilUtc > world.UtcNow;
        }

        /// <summary>The node a faction never sells: its capital (<see cref="NodeStages"/>), else its
        /// highest-scoring station, ties to the lower id. Null when it holds no station.</summary>
        public static string HomeNodeId(WorldModel world, string ownerTag)
        {
            SpatialNode best = null;
            double bestScore = 0;
            foreach (SpatialNode o in world.Graph.OwnedBy(ownerTag))
            {
                if (o.StableStationId == 0) continue;
                double s = NodeStages.Score(o);
                if (best == null || s > bestScore || (s == bestScore && string.CompareOrdinal(o.Id, best.Id) < 0))
                {
                    best = o;
                    bestScore = s;
                }
            }
            // The capital is the highest-scoring Hub with the same tie-break, so whenever one exists
            // it is this node.
            return best != null ? best.Id : null;
        }

        /// <summary>The ground term: what the node mints held and uncontested, for
        /// <see cref="FactionTuning.NodePurchaseYieldHours"/>.</summary>
        public static long GroundValue(WorldModel world, SpatialNode n)
        {
            FactionTuning t = world.Tuning;
            if (world.Catalogue == null || t.EconomyIntervalSeconds <= 0) return 0;
            long perQuantum = Economy.NodeItemIncomeAtHold(n, 1.0, 1.0, t, world.Catalogue);
            double quantaPerHour = 3600.0 / t.EconomyIntervalSeconds;
            return Share(perQuantum, quantaPerHour * Math.Max(0.0, t.NodePurchaseYieldHours));
        }

        /// <summary>The capabilities term: what installing every level again would cost.</summary>
        public static long CapabilityValue(WorldModel world, SpatialNode n)
        {
            FactionTuning t = world.Tuning;
            long total = 0;
            foreach (KeyValuePair<NodeCapabilityKind, int> cap in n.Capabilities)
            {
                if (cap.Value <= 0) continue;
                long perLevel = t.DevelopCost;
                Dictionary<string, long> bom;
                if (t.TryGetInstallBom(cap.Key, out bom))
                {
                    foreach (KeyValuePair<string, long> kv in bom)
                        perLevel += world.ItemKeyBookValue(kv.Key, kv.Value);
                }
                else if (world.Catalogue != null)
                {
                    foreach (ItemKind kind in FactionTuning.AllItems)
                    {
                        long need = t.InstallCostFor(cap.Key, kind);
                        if (need > 0) perLevel += ItemCredits.For(kind, need, world.Catalogue.CreditValuePer(kind));
                    }
                }
                total += perLevel * cap.Value;
            }
            return total;
        }

        /// <summary>From <see cref="FactionTuning.NodePurchasePremiumAtHostile"/> at the hostile threshold
        /// to <see cref="FactionTuning.NodePurchasePremiumAtAlly"/> at the ally threshold, read from the
        /// seller's standing toward the buyer -- the shape of <see cref="ForeignMining.FeeRate"/>.</summary>
        public static double StandingPremium(FactionState seller, string buyerTag, FactionTuning t)
        {
            double atHostile = Math.Max(0, t.NodePurchasePremiumAtHostile);
            double atAlly = Math.Max(0, t.NodePurchasePremiumAtAlly);
            double span = t.AllyRelationThreshold - t.HostileRelationThreshold;
            if (span <= 0) return atHostile;
            double k = MathUtil.Clamp01((seller.RelationTo(buyerTag) - t.HostileRelationThreshold) / span);
            return atHostile + (atAlly - atHostile) * k;
        }

        /// <summary>1 + income-share premium × the node's share of the seller's item income, + the
        /// sole-capability premium for each capability the seller has installed nowhere else.</summary>
        public static double ImportancePremium(WorldModel world, SpatialNode n, string sellerTag)
        {
            FactionTuning t = world.Tuning;
            double premium = 1.0;

            if (world.Catalogue != null)
            {
                long mine = 0, all = 0;
                foreach (SpatialNode o in world.Graph.OwnedBy(sellerTag))
                {
                    long inc = Economy.NodeItemIncomeAtHold(o, 1.0, 1.0, t, world.Catalogue);
                    all += inc;
                    if (ReferenceEquals(o, n)) mine = inc;
                }
                if (all > 0) premium += Math.Max(0.0, t.NodePurchaseIncomeSharePremium) * mine / all;
            }

            foreach (KeyValuePair<NodeCapabilityKind, int> cap in n.Capabilities)
            {
                if (cap.Value <= 0) continue;
                bool elsewhere = false;
                foreach (SpatialNode o in world.Graph.OwnedBy(sellerTag))
                {
                    int lvl;
                    if (!ReferenceEquals(o, n) && o.Capabilities.TryGetValue(cap.Key, out lvl) && lvl > 0)
                    {
                        elsewhere = true;
                        break;
                    }
                }
                if (!elsewhere) premium += Math.Max(0.0, t.NodePurchaseSoleCapabilityPremium);
            }
            return premium;
        }

        /// <summary><see cref="FactionTuning.NodePurchaseDistressDiscount"/> at or below the insolvency
        /// floor, 1.0 at or above <see cref="FactionTuning.ReserveTreasury"/>, a straight line between.</summary>
        public static double DistressDiscount(long treasury, FactionTuning t)
        {
            double atFloor = MathUtil.Clamp01(t.NodePurchaseDistressDiscount);
            double span = (double)t.ReserveTreasury - t.InsolvencyFloor;
            if (span <= 0) return treasury >= t.ReserveTreasury ? 1.0 : atFloor;
            double k = MathUtil.Clamp01((treasury - (double)t.InsolvencyFloor) / span);
            return atFloor + (1.0 - atFloor) * k;
        }

        private static long Share(long value, double share)
        {
            if (value <= 0 || share <= 0) return 0;
            double v = value * share;
            return v >= long.MaxValue ? long.MaxValue : (long)Math.Round(v, MidpointRounding.AwayFromZero);
        }
    }
}
