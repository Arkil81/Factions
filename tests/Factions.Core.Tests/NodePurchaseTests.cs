using System;
using System.Collections.Generic;
using Factions.Core;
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
            t.NodeSaleCooldownHours = 12.0;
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

            seller.NodeSaleCooldownUntilUtc = w.UtcNow.AddHours(1);
            Assert.Equal(NodeSaleRefusal.SellerCooldown, Quote(w, seller).Refusal);
            seller.NodeSaleCooldownUntilUtc = default(DateTime);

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

        private static PlayerNodePurchaseRequest Request(FactionState seller, FactionState buyer)
        {
            return new PlayerNodePurchaseRequest
            {
                FactionTag = "MAGN", Buyer = buyer, FactionIdentityId = FactionId,
                PlayerIdentityId = PlayerId, NodeId = "N002", Seller = seller,
            };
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

            PlayerNodePurchaseResult quoted = svc.Quote(Request(seller, buyer));
            Assert.True(quoted.Quote.ForSale);
            Assert.Empty(bank.Writes);
            long price = quoted.Quote.Price;
            Assert.True(price > 4000000 && price < 20000000, "price=" + price);

            PlayerNodePurchaseResult r = svc.Commit(Request(seller, buyer), null);

            Assert.True(r.Ok, r.Refusal.ToString());
            Assert.Equal("STCG", r.PriorOwner);
            Assert.Equal("MAGN", n.OwnerFactionTag);
            Assert.Equal(1.0, n.HoldStrength, 6);
            Assert.Equal(20000000 - price, bank.Accounts[FactionId]);
            Assert.Equal(20000000 - price, w.GetTreasury("MAGN"));
            Assert.Equal(100000000 + price, w.GetTreasury("STCG"));
            Assert.Equal(w.UtcNow.AddHours(12), seller.NodeSaleCooldownUntilUtc);
            Assert.Contains(log, l => l.StartsWith("NODE_SOLD STCG node=N002 to=MAGN price=" + price + " "));

            // The quote was spent with the purchase.
            Assert.Equal(PlayerNodePurchaseRefusal.NotForSale, svc.Commit(Request(seller, buyer), null).Refusal);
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

            Assert.Equal(PlayerNodePurchaseRefusal.NoQuote, svc.Commit(Request(seller, null), null).Refusal);

            svc.Quote(Request(seller, null));
            w.UtcNow = w.UtcNow.AddMinutes(6);
            Assert.Equal(PlayerNodePurchaseRefusal.NoQuote, svc.Commit(Request(seller, null), null).Refusal);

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
            long first = svc.Quote(Request(seller, null)).Quote.Price;

            n.StationBookValue = 120000000;
            PlayerNodePurchaseResult r = svc.Commit(Request(seller, null), null);
            Assert.Equal(PlayerNodePurchaseRefusal.PriceRose, r.Refusal);
            Assert.Equal(first, r.QuotedPrice);
            Assert.True(r.Quote.Price > first);
            Assert.Empty(bank.Writes);

            Assert.True(svc.Commit(Request(seller, null), () => new FactionState { Tag = "MAGN" }).Ok);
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
            svc.Quote(Request(seller, null));

            PlayerNodePurchaseResult r = svc.Commit(Request(seller, null), () => { registered = true; return null; });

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
            long price = svc.Quote(Request(seller, null)).Quote.Price;
            long balanceAtRegistration = -1;

            PlayerNodePurchaseResult r = svc.Commit(Request(seller, null), () =>
            {
                balanceAtRegistration = bank.Accounts[FactionId];
                return new FactionState { Tag = "MAGN" };
            });

            Assert.True(r.Ok);
            Assert.Equal(900000000 - price, balanceAtRegistration);
            Assert.Equal(0, w.GetTreasury("MAGN"));     // registration adopts the wallet; no second debit here
        }

        [Fact]
        public void TheSaleCooldownSurvivesASaveAndLoad()
        {
            var s = new FactionState { Tag = "STCG", NodeSaleCooldownUntilUtc = new DateTime(2026, 11, 30, 18, 0, 0, DateTimeKind.Utc) };
            BrainDoc doc = FactionStore.ToBrainDoc(s, new SpatialNode[0], FactionStore.DefaultLogCap);
            Assert.Equal(s.NodeSaleCooldownUntilUtc, FactionStore.ApplyBrainDoc(doc, new SpatialGraph()).NodeSaleCooldownUntilUtc);

            BrainDoc never = FactionStore.ToBrainDoc(new FactionState { Tag = "IMPR" }, new SpatialNode[0], FactionStore.DefaultLogCap);
            Assert.Null(never.NodeSaleCooldownUntilUtc);
        }
    }
}
