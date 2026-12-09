using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// A player faction buying a node from the NPC faction that holds it (FAC-566;
    /// docs/economy-territory.md → "Buying a node — the peaceful conquest"). Pinned: each price term
    /// reads what the design says it reads, each refusal fires on its own condition, and the purchase
    /// runs quote → charge → transfer with nothing moving on any refusal.
    /// </summary>
    public class NodePurchaseTests
    {
        private const long PlayerId = 144L;
        private const long FactionId = 288L;

        private sealed class FakeBank : IEconomyGateway
        {
            public readonly Dictionary<long, long> Accounts = new Dictionary<long, long>();
            public readonly List<string> Writes = new List<string>();

            public bool ChangeFactionBalance(long identityId, long amount)
            {
                Writes.Add(identityId + ":" + amount);
                long balance;
                if (amount == 0 || !Accounts.TryGetValue(identityId, out balance)) return false;
                if (balance + amount < 0) return false;
                Accounts[identityId] = balance + amount;
                return true;
            }

            public bool TryGetFactionBalance(long identityId, out long balance)
            {
                return Accounts.TryGetValue(identityId, out balance);
            }
        }

        private static WorldModel World()
        {
            WorldModel w = TestSupport.World();
            FactionTuning t = w.Tuning;
            t.NodePurchaseStationShare = 0.05;
            t.NodePurchaseGoodsShare = 0.05;
            t.NodePurchaseYieldHours = 24.0;
            t.NodePurchasePremiumAtHostile = 2.0;
            t.NodePurchasePremiumAtAlly = 1.0;
            t.NodePurchaseIncomeSharePremium = 2.0;
            t.NodePurchaseSoleCapabilityPremium = 0.25;
            t.NodePurchaseDistressDiscount = 0.5;
            t.NodePurchaseQuoteMinutes = 5.0;
            t.HostileRelationThreshold = -0.3;
            t.AllyRelationThreshold = 0.4;
            t.InsolvencyFloor = -50000;
            t.ReserveTreasury = 50000000;
            return w;
        }

        private static SpatialNode Node(WorldModel w, string id, string owner, double x, double rv = 0.5)
        {
            SpatialNode n = w.Graph.Add(new Vec3(x, 0, 0), rv, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 1.0;
            n.Richness = rv;
            return n;
        }

        /// <summary>STCG holds a founded capital (N001, the higher-scoring station) and a founded
        /// N002 for sale, worth 80M of prefab, with a treasury well above its reserve.</summary>
        private static WorldModel Estate(out FactionState seller, out SpatialNode forSale)
        {
            WorldModel w = World();
            SpatialNode capital = Node(w, "N001", "STCG", 0);
            capital.StableStationId = 11;
            capital.Capabilities[NodeCapabilityKind.Refinery] = 3;
            forSale = Node(w, "N002", "STCG", 100);
            forSale.StableStationId = 12;
            forSale.StationBookValue = 80000000;
            seller = new FactionState { Tag = "STCG", PersonalityId = "settler" };
            w.SetTreasury("STCG", 100000000);
            return w;
        }

        private static NodePurchaseQuote Quote(WorldModel w, FactionState seller, string node = "N002", FactionState buyer = null)
        {
            return NodePurchasePricing.Quote(w, node, seller, "MAGN", buyer);
        }

        // ---- the terms ------------------------------------------------------------------------

        [Fact]
        public void TheStationTermIsTheShareOfThePrefabsBookValue_AndUnfoundedGroundHasNone()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);

            Assert.Equal(4000000, Quote(w, seller).Station);

            n.StableStationId = 0;
            Assert.Equal(0, Quote(w, seller).Station);
        }

        [Fact]
        public void TheGoodsTermIsTheShareOfInventoryAndCollectedBuildComponentsAtBook()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            n.Inventory["Comp:SteelPlate"] = 10000;
            var build = new BuildQueueEntry { Id = "B:001" };
            build.Collected["Comp:Motor"] = 500;
            n.BuildQueue.Add(build);

            long book = w.ItemKeyBookValue("Comp:SteelPlate", 10000) + w.ItemKeyBookValue("Comp:Motor", 500);
            Assert.True(book > 0);
            Assert.Equal((long)Math.Round(book * 0.05, MidpointRounding.AwayFromZero), Quote(w, seller).Goods);
        }

        [Fact]
        public void TheGroundTermGrowsWithWhatTheGroundIsWorth_AndIgnoresTheSellersHold()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            n.Deposit = new NodeDeposit();                              // only ore ground free-mints
            n.Deposit.Entries.Add(new DepositEntry("Iron", 6000, 6000));
            n.Deposit.PointsExamined = 200000;
            n.ResourceValue = 0.2; n.Richness = 0.2;
            long poor = Quote(w, seller).Ground;
            n.ResourceValue = 0.8; n.Richness = 0.8;
            long rich = Quote(w, seller).Ground;

            Assert.True(poor > 0, "ground=" + poor);
            Assert.True(rich > poor, "rich=" + rich + " poor=" + poor);

            n.HoldStrength = 0.2;
            Assert.Equal(rich, Quote(w, seller).Ground);
        }

        [Fact]
        public void TheCapabilitiesTermChargesEachInstalledLevel()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            Assert.Equal(0, Quote(w, seller).Capabilities);

            n.Capabilities[NodeCapabilityKind.Refinery] = 1;
            long one = Quote(w, seller).Capabilities;
            n.Capabilities[NodeCapabilityKind.Refinery] = 2;
            long two = Quote(w, seller).Capabilities;

            Assert.True(one >= w.Tuning.DevelopCost && one > 0);
            Assert.Equal(2 * one, two);
        }

        // ---- the multipliers ------------------------------------------------------------------

        [Fact]
        public void StandingRunsFromThePremiumAtHostileToOneAtAlly()
        {
            FactionTuning t = World().Tuning;
            var seller = new FactionState { Tag = "STCG" };

            seller.Relations["MAGN"] = -0.3;
            Assert.Equal(2.0, NodePurchasePricing.StandingPremium(seller, "MAGN", t), 6);
            seller.Relations["MAGN"] = 0.05;
            Assert.Equal(1.5, NodePurchasePricing.StandingPremium(seller, "MAGN", t), 6);
            seller.Relations["MAGN"] = 0.9;
            Assert.Equal(1.0, NodePurchasePricing.StandingPremium(seller, "MAGN", t), 6);
        }

        [Fact]
        public void DistressDiscountsADyingSeller()
        {
            FactionTuning t = World().Tuning;
            Assert.Equal(0.5, NodePurchasePricing.DistressDiscount(-50000, t), 6);
            Assert.Equal(0.5, NodePurchasePricing.DistressDiscount(-900000, t), 6);
            Assert.Equal(1.0, NodePurchasePricing.DistressDiscount(50000000, t), 6);
            Assert.Equal(0.75, NodePurchasePricing.DistressDiscount((50000000 - 50000) / 2, t), 3);
        }

        [Fact]
        public void ASoleCapabilityRaisesTheImportancePremium_ADuplicatedOneDoesNot()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            n.ResourceValue = 0; n.Richness = 0;                       // no income share in the way
            w.Graph.Nodes["N001"].ResourceValue = 0; w.Graph.Nodes["N001"].Richness = 0;

            n.Capabilities[NodeCapabilityKind.Refinery] = 1;            // the capital has one too
            Assert.Equal(1.0, NodePurchasePricing.ImportancePremium(w, n, "STCG"), 6);
            n.Capabilities[NodeCapabilityKind.Shipyard] = 1;            // nowhere else
            Assert.Equal(1.25, NodePurchasePricing.ImportancePremium(w, n, "STCG"), 6);
        }

        [Fact]
        public void ThePriceIsTheBookTimesTheThreeMultipliers()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            seller.Relations["MAGN"] = 0.05;
            NodePurchaseQuote q = Quote(w, seller);

            Assert.True(q.ForSale, q.Refusal.ToString());
            Assert.Equal((long)Math.Round(q.Book * q.Standing * q.Importance * q.Distress, MidpointRounding.AwayFromZero), q.Price);
            Assert.Equal(1.5, q.Standing, 6);
        }

        // ---- refusals -------------------------------------------------------------------------

        [Fact]
        public void EachRefusalFiresOnItsOwnCondition()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            Assert.Equal(NodeSaleRefusal.None, Quote(w, seller).Refusal);

            Assert.Equal(NodeSaleRefusal.NoSuchNode, Quote(w, seller, "N999").Refusal);
            Assert.Equal(NodeSaleRefusal.HomeNode, Quote(w, seller, "N001").Refusal);
            Assert.Equal(NodeSaleRefusal.NoSeller, Quote(w, null).Refusal);

            n.OwnerFactionTag = NeutralFaction.Tag;
            Assert.Equal(NodeSaleRefusal.Unowned, Quote(w, seller).Refusal);
            n.OwnerFactionTag = "MAGN";
            Assert.Equal(NodeSaleRefusal.OwnNode, Quote(w, seller).Refusal);
            n.OwnerFactionTag = "STCG";

            seller.IsPlayerFaction = true;
            Assert.Equal(NodeSaleRefusal.PlayerOwned, Quote(w, seller).Refusal);
            seller.IsPlayerFaction = false;

            seller.PersonalityId = "factorum";
            Assert.Equal(NodeSaleRefusal.Implacable, Quote(w, seller).Refusal);
            seller.PersonalityId = "settler";

            seller.Relations["MAGN"] = -0.5;
            Assert.Equal(NodeSaleRefusal.TradeBarred, Quote(w, seller).Refusal);
            seller.Relations["MAGN"] = 0;
            var buyer = new FactionState { Tag = "MAGN", IsPlayerFaction = true };
            buyer.Embargoes.Add("STCG");
            Assert.Equal(NodeSaleRefusal.TradeBarred, Quote(w, seller, "N002", buyer).Refusal);

            n.ContestedUntilUtc = w.UtcNow.AddMinutes(5);
            Assert.Equal(NodeSaleRefusal.UnderAttack, Quote(w, seller).Refusal);
            n.ContestedUntilUtc = default(DateTime);
            n.PlayerRaidSucceededUtc = w.UtcNow;
            Assert.Equal(NodeSaleRefusal.UnderAttack, Quote(w, seller).Refusal);
            n.PlayerRaidSucceededUtc = default(DateTime);

            w.Graph.Nodes["N001"].OwnerFactionTag = "IMPR";
            Assert.Equal(NodeSaleRefusal.LastNode, Quote(w, seller).Refusal);
        }

        [Fact]
        public void WithoutACapitalTheHighestScoringStationIsHome()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            w.Graph.Nodes["N001"].Capabilities.Clear();                 // tie on score 0: lower id
            Assert.Equal("N001", NodePurchasePricing.HomeNodeId(w, "STCG"));
            n.Capabilities[NodeCapabilityKind.Refinery] = 1;
            Assert.Equal("N002", NodePurchasePricing.HomeNodeId(w, "STCG"));
        }

        // ---- the purchase ---------------------------------------------------------------------

        /// <summary>A request from a player who has seen <paramref name="node"/> (N002 by default) and
        /// nothing else; <paramref name="seen"/> null replaces that with an empty store.</summary>
        private static PlayerNodePurchaseRequest Request(FactionState seller, FactionState buyer,
                                                         string node = "N002", FactionKnowledge seen = null,
                                                         WorldModel w = null)
        {
            return new PlayerNodePurchaseRequest
            {
                FactionTag = "MAGN", Buyer = buyer, FactionIdentityId = FactionId,
                PlayerIdentityId = PlayerId, NodeId = node, Seller = seller,
                Knowledge = new[] { seen ?? (w != null ? Seen(w, node) : new FactionKnowledge()) },
            };
        }

        private static FactionKnowledge Seen(WorldModel w, params string[] nodes)
        {
            var k = new FactionKnowledge();
            foreach (string id in nodes)
            {
                SpatialNode n;
                if (w.Graph.Nodes.TryGetValue(id, out n)) k.Touch(n, w.UtcNow);
            }
            return k;
        }

        [Fact]
        public void ConfirmingAQuoteChargesTheAccountMovesTheLedgersAndTransfersTheNode()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            n.HoldStrength = 0.4;
            var buyer = new FactionState { Tag = "MAGN", FactionId = FactionId, IsPlayerFaction = true };
            w.SetTreasury("MAGN", 20000000);
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 20000000;
            var log = new List<string>();
            var svc = new PlayerNodePurchaseService(w, bank, log.Add);

            PlayerNodePurchaseResult quoted = svc.Quote(Request(seller, buyer, w: w));
            Assert.True(quoted.Quote.ForSale);
            Assert.Empty(bank.Writes);
            long price = quoted.Quote.Price;
            Assert.True(price > 4000000 && price < 20000000, "price=" + price);

            PlayerNodePurchaseResult r = svc.Commit(Request(seller, buyer, w: w), null);

            Assert.True(r.Ok, r.Refusal.ToString());
            Assert.Equal("STCG", r.PriorOwner);
            Assert.Equal("MAGN", n.OwnerFactionTag);
            Assert.Equal(1.0, n.HoldStrength, 6);
            Assert.Equal(20000000 - price, bank.Accounts[FactionId]);
            Assert.Equal(20000000 - price, w.GetTreasury("MAGN"));
            Assert.Equal(100000000 + price, w.GetTreasury("STCG"));
            Assert.Contains(log, l => l.StartsWith("NODE_SOLD STCG node=N002 to=MAGN price=" + price + " "));

            // The quote was spent with the purchase.
            Assert.Equal(PlayerNodePurchaseRefusal.NotForSale, svc.Commit(Request(seller, buyer, w: w), null).Refusal);
        }

        [Fact]
        public void AConfirmWithoutAQuoteOrForAnotherNodeOrTooLateChargesNothing()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 900000000;
            var svc = new PlayerNodePurchaseService(w, bank, null);

            Assert.Equal(PlayerNodePurchaseRefusal.NoQuote, svc.Commit(Request(seller, null, w: w), null).Refusal);

            svc.Quote(Request(seller, null, w: w));
            w.UtcNow = w.UtcNow.AddMinutes(6);
            Assert.Equal(PlayerNodePurchaseRefusal.NoQuote, svc.Commit(Request(seller, null, w: w), null).Refusal);

            Assert.Empty(bank.Writes);
            Assert.Equal("STCG", n.OwnerFactionTag);
        }

        [Fact]
        public void ARisenPriceIsRefusedWithTheNewQuote_WhichASecondConfirmBuys()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 900000000;
            var svc = new PlayerNodePurchaseService(w, bank, null);
            long first = svc.Quote(Request(seller, null, w: w)).Quote.Price;

            n.StationBookValue = 120000000;
            PlayerNodePurchaseResult r = svc.Commit(Request(seller, null, w: w), null);
            Assert.Equal(PlayerNodePurchaseRefusal.PriceRose, r.Refusal);
            Assert.Equal(first, r.QuotedPrice);
            Assert.True(r.Quote.Price > first);
            Assert.Empty(bank.Writes);

            Assert.True(svc.Commit(Request(seller, null, w: w), () => new FactionState { Tag = "MAGN" }).Ok);
        }

        [Fact]
        public void AShortAccountIsRefusedAndNothingMoves()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 1000;
            bool registered = false;
            var svc = new PlayerNodePurchaseService(w, bank, null);
            svc.Quote(Request(seller, null, w: w));

            PlayerNodePurchaseResult r = svc.Commit(Request(seller, null, w: w), () => { registered = true; return null; });

            Assert.Equal(PlayerNodePurchaseRefusal.ChargeRefused, r.Refusal);
            Assert.True(r.Shortfall > 0);
            Assert.False(registered);
            Assert.Equal(1000, bank.Accounts[FactionId]);
            Assert.Equal("STCG", n.OwnerFactionTag);
            Assert.Equal(100000000, w.GetTreasury("STCG"));
        }

        [Fact]
        public void AnUnregisteredBuyerIsRegisteredOnlyAfterTheCharge()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 900000000;
            var svc = new PlayerNodePurchaseService(w, bank, null);
            long price = svc.Quote(Request(seller, null, w: w)).Quote.Price;
            long balanceAtRegistration = -1;

            PlayerNodePurchaseResult r = svc.Commit(Request(seller, null, w: w), () =>
            {
                balanceAtRegistration = bank.Accounts[FactionId];
                return new FactionState { Tag = "MAGN" };
            });

            Assert.True(r.Ok);
            Assert.Equal(900000000 - price, balanceAtRegistration);
            Assert.Equal(0, w.GetTreasury("MAGN"));     // registration adopts the wallet; no second debit here
        }

        [Fact]
        public void ASellerSellsASecondNodeStraightAfterTheFirst()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            SpatialNode third = Node(w, "N003", "STCG", 200);
            third.StableStationId = 13;
            third.StationBookValue = 70000000;
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 900000000;
            var svc = new PlayerNodePurchaseService(w, bank, null);
            FactionKnowledge seen = Seen(w, "N002", "N003");

            svc.Quote(Request(seller, null, "N002", seen));
            Assert.True(svc.Commit(Request(seller, null, "N002", seen), () => new FactionState { Tag = "MAGN" }).Ok);

            var buyer = new FactionState { Tag = "MAGN", FactionId = FactionId, IsPlayerFaction = true };
            PlayerNodePurchaseResult second = svc.Quote(Request(seller, buyer, "N003", seen));
            Assert.True(second.Quote.ForSale, second.Quote.Refusal.ToString());
            Assert.True(svc.Commit(Request(seller, buyer, "N003", seen), null).Ok);
            Assert.Equal("MAGN", third.OwnerFactionTag);
        }

        [Fact]
        public void TheFactorumNeverSells()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            foreach (SpatialNode o in w.Graph.Nodes.Values) o.OwnerFactionTag = "FCTM";
            var fctm = new FactionState { Tag = "FCTM", PersonalityId = "factorum" };
            fctm.Relations["MAGN"] = 1.0;                                // not merely hostile
            w.SetTreasury("FCTM", 100000000);

            Assert.Equal(NodeSaleRefusal.Implacable, Quote(w, fctm).Refusal);
        }

        // ---- the knowledge gate -----------------------------------------------------------------

        [Fact]
        public void ANodeOffTheBuyersMapIsRefusedAsUnknown_WithNoSellerOrPrice()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 900000000;
            var log = new List<string>();
            var svc = new PlayerNodePurchaseService(w, bank, log.Add);

            PlayerNodePurchaseResult q = svc.Quote(Request(seller, null, "N002", new FactionKnowledge()));
            Assert.Equal(PlayerNodePurchaseRefusal.NotForSale, q.Refusal);
            Assert.Equal(NodeSaleRefusal.NotKnown, q.Quote.Refusal);
            Assert.Null(q.Quote.SellerTag);
            Assert.Equal(0, q.Quote.Price);
            Assert.Equal(0, q.Quote.Book);

            // A node that does not exist reads exactly the same.
            PlayerNodePurchaseResult missing = svc.Quote(Request(seller, null, "N999", new FactionKnowledge()));
            Assert.Equal(NodeSaleRefusal.NotKnown, missing.Quote.Refusal);

            // A confirm is gated too, even against a quote taken while the node was known.
            svc.Quote(Request(seller, null, w: w));
            PlayerNodePurchaseResult r = svc.Commit(Request(seller, null, "N002", new FactionKnowledge()), null);
            Assert.Equal(PlayerNodePurchaseRefusal.NotForSale, r.Refusal);
            Assert.Equal(NodeSaleRefusal.NotKnown, r.Quote.Refusal);
            Assert.Empty(bank.Writes);
            Assert.Equal("STCG", n.OwnerFactionTag);
            Assert.Contains(log, l => l.StartsWith("NODE_SALE_REFUSED - node=N002 to=MAGN reason=NotForSale why=NotKnown price=0 "));
        }

        [Fact]
        public void AMemoryPastTheDiscoveryHorizonIsNotKnown()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            w.Tuning.DiscoveryHorizon = TimeSpan.FromDays(30);
            var svc = new PlayerNodePurchaseService(w, new FakeBank(), null);
            FactionKnowledge seen = Seen(w, "N002");

            Assert.True(svc.Quote(Request(seller, null, "N002", seen)).Quote.ForSale);
            w.UtcNow = w.UtcNow.AddDays(31);
            Assert.Equal(NodeSaleRefusal.NotKnown, svc.Quote(Request(seller, null, "N002", seen)).Quote.Refusal);
        }

        [Fact]
        public void ANodeKnownOnlyAsAContactIsRefusedAsUnidentified_WithNoSellerOrPrice()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 900000000;
            var svc = new PlayerNodePurchaseService(w, bank, null);
            var contact = new FactionKnowledge();
            contact.Touch(n, w.UtcNow, IntelTier.Contact, NodeStage.None, TimeSpan.Zero);

            PlayerNodePurchaseResult q = svc.Quote(Request(seller, null, "N002", contact));
            Assert.Equal(NodeSaleRefusal.NotIdentified, q.Quote.Refusal);
            Assert.Null(q.Quote.SellerTag);
            Assert.Equal(0, q.Quote.Price);
            Assert.Equal(0, q.Quote.Book);

            // Identified, the same node is for sale.
            var identified = new FactionKnowledge();
            identified.Touch(n, w.UtcNow, IntelTier.Identity, NodeStage.None, TimeSpan.Zero);
            Assert.True(svc.Quote(Request(seller, null, "N002", identified)).Quote.ForSale);

            // And the confirm is gated the same way, against that standing quote.
            PlayerNodePurchaseResult r = svc.Commit(Request(seller, null, "N002", contact), null);
            Assert.Equal(NodeSaleRefusal.NotIdentified, r.Quote.Refusal);
            Assert.Empty(bank.Writes);
        }

        [Fact]
        public void TheGateAnswersBeforeOwnership_SoAContactSaysNothingAboutWhoHoldsIt()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            var contact = new FactionKnowledge();
            contact.Touch(n, w.UtcNow, IntelTier.Contact, NodeStage.None, TimeSpan.Zero);

            Assert.Equal(NodeSaleRefusal.NotIdentified, NodePurchaseKnowledge.Gate(w, "MAGN", new[] { contact }, n));
            n.OwnerFactionTag = NeutralFaction.Tag;
            Assert.Equal(NodeSaleRefusal.NotIdentified, NodePurchaseKnowledge.Gate(w, "MAGN", new[] { contact }, n));
            n.OwnerFactionTag = "MAGN";                                  // the buyer's own estate is Full
            Assert.Equal(NodeSaleRefusal.None, NodePurchaseKnowledge.Gate(w, "MAGN", new[] { contact }, n));
            Assert.Equal(NodeSaleRefusal.NotKnown, NodePurchaseKnowledge.Gate(w, "MAGN", null, w.Graph.Nodes["N001"]));
        }

        // ---- the window's confirm ---------------------------------------------------------------

        [Fact]
        public void AWindowConfirmBuysAtOrBelowTheShownPrice_AndRefusesAboveIt()
        {
            FactionState seller;
            SpatialNode n;
            WorldModel w = Estate(out seller, out n);
            var bank = new FakeBank();
            bank.Accounts[FactionId] = 900000000;
            var svc = new PlayerNodePurchaseService(w, bank, null);

            PlayerNodePurchaseResult shown = svc.Preview(Request(seller, null, w: w));
            Assert.True(shown.Quote.ForSale);
            long price = shown.Quote.Price;

            // A preview stands for nobody: the chat confirm still needs its own quote.
            Assert.Equal(PlayerNodePurchaseRefusal.NoQuote, svc.Commit(Request(seller, null, w: w), null).Refusal);

            PlayerNodePurchaseResult rose = svc.CommitAtShownPrice(Request(seller, null, w: w), null, price - 1);
            Assert.Equal(PlayerNodePurchaseRefusal.PriceRose, rose.Refusal);
            Assert.Equal(price - 1, rose.QuotedPrice);
            Assert.Empty(bank.Writes);

            PlayerNodePurchaseResult bought = svc.CommitAtShownPrice(
                Request(seller, null, w: w), () => new FactionState { Tag = "MAGN" }, price);
            Assert.True(bought.Ok, bought.Refusal.ToString());
            Assert.Equal(900000000 - price, bank.Accounts[FactionId]);
            Assert.Equal("MAGN", n.OwnerFactionTag);
        }

        [Fact]
        public void ABrainStillCarryingTheRetiredSaleCooldownLoads()
        {
            BrainDoc doc = JsonConvert.DeserializeObject<BrainDoc>(
                "{\"Tag\":\"STCG\",\"NodeSaleCooldownUntilUtc\":\"2026-11-30T18:00:00Z\"}");
            Assert.Equal("STCG", FactionStore.ApplyBrainDoc(doc, new SpatialGraph()).Tag);
        }
    }
}
