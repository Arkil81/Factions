using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Wire;
using FactionsUI.Events;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The news wire (docs/news-broadcasts.md, Delivery: Wire and The Events tab): the two messages and
    /// their framed record, the host's feed state behind <c>PlayerNewsManager</c>, and the client's
    /// wording of a broadcast row.
    /// </summary>
    public class NewsWireTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

        private static WireNewsItem Item(long id, DateTime utc, string headline, bool major = false, bool claim = false,
                                         string tag = "", string name = "", params string[] subjects)
        {
            return new WireNewsItem
            {
                Id = id,
                UtcTicks = utc.Ticks,
                Archetype = 3,
                Stage = 2,
                Priority = major ? WireNewsItem.PriorityMajor : (byte)0,
                Flags = claim ? WireNewsItem.FlagClaim : (byte)0,
                SourceTag = tag,
                SourceName = name,
                Headline = headline,
                SubjectTags = subjects,
            };
        }

        // ---- Wire ------------------------------------------------------------------------------

        [Fact]
        public void Kinds_and_feature_bit_are_the_ones_the_design_reserves()
        {
            Assert.Equal(284, (int)WireMessageKind.NewsRequest);
            Assert.Equal(285, (int)WireMessageKind.NewsSnapshot);
            Assert.Equal(1L << 37, (long)WireFeatures.News);

            var kinds = Enum.GetValues(typeof(WireMessageKind)).Cast<WireMessageKind>().Select(k => (int)k).ToList();
            Assert.Equal(kinds.Count, kinds.Distinct().Count());
            var bits = Enum.GetValues(typeof(WireFeatures)).Cast<WireFeatures>().Select(f => (long)f).ToList();
            Assert.Equal(bits.Count, bits.Distinct().Count());
        }

        [Fact]
        public void NewsSnapshot_RoundTrips()
        {
            var items = new List<WireNewsItem>
            {
                Item(12, T0.AddMinutes(5), "Kestrel Union claims the pirates are routed", major: true, claim: true,
                     tag: "KSU", name: "Kestrel Herald", subjects: new[] { "KSU", "SPRT" }),
                Item(11, T0, "Station changes hands", subjects: new[] { "AAA", "BBB", "CCC" }),
            };

            byte[] data = FactionsWire.WriteNewsSnapshot(items);
            List<WireNewsItem> read;
            Assert.True(FactionsWire.TryReadNewsSnapshot(data, out read));
            Assert.Equal(2, read.Count);

            WireNewsItem a = read[0];
            Assert.Equal(12, a.Id);
            Assert.Equal(T0.AddMinutes(5).Ticks, a.UtcTicks);
            Assert.Equal(3, a.Archetype);
            Assert.Equal(2, a.Stage);
            Assert.True(a.IsMajor);
            Assert.True(a.IsClaim);
            Assert.Equal("KSU", a.SourceTag);
            Assert.Equal("Kestrel Herald", a.SourceName);
            Assert.Equal("Kestrel Union claims the pirates are routed", a.Headline);
            Assert.Equal(new[] { "KSU", "SPRT" }, a.SubjectTags);

            WireNewsItem b = read[1];
            Assert.False(b.IsMajor);
            Assert.False(b.IsClaim);
            Assert.Equal("", b.SourceTag);
            Assert.Equal("", b.SourceName);
            Assert.Equal(new[] { "AAA", "BBB", "CCC" }, b.SubjectTags);
        }

        [Fact]
        public void A_record_with_a_trailing_field_is_still_read()
        {
            var items = new List<WireNewsItem>
            {
                Item(2, T0.AddMinutes(1), "Second", subjects: new[] { "AAA" }),
                Item(1, T0, "First", major: true),
            };
            byte[] data;
            WireFrame.SimulatedNewerFields = new byte[] { 0xAB, 0xCD, 0x01 };
            try { data = FactionsWire.WriteNewsSnapshot(items); }
            finally { WireFrame.SimulatedNewerFields = null; }

            List<WireNewsItem> read;
            Assert.True(FactionsWire.TryReadNewsSnapshot(data, out read));
            Assert.Equal(2, read.Count);
            Assert.Equal("Second", read[0].Headline);
            Assert.Equal(new[] { "AAA" }, read[0].SubjectTags);
            Assert.Equal(1, read[1].Id);
            Assert.Equal("First", read[1].Headline);
            Assert.True(read[1].IsMajor);
            Assert.Empty(read[1].SubjectTags);
        }

        [Fact]
        public void The_writer_sends_at_most_three_subjects_and_an_empty_list_for_none()
        {
            var item = Item(1, T0, "h", subjects: new[] { "A", "B", "C", "D" });
            item.SubjectTags = new[] { "A", "B", "C", "D" };
            var none = Item(2, T0, "h");
            none.SubjectTags = null;

            List<WireNewsItem> read;
            Assert.True(FactionsWire.TryReadNewsSnapshot(FactionsWire.WriteNewsSnapshot(new[] { item, none }), out read));
            Assert.Equal(new[] { "A", "B", "C" }, read[0].SubjectTags);
            Assert.NotNull(read[1].SubjectTags);
            Assert.Empty(read[1].SubjectTags);
        }

        [Fact]
        public void NewsRequest_RoundTrips_and_no_neighbour_reads_it()
        {
            bool stream;
            Assert.True(FactionsWire.TryReadNewsRequest(FactionsWire.WriteNewsRequest(true), out stream));
            Assert.True(stream);
            Assert.True(FactionsWire.TryReadNewsRequest(FactionsWire.WriteNewsRequest(false), out stream));
            Assert.False(stream);

            Assert.False(FactionsWire.TryReadEventsRequest(FactionsWire.WriteNewsRequest(true), out stream));
            Assert.False(FactionsWire.TryReadNewsRequest(FactionsWire.WriteEventsRequest(true), out stream));

            List<WireNewsItem> items;
            string tag;
            List<WireFactionEvent> events;
            Assert.False(FactionsWire.TryReadNewsSnapshot(FactionsWire.WriteEventsSnapshot("AAA", new List<WireFactionEvent>()), out items));
            Assert.False(FactionsWire.TryReadEventsSnapshot(FactionsWire.WriteNewsSnapshot(new List<WireNewsItem>()), out tag, out events));
        }

        [Fact]
        public void An_empty_snapshot_reads_as_no_items()
        {
            List<WireNewsItem> read;
            Assert.True(FactionsWire.TryReadNewsSnapshot(FactionsWire.WriteNewsSnapshot(null), out read));
            Assert.Empty(read);
        }

        // ---- Host feed ---------------------------------------------------------------------------

        private static NewsItem CoreItem(long id, string headline, bool major = false, bool claim = false,
                                         string tag = null, string name = null, string[] subjects = null, int stage = 1)
        {
            return new NewsItem
            {
                Id = id,
                Utc = T0.AddMinutes(id),
                Archetype = NewsArchetype.Unknown,
                Stage = stage,
                Major = major,
                Claim = claim,
                SourceTag = tag,
                SourceName = name,
                Headline = headline,
                Subjects = subjects,
                StoryKey = "k" + id,
                Fact = "operator-only",
            };
        }

        private static NewsDesk Desk(params NewsItem[] items)
        {
            var desk = new NewsDesk(new List<INewsDetector>());
            desk.Load(new NewsDoc { Version = NewsDesk.DocVersion, Items = items.ToList() }, new FactionTuning());
            return desk;
        }

        [Fact]
        public void ToWire_maps_every_field_the_design_names()
        {
            WireNewsItem w = Factions.NewsWireFeed.ToWire(CoreItem(7, "Headline", major: true, claim: true,
                tag: "KSU", name: "Kestrel Herald", subjects: new[] { "A", "B", "C", "D" }, stage: 300));
            Assert.Equal(7, w.Id);
            Assert.Equal(T0.AddMinutes(7).Ticks, w.UtcTicks);
            Assert.Equal((byte)NewsArchetype.Unknown, w.Archetype);
            Assert.Equal(255, w.Stage);
            Assert.True(w.IsMajor);
            Assert.True(w.IsClaim);
            Assert.Equal("KSU", w.SourceTag);
            Assert.Equal("Kestrel Herald", w.SourceName);
            Assert.Equal(new[] { "A", "B", "C" }, w.SubjectTags);

            WireNewsItem wire = Factions.NewsWireFeed.ToWire(CoreItem(8, "Wire report"));
            Assert.Equal("", wire.SourceTag);
            Assert.Equal("", wire.SourceName);
            Assert.Equal(0, wire.Priority);
            Assert.Equal(0, wire.Flags);
            Assert.Empty(wire.SubjectTags);
        }

        [Fact]
        public void The_payload_is_built_once_per_revision_newest_first()
        {
            var feed = new Factions.NewsWireFeed();
            NewsDesk desk = Desk(CoreItem(1, "one"), CoreItem(2, "two"));

            byte[] first = feed.Payload(desk);
            Assert.Same(first, feed.Payload(desk));
            List<WireNewsItem> read;
            Assert.True(FactionsWire.TryReadNewsSnapshot(first, out read));
            Assert.Equal(new long[] { 2, 1 }, read.Select(r => r.Id).ToArray());

            desk.Load(new NewsDoc { Items = new List<NewsItem> { CoreItem(1, "one"), CoreItem(2, "two"), CoreItem(3, "three") } },
                      new FactionTuning());
            byte[] second = feed.Payload(desk);
            Assert.NotSame(first, second);
            Assert.True(FactionsWire.TryReadNewsSnapshot(second, out read));
            Assert.Equal(3, read.Count);
            Assert.Equal("three", read[0].Headline);

            Assert.True(FactionsWire.TryReadNewsSnapshot(feed.Payload(null), out read));
            Assert.Empty(read);
        }

        [Fact]
        public void A_subscriber_is_owed_a_snapshot_until_it_has_the_current_revision()
        {
            var feed = new Factions.NewsWireFeed();
            feed.OnRequest(10UL, true);
            feed.OnRequest(11UL, false);

            Assert.Equal(new[] { 10UL }, feed.Due(5).ToArray());
            feed.MarkSent(10UL, 5);
            Assert.Empty(feed.Due(5));
            Assert.Equal(new[] { 10UL }, feed.Due(6).ToArray());

            // A fresh subscribe is served at once, whatever was sent before.
            feed.MarkSent(10UL, 6);
            feed.OnRequest(10UL, true);
            Assert.Equal(new[] { 10UL }, feed.Due(6).ToArray());

            feed.OnRequest(10UL, false);
            Assert.Empty(feed.Due(7));
            feed.MarkSent(10UL, 7);
            Assert.Empty(feed.Due(8));
        }

        [Fact]
        public void Only_a_client_that_spoke_since_its_grant_reads_the_wire()
        {
            var feed = new Factions.NewsWireFeed();
            Assert.False(feed.IsReader(20UL));

            // A client that reads the wire sends its subscription on every grant, wanted or not.
            feed.OnRequest(20UL, false);
            Assert.True(feed.IsReader(20UL));
            Assert.False(feed.IsStreaming(20UL));

            // A new grant: whatever client now holds the link has not said yet.
            feed.OnRequest(20UL, true);
            feed.OnLinked(20UL);
            Assert.False(feed.IsReader(20UL));
            Assert.False(feed.IsStreaming(20UL));
            Assert.Empty(feed.Due(1));
        }

        [Fact]
        public void Prune_forgets_offline_clients_only()
        {
            var feed = new Factions.NewsWireFeed();
            feed.OnRequest(1UL, true);
            feed.OnRequest(2UL, false);
            feed.OnRequest(3UL, true);
            feed.Prune(new HashSet<ulong> { 3UL });
            Assert.False(feed.IsReader(1UL));
            Assert.False(feed.IsReader(2UL));
            Assert.True(feed.IsReader(3UL));
            Assert.Equal(new[] { 3UL }, feed.Due(1).ToArray());
            Assert.Equal(1, feed.SubscriberCount);
        }

        // ---- Client rows -------------------------------------------------------------------------

        [Fact]
        public void A_broadcast_names_its_outlet_or_the_wire()
        {
            var outlet = new NewsWorld.NewsRow(Item(1, T0, "h", tag: "KSU", name: "Kestrel Herald"));
            var tagOnly = new NewsWorld.NewsRow(Item(2, T0, "h", tag: "KSU"));
            var wire = new NewsWorld.NewsRow(Item(3, T0, "h"));
            Assert.Equal("Kestrel Herald", NewsLabels.Source(outlet));
            Assert.Equal("KSU", NewsLabels.Source(tagOnly));
            Assert.Equal("Wire", NewsLabels.Source(wire));
        }

        [Fact]
        public void A_major_broadcast_carries_NEWS_where_NEW_goes()
        {
            var major = new NewsWorld.NewsRow(Item(1, T0, "War breaks out", major: true));
            var normal = new NewsWorld.NewsRow(Item(2, T0, "Trade resumes"));
            Assert.Equal("NEWS  War breaks out", NewsLabels.RowText(major, false));
            Assert.Equal("NEW  NEWS  War breaks out", NewsLabels.RowText(major, true));
            Assert.Equal("Trade resumes", NewsLabels.RowText(normal, false));
            Assert.Equal("NEW  Trade resumes", NewsLabels.RowText(normal, true));
        }

        [Fact]
        public void The_detail_shows_headline_source_age_and_whose_statement_a_claim_is()
        {
            var claim = new NewsWorld.NewsRow(Item(1, T0, "We routed the pirates", claim: true, tag: "KSU", name: "Kestrel Herald"));
            List<string> lines = NewsLabels.DetailLines(claim, "12:00 (5m ago)");
            Assert.Equal("We routed the pirates", lines[0]);
            Assert.Contains("Source: Kestrel Herald", lines);
            Assert.Contains("When: 12:00 (5m ago)", lines);
            Assert.Contains("Statement by Kestrel Herald.", lines);

            var report = new NewsWorld.NewsRow(Item(2, T0, "Pirates routed"));
            List<string> plain = NewsLabels.DetailLines(report, "now");
            Assert.Contains("Source: Wire", plain);
            Assert.DoesNotContain(plain, l => l.StartsWith("Statement by", StringComparison.Ordinal));
            Assert.Null(NewsLabels.ClaimLine(report));
        }

        [Fact]
        public void The_client_world_holds_the_snapshot_newest_first()
        {
            var world = new NewsWorld();
            Assert.False(world.HasSnapshot);
            int before = world.Revision;
            world.Apply(new List<WireNewsItem> { Item(1, T0, "old"), Item(2, T0.AddMinutes(3), "new") });
            Assert.True(world.HasSnapshot);
            Assert.NotEqual(before, world.Revision);
            Assert.Equal(new[] { "new", "old" }, world.Items.Select(i => i.Headline).ToArray());
            // An event row's key starts with its ticks, so a "news:" key never collides with one.
            Assert.Equal("news:2", world.Items[0].Key);

            world.Apply(null);
            Assert.Empty(world.Items);
            Assert.True(world.HasSnapshot);
        }
    }
}
