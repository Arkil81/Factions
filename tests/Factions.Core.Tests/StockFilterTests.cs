using FactionsUI.Nodes;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The node window's Stock filter (FAC-657): which rows a typed text keeps, and the note
    /// under the table while it is set.</summary>
    public class StockFilterTests
    {
        [Fact]
        public void ABlankFilterKeepsEveryRow()
        {
            Assert.True(StockFilter.Keeps(null, "Steel Plate", "Component/SteelPlate"));
            Assert.True(StockFilter.Keeps("", "Steel Plate", "Component/SteelPlate"));
            Assert.True(StockFilter.Keeps("   ", "Steel Plate", "Component/SteelPlate"));
            Assert.Null(StockFilter.Note("  ", 3, 3));
        }

        [Fact]
        public void TheNameMatchesAnywhereIgnoringCase_AndOtherNamesDoNot()
        {
            Assert.True(StockFilter.Keeps("plat", "Steel Plate", "Component/SteelPlate"));
            Assert.True(StockFilter.Keeps(" STEEL ", "Steel Plate", "Component/SteelPlate"));
            Assert.False(StockFilter.Keeps("plat", "Iron Ingot", "Ingot/Iron"));
        }

        [Fact]
        public void TheInventoryKeyMatchesToo_SoAKindNarrowsTheList()
        {
            Assert.True(StockFilter.Keeps("ingot", "Iron", "Ingot/Iron"));
            Assert.False(StockFilter.Keeps("ingot", "Iron", "Ore/Iron"));
        }

        [Fact]
        public void TheNoteCountsWhatTheFilterKept_AndSaysWhenItKeptNothing()
        {
            Assert.Equal("4 of 31 items match \"ice\". Click a header to sort.", StockFilter.Note(" ice ", 4, 31));
            Assert.Equal("No item here matches \"zzz\". Clear the filter to see all 31.", StockFilter.Note("zzz", 0, 31));
        }
    }
}
