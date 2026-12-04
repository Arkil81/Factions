using System;
using System.Collections.Generic;
using System.Text;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-557: the store's Ships tab messages, the blueprint's transfer in chunks, and the
    /// bill's ordering.</summary>
    public class StoreShipsWireTests
    {
        private static WireStoreShip Row(long id, string prefab)
        {
            return new WireStoreShip
            {
                StoreItemId = id, PrefabId = prefab, Label = prefab + " label", Price = 1234567, Count = 3,
                SellerTag = "ISBT", SellerName = "Outrider Line", Pcu = 4321, Blocks = 987, GridSize = "Large",
                CargoLiters = 150000, Dps = 812.5, Propulsion = "atmospheric+hydrogen",
                Origin = (byte)WireDesignOrigin.PlayerDesign, OriginName = "Some Pilot", DesignerFactionTag = "PLYR",
                DesignedUtcTicks = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc).Ticks,
                Family = "Hauler", Version = 3,
            };
        }

        [Fact]
        public void StoreShipsSnapshot_RoundTripsEveryFieldOfEveryRow()
        {
            var sent = new WireStoreShips
            {
                StoreBlockId = 77, Ok = true, Reason = "",
                Ships = new[] { Row(1, "Capture_A"), Row(2, "Eco_Ship_BuddyMiner") },
            };
            sent.Ships[1].Origin = (byte)WireDesignOrigin.BaseGame;
            sent.Ships[1].OriginName = "";

            WireStoreShips got;
            Assert.True(FactionsWire.TryReadStoreShips(FactionsWire.WriteStoreShips(sent), out got));
            Assert.Equal(77, got.StoreBlockId);
            Assert.True(got.Ok);
            Assert.Equal(2, got.Ships.Length);
            for (int i = 0; i < 2; i++)
            {
                WireStoreShip a = sent.Ships[i], b = got.Ships[i];
                Assert.Equal(a.StoreItemId, b.StoreItemId);
                Assert.Equal(a.PrefabId, b.PrefabId);
                Assert.Equal(a.Label, b.Label);
                Assert.Equal(a.Price, b.Price);
                Assert.Equal(a.Count, b.Count);
                Assert.Equal(a.SellerTag, b.SellerTag);
                Assert.Equal(a.SellerName, b.SellerName);
                Assert.Equal(a.Pcu, b.Pcu);
                Assert.Equal(a.Blocks, b.Blocks);
                Assert.Equal(a.GridSize, b.GridSize);
                Assert.Equal(a.CargoLiters, b.CargoLiters);
                Assert.Equal(a.Dps, b.Dps);
                Assert.Equal(a.Propulsion, b.Propulsion);
                Assert.Equal(a.Origin, b.Origin);
                Assert.Equal(a.OriginName, b.OriginName);
                Assert.Equal(a.DesignerFactionTag, b.DesignerFactionTag);
                Assert.Equal(a.DesignedUtcTicks, b.DesignedUtcTicks);
                Assert.Equal(a.Family, b.Family);
                Assert.Equal(a.Version, b.Version);
            }
        }

        [Fact]
        public void StoreShipsSnapshot_ARefusalCarriesItsReasonAndNoRows()
        {
            var sent = new WireStoreShips { StoreBlockId = 5, Ok = false, Reason = "You are too far from that store." };
            WireStoreShips got;
            Assert.True(FactionsWire.TryReadStoreShips(FactionsWire.WriteStoreShips(sent), out got));
            Assert.False(got.Ok);
            Assert.Equal(sent.Reason, got.Reason);
            Assert.Empty(got.Ships);
        }

        [Fact]
        public void Requests_RoundTrip()
        {
            long block;
            Assert.True(FactionsWire.TryReadStoreShipsRequest(FactionsWire.WriteStoreShipsRequest(42), out block));
            Assert.Equal(42, block);

            long item;
            string have;
            Assert.True(FactionsWire.TryReadStoreShipDetailRequest(
                FactionsWire.WriteStoreShipDetailRequest(42, 9001, "abc"), out block, out item, out have));
            Assert.Equal(42, block);
            Assert.Equal(9001, item);
            Assert.Equal("abc", have);
        }

        [Fact]
        public void Detail_RoundTripsTheBillAndTheBlueprintHeader()
        {
            var sent = new WireStoreShipDetail
            {
                StoreBlockId = 1, StoreItemId = 2, PrefabId = "P", Ok = true, Reason = "",
                Components = new[]
                {
                    new WireShipComponent { Subtype = "SteelPlate", Label = "Steel Plate", Count = 4000 },
                    new WireShipComponent { Subtype = "Thrust", Label = "Thruster Components", Count = 120 },
                },
                Categories = new[]
                {
                    new WireBlockCategoryCount { Category = (byte)WireBlockCategory.Armor, Count = 600 },
                    new WireBlockCategoryCount { Category = (byte)WireBlockCategory.Thrusters, Count = 24 },
                },
                BlueprintHash = "0123456789abcdef0123456789abcdef", BlueprintBytes = 150000, BlueprintChunks = 3,
            };
            WireStoreShipDetail got;
            Assert.True(FactionsWire.TryReadStoreShipDetail(FactionsWire.WriteStoreShipDetail(sent), out got));
            Assert.Equal("P", got.PrefabId);
            Assert.Equal(2, got.Components.Length);
            Assert.Equal("Thrust", got.Components[1].Subtype);
            Assert.Equal("Thruster Components", got.Components[1].Label);
            Assert.Equal(120, got.Components[1].Count);
            Assert.Equal((byte)WireBlockCategory.Thrusters, got.Categories[1].Category);
            Assert.Equal(24, got.Categories[1].Count);
            Assert.Equal(sent.BlueprintHash, got.BlueprintHash);
            Assert.Equal(150000, got.BlueprintBytes);
            Assert.Equal(3, got.BlueprintChunks);
        }

        [Fact]
        public void AnotherProtocolsSnapshotIsRefused()
        {
            byte[] data = FactionsWire.WriteStoreShips(new WireStoreShips { Ok = true, Ships = new WireStoreShip[0] });
            // The protocol version sits after the two-byte kind.
            byte[] foreign = (byte[])data.Clone();
            foreign[2] ^= 0x7F;
            WireStoreShips got;
            Assert.False(FactionsWire.TryReadStoreShips(foreign, out got));
        }

        private static byte[] FakeBlueprint(int bytes, int seed)
        {
            // Text-like but not trivially compressible, so it spans several chunks once compressed.
            var rng = new Random(seed);
            var sb = new StringBuilder(bytes);
            while (sb.Length < bytes) sb.Append("<Block x=\"").Append(rng.Next()).Append("\" />");
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private static List<WireBlueprintChunk> CrossWire(byte[] raw, out byte[] compressed, out string hash)
        {
            compressed = FactionsWire.CompressBlueprint(raw);
            hash = FactionsWire.BlueprintHash(compressed);
            List<WireBlueprintChunk> chunks = FactionsWire.SplitBlueprint(compressed, hash);
            // Every chunk crosses the wire, as it would.
            var read = new List<WireBlueprintChunk>();
            foreach (WireBlueprintChunk c in chunks)
            {
                WireBlueprintChunk back;
                Assert.True(FactionsWire.TryReadBlueprintChunk(FactionsWire.WriteBlueprintChunk(c), out back));
                read.Add(back);
            }
            return read;
        }

        [Fact]
        public void Blueprint_SurvivesChunkingInAnyOrder()
        {
            byte[] raw = FakeBlueprint(1200000, 1);
            byte[] compressed;
            string hash;
            List<WireBlueprintChunk> chunks = CrossWire(raw, out compressed, out hash);
            Assert.True(chunks.Count > 2, "the fixture must span several chunks, or reordering tests nothing");

            chunks.Reverse();
            var assembler = new BlueprintChunkAssembler();
            byte[] whole = null;
            for (int i = 0; i < chunks.Count; i++)
            {
                byte[] done;
                bool complete = assembler.Add(chunks[i], out done);
                Assert.Equal(i == chunks.Count - 1, complete);
                if (complete) whole = done;
            }
            byte[] inflated;
            Assert.True(FactionsWire.TryInflateBlueprint(whole, FactionsWire.MaxBlueprintInflatedBytes, out inflated));
            Assert.Equal(raw, inflated);
        }

        [Fact]
        public void Blueprint_TwoInterleavedTransfersBothComplete()
        {
            byte[] ca, cb;
            string ha, hb;
            List<WireBlueprintChunk> a = CrossWire(FakeBlueprint(400000, 2), out ca, out ha);
            List<WireBlueprintChunk> b = CrossWire(FakeBlueprint(400000, 3), out cb, out hb);
            var assembler = new BlueprintChunkAssembler();
            var done = new Dictionary<string, byte[]>();
            for (int i = 0; i < Math.Max(a.Count, b.Count); i++)
            {
                byte[] whole;
                if (i < a.Count && assembler.Add(a[i], out whole)) done[a[i].Hash] = whole;
                if (i < b.Count && assembler.Add(b[i], out whole)) done[b[i].Hash] = whole;
            }
            Assert.Equal(ca, done[ha]);
            Assert.Equal(cb, done[hb]);
        }

        [Fact]
        public void Blueprint_AChunkFromAnotherBlueprintUnderTheSameHashIsNotRendered()
        {
            byte[] ca, cb;
            string ha, hb;
            List<WireBlueprintChunk> a = CrossWire(FakeBlueprint(400000, 4), out ca, out ha);
            List<WireBlueprintChunk> b = CrossWire(FakeBlueprint(400000, 5), out cb, out hb);
            Assert.True(a.Count >= 2);

            var assembler = new BlueprintChunkAssembler();
            byte[] whole;
            for (int i = 0; i < a.Count - 1; i++) Assert.False(assembler.Add(a[i], out whole));
            WireBlueprintChunk stray = b[b.Count - 1];
            stray.Hash = ha;
            stray.Index = a.Count - 1;
            stray.Count = a.Count;
            Assert.False(assembler.Add(stray, out whole));
            Assert.Null(whole);
        }

        [Fact]
        public void Inflate_RefusesAStreamPastItsBound()
        {
            byte[] compressed = FactionsWire.CompressBlueprint(new byte[200000]);
            byte[] raw;
            Assert.False(FactionsWire.TryInflateBlueprint(compressed, 100000, out raw));
            Assert.True(FactionsWire.TryInflateBlueprint(compressed, 200000, out raw));
            Assert.Equal(200000, raw.Length);
        }

        [Fact]
        public void Chunk_ReaderRefusesAnIndexOutsideItsCount()
        {
            var c = new WireBlueprintChunk { Hash = "h", Index = 3, Count = 3, Data = new byte[] { 1 } };
            WireBlueprintChunk got;
            Assert.False(FactionsWire.TryReadBlueprintChunk(FactionsWire.WriteBlueprintChunk(c), out got));
        }

        [Fact]
        public void Bill_SumsBySubtypeAndOrdersMostNumerousFirst()
        {
            var bill = new ShipBillBuilder();
            bill.AddBlock(WireBlockCategory.Armor);
            bill.AddBlock(WireBlockCategory.Thrusters);
            bill.AddBlock(WireBlockCategory.Armor);
            bill.AddBlock(WireBlockCategory.Weapons);
            bill.AddComponent("Thrust", "Thruster Components", 10);
            bill.AddComponent("SteelPlate", "Steel Plate", 25);
            bill.AddComponent("Thrust", "ignored second label", 20);
            bill.AddComponent("Motor", "Motor", 30);

            WireShipComponent[] components = bill.Components();
            Assert.Equal(new[] { "Motor", "Thrust", "SteelPlate" }, Array.ConvertAll(components, c => c.Subtype));
            Assert.Equal(30, components[1].Count);
            Assert.Equal("Thruster Components", components[1].Label);

            WireBlockCategoryCount[] categories = bill.Categories();
            Assert.Equal(3, categories.Length);
            Assert.Equal((byte)WireBlockCategory.Armor, categories[0].Category);
            Assert.Equal(2, categories[0].Count);
            // A tie is broken by category number, so the same hull always writes the same bytes.
            Assert.Equal((byte)WireBlockCategory.Thrusters, categories[1].Category);
            Assert.Equal((byte)WireBlockCategory.Weapons, categories[2].Category);
            Assert.Equal(4, bill.Blocks);
        }

        [Fact]
        public void StoreShipsBit_IsBit32()
        {
            Assert.Equal(1L << 32, (long)WireFeatures.StoreShips);
        }
    }
}
