using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The news desk: determinism, observer purity, budget, novelty, disclosure, templates and
    /// persistence (docs/news-broadcasts.md, Testing).</summary>
    public class NewsDeskTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Beat = TimeSpan.FromMinutes(5);

        // ---- helpers ----

        private static WorldModel World(out List<FactionState> states, int nodesEach, params string[] tags)
        {
            WorldModel world = TestSupport.World(7);
            world.UtcNow = T0;
            states = new List<FactionState>();
            for (int f = 0; f < tags.Length; f++)
            {
                for (int i = 0; i < nodesEach; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 100.0 + i * 10.0, 0, 0), 0.5, "N-" + tags[f] + "-" + i);
                    n.OwnerFactionTag = tags[f];
                    n.HoldStrength = 0.8;
                }
                world.SetTreasury(tags[f], 100000);
                states.Add(new FactionState { Tag = tags[f], PersonalityId = "default", RngSeed = 11 + f });
            }
            return world;
        }

        private static string Take(WorldModel world, string winner, string loser)
        {
            SpatialNode n = world.Graph.OwnedBy(loser).OrderBy(x => x.Id, StringComparer.Ordinal).FirstOrDefault();
            if (n == null) return null;
            n.OwnerFactionTag = winner;
            world.RecordEvent(FactionEventKind.NodeConquered, winner, loser, n.Id);
            return n.Id;
        }

        private static NewsCandidate Raid(string defender, string raider)
        {
            return new NewsCandidate
            {
                Archetype = NewsArchetype.RaidDestroyed, Kind = NewsCandidateKind.Event,
                Subjects = new[] { defender, raider }, Magnitude = 0.8,
            };
        }

        private static NewsCandidate StationTaken(string winner, string loser, double magnitude)
        {
            return new NewsCandidate
            {
                Archetype = NewsArchetype.StationTaken, Kind = NewsCandidateKind.Event,
                Subjects = new[] { winner, loser }, Magnitude = magnitude,
            }.WithSlot("holding", "a station held by " + loser);
        }

        /// <summary>
        /// A scripted two days: conquests, a truce breach, a destroyed raid, plunder, the pirates routed
        /// and returning, a station turning, a mutiny and a faction falling. Returns every publication as
        /// <c>id|utc|key|headline</c>.
        /// </summary>
        private static List<string> RunScript()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 4, "ALFA", "BRAV", "CHAR", "DELT", "SPRT");
            FactionTuning t = TestSupport.Tuning();
            var desk = new NewsDesk();
            var inputs = new NewsInputs();
            var lines = new List<string>();
            string[] pairs = { "ALFA", "CHAR", "CHAR", "DELT", "DELT", "ALFA" };

            for (int step = 0; step < 576; step++)
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Beat.Ticks * step);
                if (step == 3) Take(world, "ALFA", "BRAV");
                if (step == 10) world.RecordEvent(FactionEventKind.TruceBreach, "CHAR", "DELT", "N-DELT-0");
                if (step == 20) world.RecordEvent(FactionEventKind.RaidRepelled, "DELT", "ALFA", "N-ALFA-0", 3, 1.0);
                if (step == 30) world.RecordEvent(FactionEventKind.ConvoyLooted, "ALFA", "CHAR", null, 500000);
                if (step >= 40 && step < 44) Take(world, "DELT", "SPRT");
                if (step == 45) inputs.OnResurgence(new ResurgenceEvent { Kind = ResurgenceEventKind.Routed, Tag = "SPRT", Line = "FACTION_ROUTED SPRT" });
                if (step == 200)
                {
                    world.Graph.Nodes["N-CHAR-3"].OwnerFactionTag = "SPRT";
                    inputs.OnResurgence(new ResurgenceEvent { Kind = ResurgenceEventKind.Mutinied, Tag = "SPRT", NodeId = "N-CHAR-3", PriorOwnerTag = "CHAR", Line = "MUTINY" });
                    inputs.OnResurgence(new ResurgenceEvent { Kind = ResurgenceEventKind.Resurged, Tag = "SPRT", NodeId = "N-CHAR-3", Line = "FACTION_RESURGED SPRT" });
                }
                if (step == 230) inputs.OnResurgence(new ResurgenceEvent { Kind = ResurgenceEventKind.TurnedPirate, Tag = "SPRT", NodeId = "N-X", PriorOwnerTag = "ALFA", Line = "TURNED" });
                if (step >= 300 && step < 303) Take(world, "ALFA", "BRAV");
                if (step == 304) inputs.OnConquered("BRAV");
                if (step > 320 && step % 25 == 0)
                {
                    int p = (step / 25) % 3;
                    Take(world, pairs[2 * p], pairs[2 * p + 1]);
                }

                inputs.CapturePending(world);
                FactionEventLog.Drain(states, world, t.RecentEventCap);
                foreach (NewsItem item in desk.Step(states, world, t, inputs))
                    lines.Add(item.Id + "|" + item.Utc.ToString("o") + "|" + item.StoryKey + "|" + item.Headline);
            }
            return lines;
        }

        // ---- determinism ----

        [Fact]
        public void Determinism_TheSameScriptTwiceGivesTheSameIdsKeysAndText()
        {
            List<string> a = RunScript();
            List<string> b = RunScript();
            Assert.NotEmpty(a);
            Assert.Equal(a, b);
        }

        /// <summary>The same stream in every process: a fixed digest of the scripted run. A per-process
        /// hash anywhere in the path (string.GetHashCode on net9) moves it on the next run.</summary>
        [Fact]
        public void Determinism_TheScriptMatchesAFixedDigestAcrossProcesses()
        {
            List<string> lines = RunScript();
            int digest = WorldRecipe.StableHash(string.Join("\n", lines));
            Assert.True(digest == ScriptDigest, "digest " + digest + " over " + lines.Count + " lines:\n" + string.Join("\n", lines));
        }

        private const int ScriptDigest = 1991254828;

        [Fact]
        public void Script_CoversEveryEventStoryAndCreditsTheRoutAndTheFall()
        {
            List<string> lines = RunScript();
            string all = string.Join("\n", lines);
            foreach (string key in new[]
            {
                "|station-taken|ALFA|BRAV|", "|truce-broken|CHAR|DELT|", "|raid-destroyed|ALFA|DELT|",
                "|convoy-plundered|ALFA|CHAR|", "|pirates-routed|DELT|SPRT|", "|pirates-return|SPRT|",
                "|station-turned|SPRT|CHAR|", "|station-turned|SPRT|ALFA|", "|faction-fallen|BRAV|ALFA|",
            })
                Assert.Contains(key, all);
        }

        // ---- observer purity ----

        /// <summary>A world run with and without the desk ends identical: the same decisions, ledgers,
        /// ownership, relations and rings.</summary>
        [Fact]
        public void ObserverPurity_TheDeskChangesNothingItWatches()
        {
            string without = PurityRun(false);
            string with = PurityRun(true);
            Assert.Equal(without, with);
        }

        private static string PurityRun(bool attachDesk)
        {
            List<FactionState> states;
            WorldModel world = World(out states, 4, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            Dictionary<string, Personality> ps = Personalities.All();
            string[] persIds = { "raider", "mercantile", "settler" };
            for (int i = 0; i < states.Count; i++) states[i].PersonalityId = persIds[i];
            var brain = new FactionBrain();
            NewsDesk desk = attachDesk ? new NewsDesk() : null;
            NewsInputs inputs = attachDesk ? new NewsInputs() : null;
            var sb = new StringBuilder();

            for (int tick = 1; tick <= 240; tick++)
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Beat.Ticks * tick);
                world.AccrueIncome();
                foreach (FactionState st in states)
                {
                    if (FactionLifecycle.IsDormant(st, world.UtcNow)) continue;
                    Personality p = ps[st.PersonalityId];
                    Decision d = brain.Think(st, p, world, new SeededRandom(st.RngSeed + tick), t);
                    sb.Append(tick).Append(' ').Append(st.Tag).Append(' ').Append(d.Intent.Kind).Append(' ').Append(d.Intent.TargetNodeId).Append('\n');
                    switch (d.Intent.Kind)
                    {
                        case ActionKind.Claim: world.Claim(st.Tag, d.Intent.TargetNodeId); break;
                        case ActionKind.Reinforce: world.Reinforce(st.Tag, d.Intent.TargetNodeId); break;
                        case ActionKind.Raid: world.Raid(st.Tag, d.Intent.TargetNodeId); break;
                        case ActionKind.Expand: world.ExpandFrom(st.Tag, d.Intent.TargetNodeId); break;
                    }
                }
                if (tick % 30 == 0) Take(world, "ALFA", "CHAR");
                if (tick % 45 == 0) world.RecordEvent(FactionEventKind.RaidRepelled, "BRAV", "ALFA", null, 2, 1.0);

                foreach (FactionState st in states) { Diplomacy.AccrueFatigue(st, world, t); }
                Diplomacy.ApplyIncidents(states, world, t);
                if (attachDesk) inputs.CapturePending(world);
                FactionEventLog.Drain(states, world, t.RecentEventCap);
                if (attachDesk) FactionLifecycle.Step(states, world, t, inputs.OnConquered, inputs.OnResurgence, null);
                else FactionLifecycle.Step(states, world, t, null, null, null);
                world.DecayInfluence(0.01);
                if (attachDesk) desk.Step(states, world, t, inputs);
            }

            if (attachDesk) Assert.True(desk.Stats.Published > 0, "the desk published nothing, so the run proves nothing");
            foreach (FactionState st in states)
            {
                sb.Append(st.Tag).Append(" treasury=").Append(world.GetTreasury(st.Tag))
                  .Append(" events=").Append(st.RecentEvents.Count).Append(" rev=").Append(st.EventsRevision)
                  .Append(" dormant=").Append(st.DormantUntilUtc.Ticks);
                foreach (var kv in st.Relations.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value.ToString("R"));
                sb.Append('\n');
            }
            foreach (SpatialNode n in world.Graph.Nodes.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
                sb.Append(n.Id).Append(' ').Append(n.OwnerFactionTag).Append(' ').Append(n.HoldStrength.ToString("R")).Append('\n');
            sb.Append("pending=").Append(world.PendingEvents.Count);
            return sb.ToString();
        }

        // ---- budget ----

        [Fact]
        public void Budget_ABurstPublishesTheBurstAtOnceAndTheRefillAfter_TheRestExpire()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            var desk = new NewsDesk(new List<INewsDetector>());
            const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
            for (int i = 0; i < 20; i++) desk.Submit(Raid("D" + letters[i], "R" + letters[i]));

            int atOnce = desk.Step(states, world, t, new NewsInputs()).Count;
            Assert.Equal((int)t.NewsBurst, atOnce);

            int total = atOnce;
            for (int step = 1; step <= 12; step++)
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Beat.Ticks * step);
                total += desk.Step(states, world, t, new NewsInputs()).Count;
            }
            Assert.True(total <= t.NewsBurst + t.NewsPerHourMax, "published " + total + " inside the hour");
            Assert.True(total > atOnce, "the refill published nothing");
            Assert.Equal(0, desk.QueueCount);
            Assert.Equal(20, desk.Stats.Published + desk.Stats.Expired + desk.Stats.Dropped);
            Assert.True(desk.Stats.Expired > 0);
        }

        [Fact]
        public void Budget_AMajorBorrowsOneTokenAheadOnceAnHour()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            var desk = new NewsDesk(new List<INewsDetector>());
            desk.Submit(Raid("DA", "RA"));
            desk.Submit(Raid("DB", "RB"));
            Assert.Equal(2, desk.Step(states, world, t, new NewsInputs()).Count);

            world.UtcNow = T0 + Beat;   // refill 1/3 of a token: not enough
            NewsCandidate major = Raid("DC", "RC");
            major.Major = true;
            desk.Submit(major);
            IList<NewsItem> borrowed = desk.Step(states, world, t, new NewsInputs());
            Assert.Single(borrowed);
            Assert.True(borrowed[0].Major);
            Assert.Equal(1, desk.Stats.Borrowed);

            world.UtcNow = T0 + Beat + Beat;
            NewsCandidate second = Raid("DD", "RD");
            second.Major = true;
            desk.Submit(second);
            Assert.Empty(desk.Step(states, world, t, new NewsInputs()));
            Assert.Equal(1, desk.Stats.Borrowed);
        }

        // ---- novelty ----

        [Fact]
        public void Novelty_EightStationsTakenDoNotCrowdOutTheHoardStory()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            var desk = new NewsDesk(new List<INewsDetector>());
            for (int i = 0; i < 8; i++) desk.Submit(StationTaken("ALFA", "V" + "ABCDEFGH"[i], 0.9));
            desk.Submit(new NewsCandidate
            {
                Archetype = NewsArchetype.Hoard, Kind = NewsCandidateKind.Stage, Stage = 2,
                Subjects = new[] { "IGSL" }, Magnitude = 0.5,
            }.WithSlot("shareWord", "a commanding share"));

            var published = new List<NewsItem>();
            for (int step = 0; step <= 12; step++)
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Beat.Ticks * step);
                published.AddRange(desk.Step(states, world, t, new NewsInputs()));
            }
            Assert.Contains(published, i => i.Archetype == NewsArchetype.Hoard);
            Assert.True(published.Count(i => i.Archetype == NewsArchetype.StationTaken) < 8);
        }

        // ---- disclosure ----

        /// <summary>Every headline the detectors can produce, from a world whose tags, node ids and
        /// amounts are sentinels: no digit, no node id, no tag the item does not name as a subject.</summary>
        [Fact]
        public void Disclosure_HeadlinesCarryNoFigureNoNodeAndNoUnnamedFaction()
        {
            List<FactionState> states;
            string[] tags = { "ALFA", "BRAV", "CHAR", "DELT", "SPRT", "ECHO" };
            WorldModel world = World(out states, 3, tags);
            FactionTuning t = TestSupport.Tuning();
            t.NewsPerHourMax = 100000;
            t.NewsBurst = 1000;
            var desk = new NewsDesk();
            var inputs = new NewsInputs();
            const string Node = "NODE-SENTINEL-XQ";
            const long Amount = 987654321;

            world.RecordEvent(FactionEventKind.NodeConquered, "ALFA", "BRAV", Node, Amount, 0.75);
            world.RecordEvent(FactionEventKind.TruceBreach, "CHAR", "DELT", Node, Amount);
            world.RecordEvent(FactionEventKind.RaidRepelled, "DELT", "ALFA", Node, Amount, 1.0);
            world.RecordEvent(FactionEventKind.ConvoyLooted, "ALFA", "CHAR", Node, Amount);
            world.RecordEvent(FactionEventKind.NodeConquered, "ECHO", "SPRT", Node, Amount);
            inputs.CapturePending(world);
            foreach (ResurgenceEventKind k in Enum.GetValues(typeof(ResurgenceEventKind)))
                inputs.OnResurgence(new ResurgenceEvent { Kind = k, Tag = "SPRT", NodeId = Node, PriorOwnerTag = "CHAR", Line = Node + " " + Amount });
            inputs.OnResurgence(new ResurgenceEvent { Kind = ResurgenceEventKind.TurnedPirate, Tag = "SPRT", NodeId = Node, Line = Node });
            inputs.OnConquered("BRAV");
            inputs.OnConquered("DELT");

            List<NewsItem> items = desk.Step(states, world, t, inputs).ToList();
            Assert.True(items.Count >= 11, "published " + items.Count);
            var digits = new Regex("[0-9]");
            foreach (NewsItem item in items)
            {
                Assert.False(digits.IsMatch(item.Headline), item.Headline);
                Assert.DoesNotContain(Node, item.Headline, StringComparison.Ordinal);
                foreach (string tag in tags)
                    if (item.Headline.IndexOf(tag, StringComparison.Ordinal) >= 0)
                        Assert.Contains(tag, item.Subjects);
            }
        }

        // ---- templates ----

        private static readonly string[] KnownSlots =
            new[] { "holding", "station", "taken", "stations", "shareWord", "adverb", "AgeBand", "count", "rank", "policy", ShockStories.CommoditySlot }.Concat(NewsVoices.SlotNames).ToArray();

        [Fact]
        public void Templates_NoIndefiniteArticleStandsBeforeAFactionTag()
        {
            // "a {B}" reads "a IMPR" or "an SPRT" depending on how a tag is spoken; templates word around it.
            var article = new System.Text.RegularExpressions.Regex(@"\b[Aa]n? \{[A-Z]\}");
            foreach (NewsTemplateRow row in NewsTemplates.All)
                foreach (string v in row.Variants)
                    Assert.False(article.IsMatch(v), "article before a tag slot: " + v);
        }

        [Fact]
        public void Templates_EveryCellHasAWireRowAndEverySlotResolves()
        {
            var cells = new HashSet<string>();
            foreach (NewsTemplateRow row in NewsTemplates.All)
            {
                Assert.NotEmpty(row.Variants);
                cells.Add(row.Archetype + "/" + row.Stage + "/" + row.Kind + "/" + row.MomentumClass + "/" + row.Arity);
                var c = new NewsCandidate
                {
                    Archetype = row.Archetype, Stage = row.Stage, Kind = row.Kind, MomentumClass = row.MomentumClass,
                    Subjects = new[] { "AAAA", "BBBB", "CCCC" }.Take(row.Arity).ToArray(),
                };
                foreach (string s in KnownSlots) c.WithSlot(s, "word");
                foreach (string v in row.Variants)
                {
                    foreach (string slot in NewsTemplates.SlotNames(v))
                    {
                        bool subject = slot.Length == 1 && slot[0] >= 'A' && slot[0] < 'A' + row.Arity;
                        Assert.True(subject || KnownSlots.Contains(slot), "slot {" + slot + "} in \"" + v + "\"");
                    }
                    string unresolved;
                    Assert.True(NewsTemplates.Render(v, c, out unresolved) != null, "\"" + v + "\" leaves {" + unresolved + "}");
                }
            }
            foreach (string cell in cells)
            {
                Assert.Contains(NewsTemplates.All, r => r.Voice == NewsVoice.Wire
                    && (r.Archetype + "/" + r.Stage + "/" + r.Kind + "/" + r.MomentumClass + "/" + r.Arity) == cell);
            }
        }

        [Theory]
        [InlineData(NewsArchetype.StationTaken, 0, 2)]
        [InlineData(NewsArchetype.FactionFallen, 0, 1)]
        [InlineData(NewsArchetype.FactionFallen, 0, 2)]
        [InlineData(NewsArchetype.PiratesRouted, 0, 1)]
        [InlineData(NewsArchetype.PiratesRouted, 0, 2)]
        [InlineData(NewsArchetype.PiratesReturn, 0, 1)]
        [InlineData(NewsArchetype.StationTurned, 1, 1)]
        [InlineData(NewsArchetype.StationTurned, 1, 2)]
        [InlineData(NewsArchetype.StationTurned, 2, 1)]
        [InlineData(NewsArchetype.StationTurned, 2, 2)]
        [InlineData(NewsArchetype.TruceBroken, 0, 2)]
        [InlineData(NewsArchetype.RaidDestroyed, 0, 2)]
        [InlineData(NewsArchetype.ConvoyPlundered, 0, 2)]
        public void Templates_EveryEventStoryADetectorMakesHasAWireRow(NewsArchetype a, int stage, int arity)
        {
            var c = new NewsCandidate { Archetype = a, Stage = stage, Kind = NewsCandidateKind.Event, Subjects = new string[arity] };
            Assert.NotNull(NewsTemplates.Find(c, NewsVoice.Wire));
        }

        [Fact]
        public void Templates_TheVariantIsStableAndSkipsTheOneUsedLast()
        {
            int a = NewsTemplates.ChooseVariant("station-taken|ALFA|BRAV", 0, 17, 4, -1);
            Assert.Equal(a, NewsTemplates.ChooseVariant("station-taken|ALFA|BRAV", 0, 17, 4, -1));
            Assert.NotEqual(a, NewsTemplates.ChooseVariant("station-taken|ALFA|BRAV", 0, 17, 4, a));
            Assert.Equal(0, NewsTemplates.ChooseVariant("x", 0, 1, 1, 0));
        }

        [Fact]
        public void StoryKey_SortsTheSubjectsOnlyForASymmetricArchetype()
        {
            Assert.Equal("border|IMPR|UVCO", NewsArchetypes.StoryKey(NewsArchetype.Border, new[] { "UVCO", "IMPR" }));
            Assert.Equal("station-taken|UVCO|IMPR", NewsArchetypes.StoryKey(NewsArchetype.StationTaken, new[] { "UVCO", "IMPR" }));
        }

        // ---- ring ----

        [Fact]
        public void Ring_KeepsTheCapAndEvictsMajorsLast()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            t.NewsRingCap = 4;
            t.NewsPerHourMax = 100000;
            t.NewsBurst = 1000;
            var desk = new NewsDesk(new List<INewsDetector>());
            NewsCandidate major = Raid("DZ", "RZ");
            major.Major = true;
            desk.Submit(major);
            desk.Step(states, world, t, new NewsInputs());
            for (int i = 0; i < 6; i++)
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Beat.Ticks * (i + 1));
                desk.Submit(Raid("D" + "ABCDEF"[i], "R" + "ABCDEF"[i]));
                desk.Step(states, world, t, new NewsInputs());
            }
            Assert.Equal(4, desk.Ring.Count);
            Assert.Contains(desk.Ring, i => i.Major);
            List<NewsItem> newest = desk.NewestFirst();
            Assert.True(newest[0].Id > newest[newest.Count - 1].Id);
            Assert.Equal(desk.Seq, newest[0].Id);
        }

        // ---- persistence ----

        [Fact]
        public void Persistence_RoundTripsTheRingStoriesAndBucket_AndOmitsWhatIsEmpty()
        {
            string dir = Path.Combine(Path.GetTempPath(), "factions-news-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FactionStore(dir);
                Assert.Null(store.LoadNews());

                List<FactionState> states;
                WorldModel world = World(out states, 1, "ALFA");
                FactionTuning t = TestSupport.Tuning();
                var empty = new NewsDesk(new List<INewsDetector>());
                empty.Step(states, world, t, new NewsInputs());
                string emptyJson = JsonConvert.SerializeObject(empty.ToDoc(), new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
                Assert.DoesNotContain("Items", emptyJson);
                Assert.DoesNotContain("Stories", emptyJson);
                Assert.DoesNotContain("LastBorrowUtc", emptyJson);

                var desk = new NewsDesk(new List<INewsDetector>());
                desk.Submit(Raid("DA", "RA"));
                desk.Step(states, world, t, new NewsInputs());
                store.SaveNews(desk.ToDoc());
                string json = File.ReadAllText(store.NewsPath);
                Assert.DoesNotContain("\"Claim\"", json);
                Assert.DoesNotContain("MomentumAtOpen", json);
                Assert.DoesNotContain("\"LastVariant\": -1", json);

                var reloaded = new NewsDesk(new List<INewsDetector>());
                reloaded.Load(store.LoadNews(), t);
                Assert.Equal(desk.Seq, reloaded.Seq);
                Assert.Equal(desk.Revision, reloaded.Revision);
                Assert.Equal(desk.Ring.Select(i => i.Headline), reloaded.Ring.Select(i => i.Headline));
                Assert.Equal(desk.Budget.Level, reloaded.Budget.Level, 9);
                NewsStoryDoc story = reloaded.Stories.Get("raid-destroyed|DA|RA");
                Assert.NotNull(story);
                Assert.Equal(desk.Ring[0].Variant, story.LastVariant);

                // Restart: nothing in the inputs, nothing republished; the next id continues the sequence.
                world.UtcNow = T0 + TimeSpan.FromHours(1);
                Assert.Empty(reloaded.Step(states, world, t, new NewsInputs()));
                world.UtcNow += Beat;
                reloaded.Submit(Raid("DB", "RB"));
                Assert.Equal(desk.Seq + 1, reloaded.Step(states, world, t, new NewsInputs())[0].Id);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Persistence_AnOlderOrPartialFileLoads_AndAStoryDocDefaultsItsVariant()
        {
            NewsDoc doc = JsonConvert.DeserializeObject<NewsDoc>("{\"Seq\":3,\"Stories\":[{\"Key\":\"hoard|IGSL\",\"Archetype\":10,\"Stage\":2}]}");
            FactionTuning t = TestSupport.Tuning();
            var desk = new NewsDesk(new List<INewsDetector>());
            desk.Load(doc, t);
            Assert.Equal(3, desk.Seq);
            Assert.Null(desk.Budget);   // no bucket stamp: starts full at the first step
            NewsStoryDoc s = desk.Stories.Get("hoard|IGSL");
            Assert.Equal(-1, s.LastVariant);
            Assert.True(s.IsOpen);

            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            desk.Step(states, world, t, new NewsInputs());
            Assert.Equal(NewsBudget.Capacity(t), desk.Budget.Level, 9);
        }

        [Fact]
        public void Stories_ForgetClosedOnesAfterTheNoveltyWindowButKeepAPendingClaim()
        {
            var stories = new NewsStories();
            NewsStoryDoc closed = stories.GetOrAdd("station-taken|A|B", NewsArchetype.StationTaken, new[] { "A", "B" });
            closed.ClosedUtc = T0;
            NewsStoryDoc claim = stories.GetOrAdd("pirates-routed|A|SPRT", NewsArchetype.PiratesRouted, new[] { "A", "SPRT" });
            claim.ClosedUtc = T0;
            claim.ContradictionCondition = "SPRT holds a station";
            stories.NoteStage("hoard|IGSL", NewsArchetype.Hoard, new[] { "IGSL" }, 1, T0, 0.2);

            stories.Prune(T0.AddHours(7), 6.0);
            Assert.Null(stories.Get("station-taken|A|B"));
            Assert.NotNull(stories.Get("pirates-routed|A|SPRT"));
            NewsStoryDoc hoard = stories.Get("hoard|IGSL");
            Assert.True(hoard.IsOpen);
            Assert.Equal(T0, hoard.OpenedUtc);
            Assert.Equal(0.2, hoard.MomentumAtOpen.Value);
        }

        // ---- inputs and credit ----

        [Fact]
        public void Inputs_ACaptureBeforeTheDrainKeepsWhatTheDrainClears()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV");
            FactionTuning t = TestSupport.Tuning();
            var inputs = new NewsInputs();
            Take(world, "ALFA", "BRAV");
            inputs.CapturePending(world);
            FactionEventLog.Drain(states, world, t.RecentEventCap);
            Assert.Empty(world.PendingEvents);

            var desk = new NewsDesk();
            IList<NewsItem> items = desk.Step(states, world, t, inputs);
            NewsItem item = Assert.Single(items);
            Assert.Equal("station-taken|ALFA|BRAV", item.StoryKey);
            Assert.True(item.Major);   // BRAV lost half its stations
            Assert.Contains("BRAV", item.Headline);
            Assert.True(inputs.IsEmpty);
        }

        [Fact]
        public void Trace_IsSilentByDefaultAndNamesEveryRejectionWhenSet()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            var desk = new NewsDesk(new List<INewsDetector>());
            var lines = new List<string>();
            desk.Trace = lines.Add;
            for (int i = 0; i < 3; i++) desk.Submit(Raid("D" + i, "R" + i));
            desk.Step(states, world, t, new NewsInputs());
            world.UtcNow = T0 + TimeSpan.FromMinutes(31);
            desk.Step(states, world, t, new NewsInputs());
            Assert.Contains(lines, l => l.StartsWith("NEWS_CANDIDATE", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("NEWS_REJECTED", StringComparison.Ordinal) && l.Contains("reason=expired"));
        }
    }
}
