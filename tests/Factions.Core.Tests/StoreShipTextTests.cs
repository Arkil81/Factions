using System;
using Factions.Wire;
using FactionsUI.Ships;
using Xunit;

namespace Factions.Core.Tests
{
    public class StoreShipTextTests
    {
        private static WireStoreShip Ship()
        {
            return new WireStoreShip
            {
                StoreItemId = 7, PrefabId = "Capture_Outrider_v2", Label = "Outrider", Price = 1234567, Count = 2,
                SellerTag = "ISBT", SellerName = "Interstellar Bulk", Pcu = 12345, Blocks = 1500, GridSize = "Large",
                CargoLiters = 421875, Dps = 312.4, Propulsion = "Ion, Hydrogen",
            };
        }

        [Fact]
        public void ScannedDesign_NamesTheScannerFactionAndDate()
        {
            WireStoreShip s = Ship();
            s.Origin = (byte)WireDesignOrigin.PlayerDesign;
            s.OriginName = "Kestrel";
            s.DesignerFactionTag = "KST";
            s.DesignedUtcTicks = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc).Ticks;
            string origin = StoreShipText.Origin(s);
            Assert.StartsWith("Design: scanned from Kestrel [KST], 2026-11-2", origin, StringComparison.Ordinal);
        }

        [Fact]
        public void EachOrigin_HasItsOwnLine()
        {
            WireStoreShip s = Ship();
            s.Origin = (byte)WireDesignOrigin.BaseGame;
            Assert.Equal("Design: Space Engineers (base game)", StoreShipText.Origin(s));
            s.Origin = (byte)WireDesignOrigin.Mod;
            s.OriginName = "Warfare Ships";
            Assert.Equal("Design: from the mod Warfare Ships", StoreShipText.Origin(s));
            s.Origin = (byte)WireDesignOrigin.Unknown;
            Assert.Equal("Design: origin unknown", StoreShipText.Origin(s));
        }

        [Fact]
        public void Details_CarryEveryNumberABuyerChoosesOn()
        {
            WireStoreShip s = Ship();
            s.Family = "Outrider";
            s.Version = 2;
            string text = StoreShipText.Details(s);
            Assert.Contains("Version 2 of Outrider", text, StringComparison.Ordinal);
            Assert.Contains("Seller: Interstellar Bulk [ISBT]", text, StringComparison.Ordinal);
            Assert.Contains("Price: 1,234,567 cr", text, StringComparison.Ordinal);
            Assert.Contains("For sale: 2", text, StringComparison.Ordinal);
            Assert.Contains("Grid: Large", text, StringComparison.Ordinal);
            Assert.Contains("PCU: 12,345", text, StringComparison.Ordinal);
            Assert.Contains("Blocks: 1,500", text, StringComparison.Ordinal);
            Assert.Contains("Cargo: 422 kL", text, StringComparison.Ordinal);
            Assert.Contains("Propulsion: Ion, Hydrogen", text, StringComparison.Ordinal);
            Assert.Contains("Damage: 312 per second", text, StringComparison.Ordinal);
        }

        [Fact]
        public void Details_SayWhatIsMissingRatherThanShowZero()
        {
            var s = new WireStoreShip { PrefabId = "Eco_Ship_BuddyMiner" };
            string text = StoreShipText.Details(s);
            Assert.StartsWith("Eco_Ship_BuddyMiner", text, StringComparison.Ordinal);
            Assert.Contains("Seller: unknown", text, StringComparison.Ordinal);
            Assert.Contains("Grid: unknown", text, StringComparison.Ordinal);
            Assert.Contains("Cargo: none", text, StringComparison.Ordinal);
            Assert.Contains("Propulsion: none known", text, StringComparison.Ordinal);
            Assert.Contains("Damage: unarmed", text, StringComparison.Ordinal);
        }

        [Theory]
        [InlineData(0L, "none")]
        [InlineData(9999L, "9,999 L")]
        [InlineData(10000L, "10 kL")]
        [InlineData(25000000L, "25 ML")]
        public void Cargo_StepsUpWithSize(long liters, string expected)
        {
            Assert.Equal(expected, StoreShipText.Cargo(liters));
        }

        [Fact]
        public void EveryCategory_HasAName()
        {
            foreach (WireBlockCategory c in Enum.GetValues(typeof(WireBlockCategory)))
                Assert.False(string.IsNullOrEmpty(StoreShipText.CategoryName((byte)c)));
            Assert.Equal("Other", StoreShipText.CategoryName(250));
        }
    }
}
