using System;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The one formatter every FactionsUI window and GUI-reached server reply draws its words
    /// from (FAC-572): one currency unit, one duration style, kilometres for distance, capability and
    /// role enum names spelled as words, and no raw id as the primary name of a place.</summary>
    public class UiTextTests
    {
        [Theory]
        [InlineData(0L, "0 cr")]
        [InlineData(12000L, "12,000 cr")]
        [InlineData(1000000L, "1,000,000 cr")]
        [InlineData(-500L, "-500 cr")]
        public void Credits_IsOneUnitWithInvariantSeparators(long amount, string expected)
        {
            Assert.Equal(expected, UiText.Credits(amount));
        }

        [Theory]
        [InlineData(0L, "0 s")]
        [InlineData(30L, "30 s")]
        [InlineData(2520L, "42 min")]
        [InlineData(3900L, "1 h 05 min")]
        [InlineData(86400L * 2 + 3600 * 3, "2 d 3 h")]
        [InlineData(86400L, "1 d")]
        [InlineData(-5L, "0 s")]
        public void Duration_HasOneStyle(long seconds, string expected)
        {
            Assert.Equal(expected, UiText.Duration(seconds));
        }

        [Theory]
        [InlineData(10L, "just now")]
        [InlineData(720L, "12 min ago")]
        [InlineData(18000L, "5 h ago")]
        [InlineData(86400L * 3, "3 d ago")]
        public void Ago_IsCoarse(long seconds, string expected)
        {
            Assert.Equal(expected, UiText.Ago(seconds));
        }

        [Theory]
        [InlineData(0L, "now")]
        [InlineData(45L, "in 45 s")]
        [InlineData(720L, "in 12 min")]
        [InlineData(10800L, "in 3 h")]
        public void In_IsCoarse(long seconds, string expected)
        {
            Assert.Equal(expected, UiText.In(seconds));
        }

        [Theory]
        [InlineData(850.0, "850 m")]
        [InlineData(12345.0, "12.3 km")]
        [InlineData(1234000.0, "1,234 km")]
        [InlineData(1e9, "1,000,000 km")]
        public void Distance_StaysInKilometres_NeverMm(double metres, string expected)
        {
            Assert.Equal(expected, UiText.Distance(metres));
            Assert.DoesNotContain("Mm", UiText.Distance(metres), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("RefineryII", "Refinery II")]
        [InlineData("FuelDepot", "Fuel depot")]
        [InlineData("ManufactoryII", "Manufactory II")]
        [InlineData("SensorArray", "Sensor array")]
        [InlineData("refineryii", "Refinery II")]
        [InlineData("OrbitalElevator", "Orbital elevator")]
        public void Capability_IsWordsNotTheEnumName(string enumName, string expected)
        {
            Assert.Equal(expected, UiText.Capability(enumName));
        }

        [Fact]
        public void EveryKnownCapability_HasAPurpose()
        {
            foreach (string name in new[] { "Refinery", "Manufactory", "Shipyard", "FuelDepot", "ManufactoryII",
                                            "RefineryII", "SensorArray", "PrototechForge", "PrototechRefinery",
                                            "Farm", "FoodProcessor", "Habitat" })
                Assert.False(string.IsNullOrEmpty(UiText.CapabilityPurpose(name)), name);
            Assert.Equal("", UiText.CapabilityPurpose("SomethingNew"));
        }

        [Theory]
        [InlineData("AttackRun", "Attack run")]
        [InlineData("Trade", "Trade")]
        [InlineData("Patrol", "Patrol")]
        public void Role_IsWords(string role, string expected)
        {
            Assert.Equal(expected, UiText.Role(role));
        }

        [Theory]
        [InlineData("Comp:SteelPlate", "Steel Plate (component)")]
        [InlineData("Ore:Iron", "Iron (ore)")]
        [InlineData("Ingot:Magnesium", "Magnesium (ingot)")]
        [InlineData("Gas:Hydrogen", "Hydrogen (gas, kL)")]
        [InlineData("Seed:Wheat", "Wheat (seed)")]
        public void Item_NeverShowsTheRawKey(string key, string expected)
        {
            Assert.Equal(expected, UiText.Item(key));
            Assert.DoesNotContain(":", UiText.Item(key), StringComparison.Ordinal);
        }

        [Theory]
        [InlineData("Kessler Yard", "N007", "Kessler Yard")]
        [InlineData("", "N007", "unnamed node")]
        [InlineData(null, "N007", "unnamed node")]
        [InlineData("N007", "N007", "unnamed node")]
        public void Place_NeverMakesTheIdThePrimaryText(string name, string id, string expected)
        {
            Assert.Equal(expected, UiText.Place(name, id));
            Assert.Equal("Node id N007", UiText.PlaceTip(id));
        }

        [Theory]
        [InlineData("Wasp", "AWL_Wasp_Mk2", "Wasp")]
        [InlineData("", "AWL_Wasp_Mk2", "AWL Wasp Mk2")]
        [InlineData("AWL_Wasp_Mk2", "AWL_Wasp_Mk2", "AWL Wasp Mk2")]
        public void Design_PrefersTheLabel(string label, string id, string expected)
        {
            Assert.Equal(expected, UiText.Design(label, id));
        }

        [Theory]
        [InlineData("space", "deep space")]
        [InlineData("deep space", "deep space")]
        [InlineData("Orbit", "orbit")]
        [InlineData("surface", "surface")]
        public void SiteClass_HasOneWordPerClass(string zone, string expected)
        {
            Assert.Equal(expected, UiText.SiteClass(zone));
        }

        [Theory]
        [InlineData("RareOreField", "Rare ore field")]
        [InlineData("OreField", "Ore field")]
        [InlineData("IceField", "Ice field")]
        public void Sentence_SpacesAndLowersAfterTheFirstWord(string id, string expected)
        {
            Assert.Equal(expected, UiText.Sentence(id));
        }

        [Fact]
        public void Ascii_ReplacesDashesTheFontsMayLack()
        {
            Assert.Equal("Occupied - nothing was charged.", UiText.Ascii("Occupied — nothing was charged."));
            Assert.Equal("plain", UiText.Ascii("plain"));
        }

        [Theory]
        [InlineData(0.854, "85%")]
        [InlineData(0.0, "0%")]
        [InlineData(1.2, "120%")]
        public void Percent_IsWhole(double f, string expected)
        {
            Assert.Equal(expected, UiText.Percent(f));
        }
        [Theory]
        [InlineData("'AWL_X' isn't a buildable ship prefab \u2014 try !factions station queue prefabs <role>",
                    "'AWL_X' isn't a buildable ship prefab - try the Shipyard window's New build... list")]
        [InlineData("A target below 1 is a line you do not want: !factions fleet remove L3.",
                    "A target below 1 is a line you do not want: the Fleet window.")]
        [InlineData("[ABC] has no shelf line 'S9'. !factions store lists them.",
                    "[ABC] has no shelf line 'S9'. The Store window lists them.")]
        [InlineData("N007 has no station yet \u2014 !factions station found builds the first one, free.",
                    "N007 has no station yet - Found... in the node window builds the first one, free.")]
        [InlineData("Usage: !factions station queue build <nodeId> <prefabId>",
                    "The window sent an incomplete command; nothing was changed.")]
        [InlineData("That is a station \u2014 use !factions station scan.",
                    "That is a station - use the Scan station button at a Services Terminal.")]
        [InlineData("That's not a ship \u2014 look directly at the hull.", "That's not a ship.")]
        [InlineData("Nothing to change.", "Nothing to change.")]
        public void GuiReply_NamesTheWindowNotTheChatVerb(string chat, string expected)
        {
            string gui = UiText.GuiReply(chat);
            Assert.Equal(expected, gui);
            Assert.DoesNotContain("!factions", gui, StringComparison.Ordinal);
        }

        [Fact]
        public void GuiReply_CutsAKeyValueReadback()
        {
            Assert.Equal("Doctrine line L3 added.",
                UiText.GuiReply("Doctrine line L3 added: L3  rank=0  AWL_Wasp  fits=Raid/Patrol  target=3  at=any  concurrent=1  have=0 (flying 0)"));
        }

        [Fact]
        public void GuiReply_JoinsABillIntoItemNames()
        {
            string gui = UiText.GuiReply("Queued AWL_Wasp at N007. Needs:\n  Comp:SteelPlate x120\n  Ingot:Iron x5000\n");
            Assert.Equal("Queued AWL_Wasp at N007. Needs:\nSteel Plate (component) x 120, Iron (ingot) x 5,000.", gui);
        }

        [Fact]
        public void GuiReply_NamesItemKeysLeftInProse()
        {
            string gui = UiText.GuiReply("Unload these first \u2014 the station cannot take them: Ore:Ice, Comp:SteelPlate");
            Assert.Equal("Unload these first - the station cannot take them: Ice (ore), Steel Plate (component)", gui);
        }
    }
}
