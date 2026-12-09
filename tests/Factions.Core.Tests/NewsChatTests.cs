using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The host-facing news rules kept in Core: the chat line, its bucket, the opt-out set, the
    /// <c>NEWS_PUBLISHED</c> line and the bridge answer (docs/news-broadcasts.md, Delivery).</summary>
    public class NewsChatTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static NewsItem Item(long id, bool major, string sourceTag = null, string sourceName = null)
        {
            return new NewsItem
            {
                Id = id, Utc = T0.AddMinutes(id), Archetype = NewsArchetype.StationTaken, Stage = 0,
                Major = major, SourceTag = sourceTag, SourceName = sourceName,
                Headline = "Headline " + id, StoryKey = "station-taken:ALFA>BRVO", Score = 0.71234,
            };
        }

        // ---- the chat line ----

        [Fact]
        public void Chat_OnlyAMajorBroadcastWithTextIsAChatItem()
        {
            Assert.True(NewsChat.IsChatItem(Item(1, true)));
            Assert.False(NewsChat.IsChatItem(Item(2, false)));
            NewsItem empty = Item(3, true);
            empty.Headline = "";
            Assert.False(NewsChat.IsChatItem(empty));
            Assert.False(NewsChat.IsChatItem(null));
        }

        [Fact]
        public void Chat_TheWireSpeaksBare_AnOutletIsNamed()
        {
            Assert.Equal("Headline 1", NewsChat.Text(Item(1, true)));
            Assert.Equal("Free Press: Headline 2", NewsChat.Text(Item(2, true, "ALFA", "Free Press")));
            Assert.Equal("News", NewsChat.Author);
        }

        // ---- the chat bucket ----

        [Fact]
        public void Bucket_StartsFull_SendsTheCapAtOnce_ThenRefillsAtTheHourlyRate()
        {
            FactionTuning t = TestSupport.Tuning();
            t.NewsChatPerHourMax = 2.0;
            var b = new NewsChatBucket();
            Assert.True(b.TryTake(T0, t));
            Assert.True(b.TryTake(T0, t));
            Assert.False(b.TryTake(T0, t));
            Assert.False(b.TryTake(T0.AddMinutes(29), t));
            Assert.True(b.TryTake(T0.AddMinutes(31), t));
            Assert.False(b.TryTake(T0.AddMinutes(32), t));
        }

        [Fact]
        public void Bucket_NeverHoldsMoreThanTheCap_AfterALongSilence()
        {
            FactionTuning t = TestSupport.Tuning();
            t.NewsChatPerHourMax = 2.0;
            var b = new NewsChatBucket();
            b.Refill(T0, t);
            b.Level = 0;
            int sent = 0;
            DateTime later = T0.AddDays(3);
            for (int i = 0; i < 10; i++) if (b.TryTake(later, t)) sent++;
            Assert.Equal(2, sent);
        }

        [Fact]
        public void Bucket_ARateOfZeroSendsNothing_AndABackwardClockAddsNothing()
        {
            FactionTuning t = TestSupport.Tuning();
            t.NewsChatPerHourMax = 0.0;
            Assert.False(new NewsChatBucket().TryTake(T0, t));

            t.NewsChatPerHourMax = 2.0;
            var b = new NewsChatBucket();
            b.Refill(T0, t);
            b.Level = 0;
            Assert.False(b.TryTake(T0.AddHours(-5), t));
            Assert.False(b.TryTake(T0.AddHours(-5).AddMinutes(10), t));
        }

        [Fact]
        public void Bucket_TheDefaultIsTwoAnHour()
        {
            Assert.Equal(2.0, new FactionTuning().NewsChatPerHourMax);
        }

        // ---- the opt-out set ----

        [Fact]
        public void OptOut_SetReportsWhetherItChanged_AndRefusesSteamZero()
        {
            var o = new NewsChatOptOut();
            Assert.False(o.IsOff(76561198000000001UL));
            Assert.True(o.Set(76561198000000001UL, true));
            Assert.False(o.Set(76561198000000001UL, true));
            Assert.True(o.IsOff(76561198000000001UL));
            Assert.True(o.Set(76561198000000001UL, false));
            Assert.False(o.Set(76561198000000001UL, false));
            Assert.False(o.IsOff(76561198000000001UL));
            Assert.False(o.Set(0UL, true));
            Assert.False(o.IsOff(0UL));
            Assert.Equal(0, o.Count);
        }

        [Fact]
        public void OptOut_SurvivesARestart_AsSortedSteamIdStrings()
        {
            var o = new NewsChatOptOut();
            o.Set(76561198000000009UL, true);
            o.Set(76561198000000002UL, true);
            o.Set(76561198000000005UL, true);
            o.Set(76561198000000005UL, false);
            string json = o.ToJson();

            // Strings, not numbers: a SteamID64 exceeds what a JSON reader in JavaScript holds exactly.
            Assert.Contains("\"76561198000000002\"", json);
            Assert.True(json.IndexOf("76561198000000002", StringComparison.Ordinal)
                        < json.IndexOf("76561198000000009", StringComparison.Ordinal));
            Assert.DoesNotContain("76561198000000005", json);

            NewsChatOptOut back = NewsChatOptOut.FromJson(json);
            Assert.Equal(2, back.Count);
            Assert.True(back.IsOff(76561198000000002UL));
            Assert.True(back.IsOff(76561198000000009UL));
            Assert.False(back.IsOff(76561198000000005UL));
        }

        [Fact]
        public void OptOut_AnEmptyOrPartialFileIsNobody_AMalformedOneThrows()
        {
            Assert.Equal(0, NewsChatOptOut.FromJson(null).Count);
            Assert.Equal(0, NewsChatOptOut.FromJson("").Count);
            Assert.Equal(0, NewsChatOptOut.FromJson("{}").Count);
            Assert.Equal(1, NewsChatOptOut.FromJson("{\"Off\":[\"12\",\"not-a-number\",\"-4\"]}").Count);
            Assert.ThrowsAny<JsonException>(() => NewsChatOptOut.FromJson("{\"Off\":"));
        }

        // ---- the log line ----

        [Fact]
        public void PublishedLine_HasTheDesignsFieldsInOrder()
        {
            Assert.Equal("NEWS_PUBLISHED id=7 key=station-taken:ALFA>BRVO stage=0 score=0.712 source=wire",
                         NewsReport.PublishedLine(Item(7, false)));
            Assert.Equal("NEWS_PUBLISHED id=8 key=station-taken:ALFA>BRVO stage=0 score=0.712 source=ALFA major",
                         NewsReport.PublishedLine(Item(8, true, "ALFA", "Free Press")));
            Assert.Null(NewsReport.PublishedLine(null));
        }

        // ---- the bridge answer ----

        [Fact]
        public void Describe_ListsTheLastTenNewestFirst_WithTheBucketAndTheQueue()
        {
            FactionTuning t = TestSupport.Tuning();
            var doc = new NewsDoc { Version = NewsDesk.DocVersion, Seq = 12, Items = new List<NewsItem>(),
                                    BucketLevel = 1.5, BucketRefillUtc = T0 };
            for (int i = 1; i <= 12; i++) doc.Items.Add(Item(i, i == 12));
            var desk = new NewsDesk(new List<INewsDetector>());
            desk.Load(doc, t);

            string text = NewsReport.Describe(desk, T0.AddHours(1), t);
            Assert.StartsWith("news: seq=12 ring=12/" + t.NewsRingCap + " queue=0 bucket=1.50/2 refill=4/h last=48m ago", text);
            Assert.Contains("open stories: 0", text);
            Assert.Contains("last 10 headline(s):", text);
            Assert.Contains("#12 48m ago MAJOR [Wire] Headline 12", text);
            Assert.Contains("#3 57m ago [Wire] Headline 3", text);
            Assert.DoesNotContain("Headline 2 ", text);
            Assert.DoesNotContain("#2 ", text);
            Assert.True(text.IndexOf("#12 ", StringComparison.Ordinal) < text.IndexOf("#11 ", StringComparison.Ordinal));
        }

        [Fact]
        public void Describe_AFreshDeskSaysNeverAndNotStepped()
        {
            string text = NewsReport.Describe(new NewsDesk(new List<INewsDetector>()), T0, TestSupport.Tuning());
            Assert.Contains("bucket=full (not stepped yet)", text);
            Assert.Contains("last=never", text);
            Assert.Contains("last 0 headline(s):", text);
            Assert.Equal("news: no desk (this server does not simulate).", NewsReport.Describe(null, T0, null));
        }

        [Fact]
        public void Describe_ListsAnOpenStoryWithItsStageAndAge()
        {
            FactionTuning t = TestSupport.Tuning();
            var doc = new NewsDoc
            {
                Version = NewsDesk.DocVersion,
                Stories = new List<NewsStoryDoc>
                {
                    new NewsStoryDoc { Key = "border:ALFA|BRVO", Archetype = NewsArchetype.StationTaken, Stage = 2,
                                       OpenedUtc = T0, LastPublishedUtc = T0.AddHours(3) },
                    new NewsStoryDoc { Key = "station-taken:ALFA>BRVO", Archetype = NewsArchetype.StationTaken,
                                       ClosedUtc = T0.AddHours(4) },
                },
            };
            var desk = new NewsDesk(new List<INewsDetector>());
            desk.Load(doc, t);
            string text = NewsReport.Describe(desk, T0.AddHours(4).AddMinutes(30), t);
            Assert.Contains("open stories: 1 (remembered 2)", text);
            Assert.Contains("\n  border:ALFA|BRVO stage=2 opened=4h30m ago last=1h30m ago", text);
            Assert.DoesNotContain("\n  station-taken", text);
        }

        [Fact]
        public void Age_IsCompactAtEveryScale()
        {
            Assert.Equal("0s", NewsReport.Age(T0, T0.AddMinutes(5)));
            Assert.Equal("45s", NewsReport.Age(T0.AddSeconds(45), T0));
            Assert.Equal("12m", NewsReport.Age(T0.AddMinutes(12), T0));
            Assert.Equal("3h05m", NewsReport.Age(T0.AddMinutes(185), T0));
            Assert.Equal("2d04h", NewsReport.Age(T0.AddHours(52), T0));
        }

        // ---- the save gate ----

        [Fact]
        public void Revision_MovesOnlyWithAPublication_SoAQuietStepWritesNothing()
        {
            // The host writes news.json on the flush cadence only when Revision moved since the last
            // write; a desk that steps without publishing must leave it where the load put it.
            FactionTuning t = TestSupport.Tuning();
            WorldModel world = TestSupport.World(7);
            world.UtcNow = T0;
            var states = new List<FactionState>();
            var doc = new NewsDoc { Version = NewsDesk.DocVersion, Seq = 5, Items = new List<NewsItem> { Item(5, false) } };
            var desk = new NewsDesk(new List<INewsDetector>());
            desk.Load(doc, t);
            long loaded = desk.Revision;
            desk.Step(states, world, t, new NewsInputs());
            world.UtcNow = T0.AddMinutes(10);
            desk.Step(states, world, t, new NewsInputs());
            Assert.Equal(loaded, desk.Revision);

            desk.Submit(new NewsCandidate
            {
                Archetype = NewsArchetype.RaidDestroyed, Kind = NewsCandidateKind.Event,
                Subjects = new[] { "ALFA", "BRVO" }, Magnitude = 0.8,
            });
            world.UtcNow = T0.AddMinutes(20);
            Assert.Equal(1, desk.Step(states, world, t, new NewsInputs()).Count);
            Assert.NotEqual(loaded, desk.Revision);
        }
    }
}
