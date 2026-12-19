using System;
using System.Collections.Generic;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The upgrade under way at a station, as the client is told it: appended to the node detail
    /// message and to each Assets node record, so peers either side of the change read the other's
    /// message as "nothing installing" — no protocol move.
    /// </summary>
    public class PlayerInstallWireTests
    {
        private static readonly long Until = new DateTime(2026, 12, 16, 12, 30, 0, DateTimeKind.Utc).Ticks;

        private static WireNodeDetail Detail()
        {
            return new WireNodeDetail
            {
                Exists = true, Id = "N010", Owned = true, HasStation = true, OwnedNodes = 3,
                Develop = new[]
                {
                    new WireNodeCapabilityOption
                    {
                        Cap = "Refinery", Level = 2, MaxLevel = 15,
                        Block = (byte)WireDevelopBlock.Installing, BlockKey = "Refinery",
                    },
                },
                InstallCap = "Refinery", InstallLevel = 3, InstallUntilUtcTicks = Until,
            };
        }

        [Fact]
        public void NodeDetail_InstallFields_RoundTrip()
        {
            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(FactionsWire.WriteNodeDetailSnapshot(Detail()), out read));

            Assert.Equal("Refinery", read.InstallCap);
            Assert.Equal(3, read.InstallLevel);
            Assert.Equal(Until, read.InstallUntilUtcTicks);
            Assert.Equal(3, read.OwnedNodes);
            Assert.Equal((byte)WireDevelopBlock.Installing, read.Develop[0].Block);
        }

        [Fact]
        public void NodeDetail_FromAServerWithoutTheFields_ReadsNothingInstalling()
        {
            byte[] full = FactionsWire.WriteNodeDetailSnapshot(Detail());
            int appended = 1 + "Refinery".Length + 4 + 8;
            byte[] older = new byte[full.Length - appended];
            Array.Copy(full, older, older.Length);

            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(older, out read));
            Assert.Equal(3, read.OwnedNodes);
            Assert.False(InstallText.Any(read.InstallCap, read.InstallLevel));
            Assert.Equal(0L, read.InstallUntilUtcTicks);
        }

        [Fact]
        public void AssetsNode_InstallFields_RoundTrip_AndTheNextListStillReads()
        {
            var nodes = new List<WireAssetNode>
            {
                new WireAssetNode
                {
                    Id = "N010", DisplayName = "Yard", HasStation = true,
                    Capabilities = new[] { new WireAssetCapability { Cap = "Refinery", Level = 2 } },
                    InstallCap = "Refinery", InstallLevel = 3, InstallUntilUtcTicks = Until,
                },
                new WireAssetNode { Id = "N011", DisplayName = "Depot" },
            };
            var fleets = new List<WireAssetFleet> { new WireAssetFleet { Key = "f1", ConvoySize = 4 } };

            byte[] data = FactionsWire.WriteAssetsSnapshot("P", "Players", nodes, fleets, new List<WireAssetGrid>());
            string tag, name;
            List<WireAssetNode> readNodes;
            List<WireAssetFleet> readFleets;
            List<WireAssetGrid> readGrids;
            Assert.True(FactionsWire.TryReadAssetsSnapshot(data, out tag, out name, out readNodes, out readFleets, out readGrids));

            Assert.Equal("Refinery", readNodes[0].InstallCap);
            Assert.Equal(3, readNodes[0].InstallLevel);
            Assert.Equal(Until, readNodes[0].InstallUntilUtcTicks);
            Assert.Equal(2, readNodes[0].Capabilities[0].Level);
            Assert.False(InstallText.Any(readNodes[1].InstallCap, readNodes[1].InstallLevel));
            Assert.Equal(4, readFleets[0].ConvoySize);
        }

        [Fact]
        public void InstallText_SaysWhatAndHowLong()
        {
            long now = Until - TimeSpan.FromMinutes(12).Ticks;
            Assert.Equal("Refinery level 3: 12 min left", InstallText.Line("Refinery", 3, Until, now));
            Assert.Equal("", InstallText.Line("", 0, 0, now));
            Assert.Equal("Installing, 12 min left", InstallText.Short("Refinery", "Refinery", Until, now));
            Assert.Equal("Busy", InstallText.Short("Shipyard", "Refinery", Until, now));
            Assert.Equal("finishing", InstallText.Left(Until, Until + 1));
            Assert.Contains("one upgrade at a time", InstallText.Long("Refinery", 3, Until, now));
        }
    }
}
