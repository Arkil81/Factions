using System;
using System.Collections.Generic;
using System.IO;
using Factions.Api;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// <c>/api/news</c> reads <c>news.json</c> from the shared data directory through Core's own
    /// <see cref="FactionStore.LoadNews"/>. The file is written here by <see cref="FactionStore.SaveNews"/>,
    /// the host's writer, so these tests also pin that the two sides agree about the layout.
    /// </summary>
    public class SnapshotNewsTests : IDisposable
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

        private readonly string _root;
        private readonly string _dataDir;
        private readonly string _instanceDir;

        public SnapshotNewsTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "news-api-" + Guid.NewGuid().ToString("N"));
            _dataDir = Path.Combine(_root, "awl-shared", "Factions");
            _instanceDir = Path.Combine(_root, "Instance", "Factions");
            Directory.CreateDirectory(_dataDir);
            Directory.CreateDirectory(_instanceDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }

        private static NewsItem Item(long id, DateTime utc, string headline)
        {
            return new NewsItem
            {
                Id = id,
                Utc = utc,
                Archetype = NewsArchetype.StationTaken,
                Kind = NewsCandidateKind.Event,
                Headline = headline,
                Subjects = new[] { "IMPR", "UVCO" },
                StoryKey = "station-taken|IMPR|UVCO",
                Score = 0.5,
            };
        }

        [Fact]
        public void NoNewsFile_IsAnEmptyDesk_NotAnError()
        {
            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                NewsSnapshotDto news = svc.GetNews(Now);

                Assert.False(news.FilePresent);
                Assert.Null(news.ReadError);
                Assert.Empty(news.Items);
                Assert.Empty(news.OpenStories);
                Assert.Null(news.BucketLevel);
                Assert.Equal(2.0, news.BucketCapacity);
            }
        }

        [Fact]
        public void Ring_IsServedNewestFirst_WithEnumsAsText_AndTheWireAsTheDefaultSource()
        {
            new FactionStore(_dataDir).SaveNews(new NewsDoc
            {
                Version = 1,
                Seq = 3,
                BucketLevel = 1.0,
                BucketRefillUtc = Now,
                Items = new List<NewsItem>
                {
                    Item(1, Now.AddHours(-3), "first"),
                    Item(2, Now.AddHours(-2), "second"),
                    new NewsItem
                    {
                        Id = 3,
                        Utc = Now.AddHours(-1),
                        Archetype = NewsArchetype.Hoard,
                        Stage = 2,
                        Kind = NewsCandidateKind.Stage,
                        Major = true,
                        Claim = true,
                        Voice = NewsVoice.Business,
                        SourceTag = "IMPR",
                        SourceName = "Imperial Ledger",
                        Headline = "third",
                        Subjects = new[] { "IMPR" },
                        StoryKey = "hoard|IMPR",
                        Score = 0.82,
                        Fact = "treasury share 0.41",
                        Variant = 1,
                    },
                },
            });

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                NewsSnapshotDto news = svc.GetNews(Now);

                Assert.True(news.FilePresent);
                Assert.Null(news.ReadError);
                Assert.Equal(3, news.Seq);
                Assert.Equal(new[] { 3L, 2L, 1L }, news.Items.ConvertAll(i => i.Id).ToArray());

                NewsItemDto top = news.Items[0];
                Assert.Equal("hoard", top.Archetype);
                Assert.Equal("Stage", top.Kind);
                Assert.Equal("Business", top.Voice);
                Assert.Equal("Imperial Ledger", top.Source);
                Assert.True(top.Major);
                Assert.True(top.Claim);
                Assert.Equal(2, top.Stage);
                Assert.Equal("hoard|IMPR", top.StoryKey);
                Assert.Equal(0.82, top.Score);
                Assert.Equal("treasury share 0.41", top.Fact);

                NewsItemDto wire = news.Items[2];
                Assert.Equal("station-taken", wire.Archetype);
                Assert.Equal("Wire", wire.Voice);
                Assert.Equal("Wire", wire.Source);
                Assert.Null(wire.SourceName);
                Assert.Equal(new[] { "IMPR", "UVCO" }, wire.Subjects);
            }
        }

        [Fact]
        public void OnlyOpenStories_AreListed()
        {
            new FactionStore(_dataDir).SaveNews(new NewsDoc
            {
                Version = 1,
                BucketRefillUtc = Now,
                Stories = new List<NewsStoryDoc>
                {
                    new NewsStoryDoc { Key = "hoard|IMPR", Archetype = NewsArchetype.Hoard, Stage = 2,
                                       OpenedUtc = Now.AddDays(-1), Subjects = new[] { "IMPR" } },
                    new NewsStoryDoc { Key = "border|IMPR|UVCO", Archetype = NewsArchetype.Border, Stage = 1,
                                       ClosedUtc = Now.AddHours(-1) },
                    new NewsStoryDoc { Key = "station-taken|IMPR|UVCO", Archetype = NewsArchetype.StationTaken },
                },
            });

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                NewsSnapshotDto news = svc.GetNews(Now);

                NewsStoryDto open = Assert.Single(news.OpenStories);
                Assert.Equal("hoard|IMPR", open.Key);
                Assert.Equal("hoard", open.Archetype);
                Assert.Equal(2, open.Stage);
                Assert.Equal(Now.AddDays(-1), open.OpenedUtc);
            }
        }

        [Fact]
        public void Bucket_IsRefilledToNow_ByTheDesksRule_WithTuningFromTheInstanceDir()
        {
            File.WriteAllText(Path.Combine(_instanceDir, "tuning.json"),
                "{\"NewsBurst\":3.0,\"NewsPerHourMax\":2.0}");
            new FactionStore(_dataDir).SaveNews(new NewsDoc
            {
                Version = 1,
                BucketLevel = -0.5,
                BucketRefillUtc = Now.AddMinutes(-30),
            });

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                NewsSnapshotDto news = svc.GetNews(Now);

                Assert.Equal(3.0, news.BucketCapacity);
                Assert.Equal(2.0, news.BucketPerHour);
                Assert.Equal(-0.5, news.BucketLevel);
                // Half an hour at two an hour adds one token.
                Assert.Equal(0.5, news.BucketLevelNow.Value, 6);
            }
        }

        [Fact]
        public void UnreadableNewsFile_ReportsAReadError_AndAnEmptyList()
        {
            File.WriteAllText(Path.Combine(_dataDir, "news.json"), "{ not json");

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                NewsSnapshotDto news = svc.GetNews(Now);

                Assert.True(news.FilePresent);
                Assert.NotNull(news.ReadError);
                Assert.Empty(news.Items);
            }
        }

        [Fact]
        public void NewsFile_InTheInstanceDirOnly_IsNotRead()
        {
            // State never falls back to the instance directory: a copy there is a stale decoy.
            File.WriteAllText(Path.Combine(_instanceDir, "news.json"),
                "{\"Version\":1,\"Seq\":9,\"Items\":[{\"Id\":9,\"Headline\":\"stale\"}]}");

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                NewsSnapshotDto news = svc.GetNews(Now);

                Assert.False(news.FilePresent);
                Assert.Empty(news.Items);
            }
        }
    }
}
