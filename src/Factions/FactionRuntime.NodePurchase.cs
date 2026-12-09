using System;
using System.Collections.Generic;
using Factions.Core;
using Sandbox.Game.World;
using VRage.Game;

namespace Factions
{
    /// <summary>
    /// A player faction buying a node from the NPC faction that holds it, and the operator giving one
    /// away. Design: docs/economy-territory.md → "Buying a node — the peaceful conquest". The price,
    /// the refusals, the knowledge gate and the charge are Core's (<see cref="PlayerNodePurchaseService"/>);
    /// this half supplies the buyer's map and moves the SE station with the model owner.
    /// </summary>
    public sealed partial class FactionRuntime
    {
        private PlayerNodePurchaseService _nodePurchase;

        private PlayerNodePurchaseService NodePurchase
        {
            get
            {
                if (_nodePurchase == null && _world != null)
                    _nodePurchase = new PlayerNodePurchaseService(_world, _economy, msg => _log.Write("t" + _simTick + " " + msg));
                return _nodePurchase;
            }
        }

        /// <summary>The node held by some other faction nearest <paramref name="posKm"/> that is on the
        /// buyer's map with its owner identified, however far, or null. Unowned and derelict ground is
        /// skipped: it is claimed, not bought. A node failing <see cref="NodePurchaseKnowledge.Gate"/> is
        /// skipped rather than refused, so the answer says nothing about it.</summary>
        public SpatialNode NearestNodeForSale(Vec3 posKm, string buyerTag, IList<FactionKnowledge> knowledge)
        {
            if (_world == null) return null;
            SpatialNode best = null;
            double bestKm = double.MaxValue;
            foreach (SpatialNode n in _world.Graph.Nodes.Values)
            {
                if (n.OwnerFactionTag == null || NeutralFaction.IsClaimable(n.OwnerFactionTag)
                    || string.Equals(n.OwnerFactionTag, buyerTag, StringComparison.OrdinalIgnoreCase)) continue;
                double km = n.Position.DistanceTo(posKm);
                if (km >= bestKm) continue;
                if (NodePurchaseKnowledge.Gate(_world, buyerTag, knowledge, n) != NodeSaleRefusal.None) continue;
                best = n;
                bestKm = km;
            }
            return best;
        }

        /// <summary>The stores a player sees the world through: their own detections and their
        /// faction's, the union the map draws.</summary>
        internal List<FactionKnowledge> KnowledgeForPlayer(long playerIdentityId)
        {
            var sources = new List<FactionKnowledge>(2);
            FactionsPlugin plugin = FactionsPlugin.Instance;
            ViewerKnowledge.BuildSources(this, plugin != null ? plugin.PlayerScanner : null, playerIdentityId, sources);
            return sources;
        }

        private PlayerNodePurchaseRequest PurchaseRequest(FactionState buyer, string buyerTag, long playerIdentityId,
                                                          long factionIdentityId, string nodeId,
                                                          IList<FactionKnowledge> knowledge)
        {
            SpatialNode node;
            string owner = nodeId != null && _world.Graph.Nodes.TryGetValue(nodeId, out node) ? node.OwnerFactionTag : null;
            return new PlayerNodePurchaseRequest
            {
                FactionTag = buyerTag,
                Buyer = buyer,
                FactionIdentityId = factionIdentityId,
                PlayerIdentityId = playerIdentityId,
                NodeId = nodeId,
                Seller = owner != null ? FindFaction(owner) : null,
                Knowledge = knowledge,
            };
        }

        /// <summary>The price of <paramref name="nodeId"/> to the player's faction, remembered for the
        /// player when it is for sale. Charges nothing.</summary>
        public PlayerNodePurchaseResult QuoteNodeForPlayer(FactionState buyer, string buyerTag, long playerIdentityId,
                                                           long factionIdentityId, string nodeId,
                                                           IList<FactionKnowledge> knowledge)
        {
            if (NodePurchase == null) return null;
            return NodePurchase.Quote(PurchaseRequest(buyer, buyerTag, playerIdentityId, factionIdentityId, nodeId, knowledge));
        }

        /// <summary>The price and verdict a station window shows, remembered for nobody.</summary>
        public PlayerNodePurchaseResult PreviewNodeForPlayer(FactionState buyer, string buyerTag, long playerIdentityId,
                                                             long factionIdentityId, string nodeId,
                                                             IList<FactionKnowledge> knowledge)
        {
            if (NodePurchase == null) return null;
            return NodePurchase.Preview(PurchaseRequest(buyer, buyerTag, playerIdentityId, factionIdentityId, nodeId, knowledge));
        }

        /// <summary>Buys <paramref name="nodeId"/> against the player's standing quote, or, when
        /// <paramref name="shownPrice"/> is given, at no more than the price their window showed. On
        /// success the station is renamed into the buyer's identity, the seller's evacuating hulls are
        /// logged, and the change of hands is written out.</summary>
        public PlayerNodePurchaseResult BuyNodeForPlayer(FactionState buyer, string buyerTag, long playerIdentityId,
                                                         long factionIdentityId, string nodeId,
                                                         IList<FactionKnowledge> knowledge, long? shownPrice)
        {
            if (NodePurchase == null) return null;
            PlayerNodePurchaseRequest req = PurchaseRequest(buyer, buyerTag, playerIdentityId, factionIdentityId, nodeId, knowledge);
            Func<FactionState> register = () => EnsurePlayerFactionRegistered(buyerTag, factionIdentityId);
            PlayerNodePurchaseResult result = shownPrice.HasValue
                ? NodePurchase.CommitAtShownPrice(req, register, shownPrice.Value)
                : NodePurchase.Commit(req, register);
            if (result == null || !result.Ok) return result;

            FactionState owner = FindFaction(buyerTag);
            if (owner != null) RenameStationForNewOwner(nodeId, owner, "STATION_SOLD");
            LogShipEvacuations();
            Flush();
            return result;
        }

        /// <summary>The roster state for <paramref name="tag"/>, registering an SE player faction that
        /// is not on the roster yet. Null for an unknown tag or an SE NPC faction the roster lacks.
        /// A roster faction the simulation runs comes back as it is; a caller acting for a player
        /// checks <see cref="FactionState.IsPlayerFaction"/>.</summary>
        internal FactionState FindOrRegisterPlayerFaction(string tag)
        {
            FactionState existing = FindFaction(tag);
            if (existing != null) return existing;
            if (string.IsNullOrEmpty(tag) || MySession.Static == null || MySession.Static.Factions == null) return null;
            MyFaction se = MySession.Static.Factions.TryGetFactionByTag(tag);
            if (se == null || se.FactionType != MyFactionTypes.PlayerMade) return null;
            return EnsurePlayerFactionRegistered(se.Tag, se.FactionId);
        }
    }
}
