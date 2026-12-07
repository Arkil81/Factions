using System;
using System.Collections.Generic;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-438: the blueprint-window publish messages and the server's upload inbox.</summary>
    public class BlueprintPublishWireTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

        private static byte[] Bytes(int n, int seed)
        {
            var b = new byte[n];
            var rng = new Random(seed);
            rng.NextBytes(b);
            return b;
        }

        private static WireBlueprintPublish BeginFor(byte[] compressed, int requestId = 7)
        {
            return new WireBlueprintPublish
            {
                RequestId = requestId, Name = "Hauler", ScopeAll = false, Station = false, Site = "",
                BlueprintName = "My Hauler", Hash = FactionsWire.BlueprintHash(compressed),
                CompressedBytes = compressed.Length, Chunks = FactionsWire.ChunkCountFor(compressed.Length),
            };
        }

        [Fact]
        public void Begin_RoundTripsEveryField()
        {
            var sent = new WireBlueprintPublish
            {
                RequestId = 42, Name = "Outpost", ScopeAll = true, Station = true, Site = "Surface",
                WorkshopId = 3051234567UL, AuthorSteamId = 76561198000000001UL, AuthorName = "Some Author",
                BlueprintName = "Outpost Mk2", Hash = "0123456789abcdef0123456789abcdef",
                CompressedBytes = 123456, Chunks = 3,
            };
            WireBlueprintPublish got;
            Assert.True(FactionsWire.TryReadBlueprintPublishBegin(FactionsWire.WriteBlueprintPublishBegin(sent), out got));
            Assert.Equal(42, got.RequestId);
            Assert.Equal("Outpost", got.Name);
            Assert.True(got.ScopeAll);
            Assert.True(got.Station);
            Assert.Equal("Surface", got.Site);
            Assert.Equal(3051234567UL, got.WorkshopId);
            Assert.Equal(76561198000000001UL, got.AuthorSteamId);
            Assert.Equal("Some Author", got.AuthorName);
            Assert.Equal("Outpost Mk2", got.BlueprintName);
            Assert.Equal(sent.Hash, got.Hash);
            Assert.Equal(123456, got.CompressedBytes);
            Assert.Equal(3, got.Chunks);
        }

        [Fact]
        public void Result_RoundTrips()
        {
            var sent = new WireBlueprintPublishResult { RequestId = 9, Ok = true, Message = "Captured 'Hauler'", PrefabId = "Hauler" };
            WireBlueprintPublishResult got;
            Assert.True(FactionsWire.TryReadBlueprintPublishResult(FactionsWire.WriteBlueprintPublishResult(sent), out got));
            Assert.Equal(9, got.RequestId);
            Assert.True(got.Ok);
            Assert.Equal("Captured 'Hauler'", got.Message);
            Assert.Equal("Hauler", got.PrefabId);
        }

        [Fact]
        public void PublishChunk_IsNotReadAsAStoreChunk_AndBack()
        {
            var c = new WireBlueprintChunk { Hash = "abc", Index = 0, Count = 1, Data = new byte[] { 1, 2, 3 } };
            WireBlueprintChunk got;
            Assert.True(FactionsWire.TryReadBlueprintPublishChunk(FactionsWire.WriteBlueprintPublishChunk(c), out got));
            Assert.Equal(new byte[] { 1, 2, 3 }, got.Data);
            Assert.False(FactionsWire.TryReadBlueprintChunk(FactionsWire.WriteBlueprintPublishChunk(c), out got));
            Assert.False(FactionsWire.TryReadBlueprintPublishChunk(FactionsWire.WriteBlueprintChunk(c), out got));
            Assert.True(FactionsWire.TryReadBlueprintChunk(FactionsWire.WriteBlueprintChunk(c), out got));
        }

        [Fact]
        public void Begin_ReadsAnotherKindAsUnreadable()
        {
            WireBlueprintPublish got;
            Assert.False(FactionsWire.TryReadBlueprintPublishBegin(
                FactionsWire.WriteBlueprintPublishResult(new WireBlueprintPublishResult()), out got));
        }

        [Theory]
        [InlineData("space", "Space")]
        [InlineData("SURFACE", "Surface")]
        [InlineData("Orbit", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void NormalizeSite_AcceptsOnlyTheTwoWords(string given, string expected)
        {
            Assert.Equal(expected, FactionsWire.NormalizeSite(given));
        }

        [Fact]
        public void Inbox_AssemblesChunksInAnyOrder()
        {
            byte[] compressed = Bytes(FactionsWire.BlueprintChunkBytes * 2 + 100, 1);
            WireBlueprintPublish b = BeginFor(compressed);
            List<WireBlueprintChunk> chunks = FactionsWire.SplitBlueprint(compressed, b.Hash);
            Assert.Equal(3, chunks.Count);

            var inbox = new BlueprintUploadInbox();
            Assert.Null(inbox.Begin(5, b, T0));

            WireBlueprintPublish begin;
            byte[] whole;
            string refusal;
            Assert.False(inbox.Add(5, chunks[2], T0, out begin, out whole, out refusal));
            Assert.Null(refusal);
            Assert.False(inbox.Add(5, chunks[0], T0, out begin, out whole, out refusal));
            Assert.False(inbox.Add(5, chunks[0], T0, out begin, out whole, out refusal));  // a repeat changes nothing
            Assert.True(inbox.Add(5, chunks[1], T0, out begin, out whole, out refusal));
            Assert.Equal(compressed, whole);
            Assert.Equal(7, begin.RequestId);
            Assert.Equal(0, inbox.Count);
        }

        [Fact]
        public void Inbox_ChunkFromAnotherPlayerOrBlueprintIsIgnored()
        {
            byte[] compressed = Bytes(1000, 2);
            WireBlueprintPublish b = BeginFor(compressed);
            WireBlueprintChunk chunk = FactionsWire.SplitBlueprint(compressed, b.Hash)[0];
            var inbox = new BlueprintUploadInbox();
            Assert.Null(inbox.Begin(5, b, T0));

            WireBlueprintPublish begin;
            byte[] whole;
            string refusal;
            Assert.False(inbox.Add(6, chunk, T0, out begin, out whole, out refusal));
            Assert.Null(refusal);
            WireBlueprintChunk other = chunk;
            other.Hash = "ffff";
            Assert.False(inbox.Add(5, other, T0, out begin, out whole, out refusal));
            Assert.Null(refusal);
            Assert.True(inbox.Add(5, chunk, T0, out begin, out whole, out refusal));
        }

        [Fact]
        public void Inbox_WrongSizedChunkAbandonsTheUpload()
        {
            byte[] compressed = Bytes(1000, 3);
            WireBlueprintPublish b = BeginFor(compressed);
            var inbox = new BlueprintUploadInbox();
            Assert.Null(inbox.Begin(5, b, T0));

            var bad = new WireBlueprintChunk { Hash = b.Hash, Index = 0, Count = 1, Data = new byte[999] };
            WireBlueprintPublish begin;
            byte[] whole;
            string refusal;
            Assert.False(inbox.Add(5, bad, T0, out begin, out whole, out refusal));
            Assert.NotNull(refusal);
            Assert.Equal(0, inbox.Count);
        }

        [Fact]
        public void Inbox_HashMismatchIsRefusedOnCompletion()
        {
            byte[] compressed = Bytes(1000, 4);
            WireBlueprintPublish b = BeginFor(compressed);
            byte[] tampered = (byte[])compressed.Clone();
            tampered[10] ^= 0xFF;
            var chunk = new WireBlueprintChunk { Hash = b.Hash, Index = 0, Count = 1, Data = tampered };
            var inbox = new BlueprintUploadInbox();
            Assert.Null(inbox.Begin(5, b, T0));

            WireBlueprintPublish begin;
            byte[] whole;
            string refusal;
            Assert.False(inbox.Add(5, chunk, T0, out begin, out whole, out refusal));
            Assert.NotNull(refusal);
            Assert.Null(whole);
        }

        [Fact]
        public void Inbox_RefusesOversizeAndInconsistentAnnouncements()
        {
            var inbox = new BlueprintUploadInbox();
            var b = new WireBlueprintPublish { Hash = "abc", CompressedBytes = FactionsWire.MaxPublishCompressedBytes + 1 };
            b.Chunks = FactionsWire.ChunkCountFor(b.CompressedBytes);
            Assert.NotNull(inbox.Begin(1, b, T0));

            b = new WireBlueprintPublish { Hash = "abc", CompressedBytes = 1000, Chunks = 2 };
            Assert.NotNull(inbox.Begin(1, b, T0));

            b = new WireBlueprintPublish { Hash = "", CompressedBytes = 1000, Chunks = 1 };
            Assert.NotNull(inbox.Begin(1, b, T0));
            Assert.Equal(0, inbox.Count);
        }

        [Fact]
        public void Inbox_BoundsConcurrentUploaders()
        {
            var inbox = new BlueprintUploadInbox();
            var b = new WireBlueprintPublish { Hash = "abc", CompressedBytes = 1000, Chunks = 1 };
            for (ulong i = 1; i <= BlueprintUploadInbox.MaxUploads; i++) Assert.Null(inbox.Begin(i, b, T0));
            Assert.NotNull(inbox.Begin(999, b, T0));
            Assert.Null(inbox.Begin(1, b, T0));  // a player already uploading may restart
        }

        [Fact]
        public void Inbox_PlayerBeingCheckedIsRefusedUntilFinished()
        {
            var inbox = new BlueprintUploadInbox();
            var b = new WireBlueprintPublish { Hash = "abc", CompressedBytes = 1000, Chunks = 1 };
            inbox.MarkChecking(5);
            Assert.NotNull(inbox.Begin(5, b, T0));
            inbox.Finish(5);
            Assert.Null(inbox.Begin(5, b, T0));
        }

        [Fact]
        public void Inbox_StalledUploadExpires()
        {
            var inbox = new BlueprintUploadInbox();
            var b = new WireBlueprintPublish { RequestId = 3, Hash = "abc", CompressedBytes = 1000, Chunks = 1 };
            Assert.Null(inbox.Begin(5, b, T0));
            Assert.Empty(inbox.Expire(T0 + BlueprintUploadInbox.UploadTimeout));
            List<KeyValuePair<ulong, WireBlueprintPublish>> gone = inbox.Expire(T0 + BlueprintUploadInbox.UploadTimeout + TimeSpan.FromSeconds(1));
            Assert.Single(gone);
            Assert.Equal(5UL, gone[0].Key);
            Assert.Equal(3, gone[0].Value.RequestId);
            Assert.Equal(0, inbox.Count);
        }
    }
}
