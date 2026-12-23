using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The eight-hour Discord digest (docs/news-broadcasts.md, Digest).</summary>
    public class NewsDigestTests
    {
        // 01:00 German time: the window opened at 23:00Z and closes at 07:00Z.
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime Slot = new DateTime(2026, 1, 1, 7, 0, 0, DateTimeKind.Utc);

        private readonly WorldModel _world = TestSupport.World(7);
        private readonly List<FactionState> _states = new List<FactionState>();
        private readonly FactionTuning _t = TestSupport.Tuning();
        private NewsDesk _desk = new NewsDesk(new List<INewsDetector>());

        public NewsDigestTests()
        {
            _t.NewsPerHourMax = 100000;
            _t.NewsBurst = 1000;
            foreach (string tag in new[] { "FCTM", "IGSL", "IMPR", "ISBT", "MEMN", "METC", "SPRT", "STCG", "UNGD", "UVCO" })
                _states.Add(new FactionState { Tag = tag, PersonalityId = "default" });
            Assert.Null(At(T0));   // opens the window
        }

        /// <summary>One step at <paramref name="now"/>, and the digest if it is due.</summary>
        private NewsDigest At(DateTime now, params NewsCandidate[] stories)
        {
            _world.UtcNow = now;
            foreach (NewsCandidate c in stories) _desk.Submit(c);
            _desk.Step(_states, _world, _t, new NewsInputs());
            return _desk.TakeDigest(now);
        }

        private static NewsCandidate Of(NewsArchetype a, NewsCandidateKind kind, int stage, params string[] subjects)
        {
            return new NewsCandidate { Archetype = a, Kind = kind, Stage = stage, Subjects = subjects, Magnitude = 0.1 };
        }

        private static NewsCandidate Boom(string a, string b) { return Of(NewsArchetype.TradeTies, NewsCandidateKind.Stage, 1, a, b); }
        private static NewsCandidate Fade(string a, string b) { return Of(NewsArchetype.TradeTies, NewsCandidateKind.Resolved, 1, a, b); }
        private static NewsCandidate Raid(string defender, string raider) { return Of(NewsArchetype.RaidDestroyed, NewsCandidateKind.Event, 0, defender, raider); }

        private static string[] Texts(NewsDigest d) { return d.Lines.Select(l => l.Text).ToArray(); }

        // ---- schedule ----

        [Theory]
        [InlineData("2026-12-23T06:59:59", "2026-12-22T23:00:00", "2026-12-23T07:00:00")]
        [InlineData("2026-12-23T07:00:00", "2026-12-23T07:00:00", "2026-12-23T15:00:00")]
        [InlineData("2026-12-23T22:30:00", "2026-12-23T15:00:00", "2026-12-23T23:00:00")]
        [InlineData("2026-07-01T06:30:00", "2026-07-01T06:00:00", "2026-07-01T14:00:00")]   // summer time
        [InlineData("2026-03-29T03:00:00", "2026-03-28T23:00:00", "2026-03-29T06:00:00")]   // the night it starts
        public void Schedule_IsMidnightEightAndSixteenGermanTime(string now, string slot, string next)
        {
            Assert.Equal(Utc(slot), NewsDigestSchedule.SlotAt(Utc(now)));
            Assert.Equal(Utc(next), NewsDigestSchedule.NextAfter(Utc(now)));
        }

        private static DateTime Utc(string s)
        {
            return DateTime.SpecifyKind(DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
        }

        [Fact]
        public void Take_GivesOneDigestPerSlot_AndAnEmptyWindowHasNoLine()
        {
            Assert.Null(At(T0.AddHours(1), Raid("UNGD", "ISBT")));
            Assert.Null(At(Slot.AddSeconds(-1)));
            NewsDigest d = At(Slot);
            Assert.Equal(Slot, d.SlotUtc);
            Assert.Single(d.Lines);
            Assert.Null(At(Slot.AddMinutes(5)));
            NewsDigest empty = At(Slot.AddHours(8));
            Assert.Empty(empty.Lines);
            Assert.Null(DiscordMessage.Digest(empty));
        }

        // ---- trends ----

        [Fact]
        public void Trade_OnlyTheNetChangeIsTold_AndSharedPartnersMakeOneLine()
        {
            // Open before the window, as told by the previous digest.
            At(T0.AddMinutes(10), Boom("MEMN", "UVCO"), Boom("METC", "UVCO"), Boom("UNGD", "UVCO"), Boom("MEMN", "STCG"));
            At(Slot);

            At(Slot.AddHours(1), Fade("MEMN", "STCG"), Fade("UNGD", "UVCO"));
            At(Slot.AddHours(2), Boom("MEMN", "STCG"), Boom("UNGD", "UVCO"), Boom("MEMN", "UNGD"));
            At(Slot.AddHours(3), Fade("MEMN", "UVCO"), Fade("METC", "UVCO"), Fade("UNGD", "UVCO"), Fade("MEMN", "UNGD"));
            NewsDigest d = At(Slot.AddHours(8));

            Assert.True(d.Items >= 8, "broadcasts " + d.Items);
            Assert.Equal(new[] { "Trade slows between UVCO and three partners: MEMN, METC and UNGD." }, Texts(d));
        }

        [Fact]
        public void Trend_FirstSeenClosing_WasOpenBeforeTheWindow_AndIsTold()
        {
            At(T0.AddHours(1), Of(NewsArchetype.Piracy, NewsCandidateKind.Resolved, 1));
            At(T0.AddHours(2), Of(NewsArchetype.Piracy, NewsCandidateKind.Stage, 1));
            At(T0.AddHours(3), Of(NewsArchetype.Piracy, NewsCandidateKind.Resolved, 1));
            Assert.Single(At(Slot).Lines);
        }

        [Fact]
        public void Trend_ThatOpensAndClosesInsideTheWindow_IsLeftOut_UnlessItMadeABulletin()
        {
            NewsCandidate war = Of(NewsArchetype.Border, NewsCandidateKind.Stage, 3, "IMPR", "UNGD");
            war.Major = true;
            At(T0.AddHours(1), Boom("IMPR", "UNGD"), war);
            At(T0.AddHours(2), Fade("IMPR", "UNGD"), Of(NewsArchetype.Border, NewsCandidateKind.Resolved, 3, "IMPR", "UNGD"));
            NewsDigest d = At(Slot);
            Assert.Single(d.Lines);
            Assert.Equal(_desk.Ring.Last(i => i.Archetype == NewsArchetype.Border).Headline, d.Lines[0].Text);
        }

        // ---- counted events ----

        [Fact]
        public void Raids_AreCountedFromTheEvents_NotFromTheBroadcastsTheDeskWithheld()
        {
            At(T0.AddMinutes(10), Raid("UNGD", "ISBT"), Raid("UNGD", "SPRT"), Raid("MEMN", "FCTM"));
            At(T0.AddHours(1), Raid("UNGD", "ISBT"));   // inside the novelty window: never broadcast
            Assert.Single(_desk.Ring, i => i.StoryKey == "raid-destroyed|UNGD|ISBT");
            NewsDigest d = At(Slot);
            Assert.Equal("UNGD wipes out three raiding forces, two from ISBT and one from SPRT.", d.Lines[0].Text);
            Assert.Equal(_desk.Ring.Single(i => i.StoryKey == "raid-destroyed|MEMN|FCTM").Headline, d.Lines[1].Text);
            Assert.Equal(2, d.Lines.Count);
        }

        [Fact]
        public void Convoys_FromOneVictim_ReadAsOneCount()
        {
            NewsCandidate c = Of(NewsArchetype.ConvoyPlundered, NewsCandidateKind.Event, 0, "ISBT", "UNGD");
            At(T0.AddHours(1), c, Of(NewsArchetype.ConvoyPlundered, NewsCandidateKind.Event, 0, "ISBT", "UNGD"));
            Assert.Equal(new[] { "ISBT plunders two convoys from UNGD." }, Texts(At(Slot)));
        }

        // ---- stations by name ----

        private string Node(string id, string name, string feature, NodeZone zone)
        {
            SpatialNode n = _world.Graph.Add(new Vec3(_world.Graph.Nodes.Count * 100.0, 0, 0), 0.5, id);
            n.DisplayName = name;
            n.FeatureKey = feature;
            n.Zone = zone;
            n.OwnerFactionTag = "SPRT";
            return id;
        }

        private NewsInputs Mutiny(params string[] nodes)
        {
            var inputs = new NewsInputs();
            foreach (string id in nodes)
                inputs.OnResurgence(new ResurgenceEvent { Kind = ResurgenceEventKind.Mutinied, Tag = "SPRT", NodeId = id, PriorOwnerTag = "IGSL", Line = "NODE_MUTINIED" });
            return inputs;
        }

        [Fact]
        public void AMutiny_NamesTheStationAndItsRegion_AndSeveralShareALine()
        {
            _desk = new NewsDesk(new List<INewsDetector> { new ResurgenceStoryDetector() });
            At(T0);
            Node("N1", "Blackwake Haven", "Cauldron Ring", NodeZone.Orbit);
            Node("N2", "Red Lantern", "Agni Orbit", NodeZone.Orbit);

            _world.UtcNow = T0.AddMinutes(10);
            NewsItem item = _desk.Step(_states, _world, _t, Mutiny("N1")).Single();
            Assert.Contains("Blackwake Haven in the Cauldron Ring", item.Headline);
            Assert.Contains("IGSL", item.Headline);
            Assert.Equal(item.Headline, _desk.PreviewDigest(_world.UtcNow).Lines.Single().Text);

            _world.UtcNow = T0.AddMinutes(20);
            _desk.Step(_states, _world, _t, Mutiny("N2"));
            Assert.Equal(new[] { "The crews of Blackwake Haven in the Cauldron Ring and Red Lantern in Agni Orbit mutiny and join SPRT." }, Texts(At(Slot)));
        }

        [Fact]
        public void AStationWithoutANameOfItsOwn_IsNeverNamedByItsNodeId()
        {
            _desk = new NewsDesk(new List<INewsDetector> { new ResurgenceStoryDetector() });
            Node("N9", "N9", "Cauldron Ring", NodeZone.Orbit);
            _world.UtcNow = T0;
            NewsItem item = _desk.Step(_states, _world, _t, Mutiny("N9")).Single();
            Assert.DoesNotContain("N9", item.Headline, StringComparison.Ordinal);
            Assert.Null(NewsPlaces.Station(_world, "missing"));
        }

        // ---- captured stations by name ----

        private IList<NewsItem> Capture(DateTime now, string winner, string loser, params string[] nodes)
        {
            _world.UtcNow = now;
            foreach (string id in nodes)
            {
                _world.Graph.Nodes[id].OwnerFactionTag = winner;
                _world.RecordEvent(FactionEventKind.NodeConquered, winner, loser, id);
            }
            var inputs = new NewsInputs();
            inputs.CapturePending(_world);
            return _desk.Step(_states, _world, _t, inputs);
        }

        private void Holdings(string tag, int count)
        {
            for (int i = 0; i < count; i++)
                _world.Graph.Nodes[Node("H-" + tag + i, null, "Agni Orbit", NodeZone.Orbit)].OwnerFactionTag = tag;
        }

        [Theory]
        [InlineData(5, " from IGSL.")]
        [InlineData(2, ", one of IGSL's last stations.")]
        [InlineData(0, ", IGSL's last station.")]
        public void ACapture_NamesTheStationItsRegionAndTheLoser(int remaining, string end)
        {
            _desk = new NewsDesk(new List<INewsDetector> { new EventStoryDetector() });
            At(T0);
            Holdings("IGSL", remaining);
            Node("N1", "Blackwake Haven", "Cauldron Ring", NodeZone.Orbit);
            NewsItem item = Capture(T0.AddMinutes(10), "SPRT", "IGSL", "N1").Single();
            Assert.EndsWith("Blackwake Haven in the Cauldron Ring" + end, item.Headline);
            Assert.Contains("SPRT", item.Headline);
        }

        [Fact]
        public void ACapture_OfAStationWithoutAName_KeepsThePlainWording()
        {
            _desk = new NewsDesk(new List<INewsDetector> { new EventStoryDetector() });
            At(T0);
            Holdings("IGSL", 5);
            Node("N9", "N9", "Cauldron Ring", NodeZone.Orbit);
            NewsItem item = Capture(T0.AddMinutes(10), "SPRT", "IGSL", "N9").Single();
            Assert.Contains("a station held by IGSL", item.Headline);
            Assert.DoesNotContain("N9", item.Headline, StringComparison.Ordinal);
        }

        [Fact]
        public void Captures_MergedInTheQueue_KeepEveryName()
        {
            _desk = new NewsDesk(new List<INewsDetector> { new EventStoryDetector() });
            At(T0);
            Holdings("IGSL", 5);
            Node("N1", "Blackwake Haven", "Cauldron Ring", NodeZone.Orbit);
            Node("N2", "Red Lantern", "Agni Orbit", NodeZone.Orbit);
            NewsItem item = Capture(T0.AddMinutes(10), "SPRT", "IGSL", "N1", "N2").Single();
            Assert.EndsWith("two stations from IGSL: Blackwake Haven in the Cauldron Ring and Red Lantern in Agni Orbit.", item.Headline);
        }

        [Fact]
        public void Captures_ShareADigestLine_PerLoser_AndAStationTakenTwiceIsOne()
        {
            _desk = new NewsDesk(new List<INewsDetector> { new EventStoryDetector() });
            At(T0);
            Holdings("IGSL", 5);
            Holdings("UVCO", 5);
            Node("N1", "Blackwake Haven", "Cauldron Ring", NodeZone.Orbit);
            Node("N2", "Red Lantern", "Agni Orbit", NodeZone.Orbit);
            Node("N3", "Farport", "Agni Orbit", NodeZone.Orbit);
            Capture(T0.AddMinutes(10), "SPRT", "IGSL", "N1");
            Capture(T0.AddMinutes(30), "SPRT", "IGSL", "N1", "N2");
            Capture(T0.AddMinutes(50), "SPRT", "UVCO", "N3");
            Assert.Equal(new[] { "SPRT seizes three stations: Blackwake Haven in the Cauldron Ring and Red Lantern in Agni Orbit from IGSL; Farport in Agni Orbit from UVCO." },
                Texts(At(Slot)));
        }

        // ---- persistence and preview ----

        [Fact]
        public void ARestart_NeitherRepeatsNorLosesADigest()
        {
            At(T0.AddMinutes(10), Boom("MEMN", "STCG"));
            At(Slot);
            At(Slot.AddHours(1), Raid("UNGD", "ISBT"), Raid("UNGD", "ISBT"), Fade("MEMN", "STCG"));

            string json = JsonConvert.SerializeObject(_desk.ToDoc());
            _desk = new NewsDesk(new List<INewsDetector>());
            _desk.Load(JsonConvert.DeserializeObject<NewsDoc>(json), _t);
            Assert.Null(_desk.TakeDigest(Slot.AddHours(2)));

            // The server was down over the slot; the digest goes out when it is back.
            NewsDigest late = At(Slot.AddHours(9));
            Assert.Equal(Slot.AddHours(8), late.SlotUtc);
            Assert.Equal(2, late.Lines.Count);
            Assert.Equal("UNGD wipes out two raiding forces from ISBT.", late.Lines[0].Text);

            string after = JsonConvert.SerializeObject(_desk.ToDoc());
            _desk = new NewsDesk(new List<INewsDetector>());
            _desk.Load(JsonConvert.DeserializeObject<NewsDoc>(after), _t);
            Assert.Null(At(Slot.AddHours(10)));
        }

        [Fact]
        public void AFileWithoutADigest_OpensAWindow_AndTellsNothingAlreadyPosted()
        {
            At(T0.AddMinutes(10), Boom("MEMN", "STCG"), Raid("UNGD", "ISBT"));
            NewsDoc doc = _desk.ToDoc();
            doc.Digest = null;
            _desk = new NewsDesk(new List<INewsDetector>());
            _desk.Load(doc, _t);
            Assert.Null(_desk.TakeDigest(T0.AddHours(1)));
            Assert.Empty(At(Slot).Lines);
        }

        [Fact]
        public void Preview_ChangesNothing()
        {
            At(T0.AddHours(1), Raid("UNGD", "ISBT"));
            long before = _desk.Digest.Revision;
            Assert.Single(_desk.PreviewDigest(T0.AddHours(2)).Lines);
            Assert.Contains("next 2026-01-01 07:00Z (08:00 German time)", NewsReport.DescribeDigest(_desk, T0.AddHours(2)));
            Assert.Equal(before, _desk.Digest.Revision);
            Assert.Single(At(Slot).Lines);
        }

        // ---- wording for Discord ----

        [Fact]
        public void Digest_PutsMajorNewsFirst_AndCutsWholeLinesAtTheLimit()
        {
            NewsCandidate fallen = Of(NewsArchetype.FactionFallen, NewsCandidateKind.Event, 0, "IMPR");
            fallen.Major = true;
            At(T0.AddHours(1), Raid("UNGD", "ISBT"), fallen);
            NewsDigest d = At(Slot);
            Assert.True(d.Lines[0].Major);
            Assert.StartsWith("**System news**\n- ", DiscordMessage.Digest(d), StringComparison.Ordinal);

            for (int i = 0; i < 100; i++) d.Lines.Add(new NewsDigestLine { Text = new string('x', 90) });
            string text = DiscordMessage.Digest(d);
            Assert.True(text.Length <= DiscordMessage.MaxContent);
            Assert.EndsWith(new string('x', 90), text, StringComparison.Ordinal);
        }
    }
}
