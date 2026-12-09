using System.Linq;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The station window's Buy button (FAC-656): the purchase block a foreign node's snapshot carries,
    /// the command that buys at the shown price, and the words shared with the chat quote.
    /// </summary>
    public class NodePurchaseWireTests
    {
        private static WireNodeDetail ForSale()
        {
            return new WireNodeDetail
            {
                Exists = true, Owned = false, Id = "N035", OwnerTag = "STCG",
                PurchaseState = (byte)WirePurchaseState.ForSale, PurchaseSellerTag = "STCG",
                PurchasePrice = 6120000, PurchaseGround = 1000000, PurchaseStation = 4000000,
                PurchaseCapabilities = 500000, PurchaseGoods = 20000,
                PurchaseStanding = 1.2, PurchaseImportance = 1.05, PurchaseDistress = 1.0,
                PurchaseWallet = 2000000, PurchaseRefusal = "",
            };
        }

        private static byte[] Write(WireNodeDetail d)
        {
            byte[] newer = WireFrame.SimulatedNewerFields;
            WireFrame.SimulatedNewerFields = null;
            try { return FactionsWire.WriteNodeDetailSnapshot(d); }
            finally { WireFrame.SimulatedNewerFields = newer; }
        }

        [Fact]
        public void BuyIsCommand22()
        {
            Assert.Equal(22, (int)WireNodeCommand.Buy);
        }

        [Fact]
        public void AForeignNodesPurchaseBlockRoundTrips()
        {
            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(Write(ForSale()), out read));

            Assert.False(read.Owned);
            Assert.Equal((byte)WirePurchaseState.ForSale, read.PurchaseState);
            Assert.Equal("STCG", read.PurchaseSellerTag);
            Assert.Equal(6120000, read.PurchasePrice);
            Assert.Equal(1000000, read.PurchaseGround);
            Assert.Equal(4000000, read.PurchaseStation);
            Assert.Equal(500000, read.PurchaseCapabilities);
            Assert.Equal(20000, read.PurchaseGoods);
            Assert.Equal(1.2, read.PurchaseStanding);
            Assert.Equal(1.05, read.PurchaseImportance);
            Assert.Equal(1.0, read.PurchaseDistress);
            Assert.Equal(2000000, read.PurchaseWallet);
        }

        [Fact]
        public void ARefusalCarriesItsSentence()
        {
            var d = new WireNodeDetail
            {
                Exists = true, Id = "N035", PurchaseState = (byte)WirePurchaseState.Refused,
                PurchaseSellerTag = "FCTM", PurchaseRefusal = "[FCTM] makes no agreements and will not sell N035.",
            };
            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(Write(d), out read));
            Assert.Equal((byte)WirePurchaseState.Refused, read.PurchaseState);
            Assert.Equal("[FCTM] makes no agreements and will not sell N035.", read.PurchaseRefusal);
        }

        /// <summary>An empty purchase block: the state byte, two empty strings, six longs and three
        /// doubles.</summary>
        private const int EmptyBlockBytes = 1 + 1 + 8 * 6 + 8 * 3 + 1;

        [Fact]
        public void AnOlderServerSendsNoBlock_WhichReadsAsNotOffered()
        {
            byte[] plain = Write(new WireNodeDetail { Exists = true, Owned = false, Id = "N035", OwnerTag = "STCG" });
            byte[] older = plain.Take(plain.Length - EmptyBlockBytes).ToArray();

            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(older, out read));
            Assert.Equal("N035", read.Id);
            Assert.Equal("STCG", read.OwnerTag);
            Assert.False(read.Owned);
            Assert.Equal((byte)WirePurchaseState.None, read.PurchaseState);
            Assert.Equal(0, read.PurchasePrice);

        }

        [Fact]
        public void TheConfirmBodyItemisesThePriceAndTheAccount()
        {
            NodePurchaseFacts f = NodePurchaseText.FromDetail(ForSale());
            Assert.Equal("[STCG] will sell N035 for 6,120,000 cr.", NodePurchaseText.Offer(f));
            Assert.Equal("ground 1,000,000 cr, station 4,000,000 cr, capabilities 500,000 cr, goods 20,000 cr;"
                         + " x1.20 standing, x1.05 importance to them, x1.00 their finances",
                         NodePurchaseText.Itemise(f));
            Assert.Equal("[MAGN]'s faction account holds 2,000,000 cr. Deposit at least 4,120,000 cr more to buy it.",
                         NodePurchaseText.AccountLine(f, "MAGN"));

            f.Wallet = -1;
            Assert.Equal("", NodePurchaseText.AccountLine(f, "MAGN"));
            Assert.DoesNotContain("account holds", NodePurchaseText.ConfirmBody(f, "MAGN"));
        }

        [Fact]
        public void ThePriceTargetRoundTripsAndRejectsAnythingElse()
        {
            long price;
            Assert.True(NodePurchaseText.TryParsePriceTarget(NodePurchaseText.PriceTarget(6120000), out price));
            Assert.Equal(6120000, price);
            Assert.False(NodePurchaseText.TryParsePriceTarget("", out price));
            Assert.False(NodePurchaseText.TryParsePriceTarget("confirm", out price));
            Assert.False(NodePurchaseText.TryParsePriceTarget("-5", out price));
            Assert.False(NodePurchaseText.TryParsePriceTarget("6,120,000", out price));
        }

        [Fact]
        public void BuyingIsOpenToAnUnregisteredFactionsLeader_AndToNoMember()
        {
            Assert.Null(ViewerText.BuyNodeBlocked(WireViewerRole.Unregistered, "MAGN", true));
            Assert.Null(ViewerText.BuyNodeBlocked(WireViewerRole.Leader, "MAGN", true));
            Assert.Equal("Only a leader of [MAGN] can buy a node for it.",
                         ViewerText.BuyNodeBlocked(WireViewerRole.Member, "MAGN", false));
            Assert.NotNull(ViewerText.BuyNodeBlocked(WireViewerRole.NoFaction, "", false));
            Assert.NotNull(ViewerText.BuyNodeBlocked(WireViewerRole.NpcFaction, "STCG", true));
        }
    }
}
