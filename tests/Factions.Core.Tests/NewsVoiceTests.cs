using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>News voices: derivation from personality, speaker selection, overrides from
    /// <c>news_voices.json</c>, and claims with their contradiction (docs/news-broadcasts.md, Voice and
    /// Spin is allowed; fabrication is not).</summary>
    public class NewsVoiceTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Beat = TimeSpan.FromMinutes(5);

        // ---- helpers ----

        /// <summary>A world of the given factions, <paramref name="nodesEach"/> stations apiece. Each
        /// spec is <c>TAG</c> or <c>TAG:personality</c>.</summary>
        private static WorldModel World(out List<FactionState> states, int nodesEach, params string[] specs)
        {
            WorldModel world = TestSupport.World(7);
            world.UtcNow = T0;
            states = new List<FactionState>();
            for (int f = 0; f < specs.Length; f++)
            {
                string[] parts = specs[f].Split(':');
                string tag = parts[0];
                for (int i = 0; i < nodesEach; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 100.0 + i * 10.0, 0, 0), 0.5, "N-" + tag + "-" + i);
                    n.OwnerFactionTag = tag;
                    n.HoldStrength = 0.8;
                }
                world.SetTreasury(tag, 100000);
                states.Add(new FactionState { Tag = tag, PersonalityId = parts.Length > 1 ? parts[1] : "default", RngSeed = 11 + f });
            }
            return world;
        }

        private static NewsContext Ctx(List<FactionState> states, WorldModel world)
        {
            return new NewsContext
            {
                States = states, World = world, Tuning = TestSupport.Tuning(), Inputs = new NewsInputs(),
                Stories = new NewsStories(), Tallies = new NewsTallies(), Now = world.UtcNow, IsBeat = true,
            };
        }

        private static FactionTuning OpenTuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.NewsPerHourMax = 100000;
            t.NewsBurst = 1000;
            return t;
        }

        private static NewsCandidate StationTaken(string winner, string loser)
        {
            return new NewsCandidate
            {
                Archetype = NewsArchetype.StationTaken, Kind = NewsCandidateKind.Event,
                Subjects = new[] { winner, loser }, Magnitude = 0.8,
                StoryKey = NewsArchetypes.StoryKey(NewsArchetype.StationTaken, new[] { winner, loser }),
            }.WithSlot("holding", "a station held by " + loser);
        }

        private static NewsCandidate Routed(string victor, string pirates)
        {
            return new NewsCandidate
            {
                Archetype = NewsArchetype.PiratesRouted, Kind = NewsCandidateKind.Event,
                Subjects = new[] { victor, pirates }, Magnitude = 1.0, Major = true,
                StoryKey = NewsArchetypes.StoryKey(NewsArchetype.PiratesRouted, new[] { victor, pirates }),
            };
        }

        private static NewsCandidate Hoard(string hoarder, int stage)
        {
            return new NewsCandidate
            {
                Archetype = NewsArchetype.Hoard, Kind = NewsCandidateKind.Stage, Stage = stage,
                Subjects = new[] { hoarder }, Magnitude = 0.8,
                StoryKey = NewsArchetypes.StoryKey(NewsArchetype.Hoard, new[] { hoarder }),
            };
        }

        private static NewsCandidate Border(string a, string b, int stage)
        {
            return new NewsCandidate
            {
                Archetype = NewsArchetype.Border, Kind = NewsCandidateKind.Stage, Stage = stage,
                Subjects = new[] { a, b }, Magnitude = 0.8,
                StoryKey = NewsArchetypes.StoryKey(NewsArchetype.Border, new[] { a, b }),
            };
        }

        /// <summary>The first sequence number at or after <paramref name="from"/> on which a single
        /// occurrence of <paramref name="key"/> is voiced (or, with <paramref name="voiced"/> false,
        /// left to the wire).</summary>
        private static long SequenceWhere(string key, bool voiced, long from = 1)
        {
            for (long s = from; s < from + 1000; s++)
                if (NewsVoiceSelector.Speaks(key, s) == voiced) return s;
            throw new InvalidOperationException("no sequence");
        }

        /// <summary>A desk whose next publication takes id <paramref name="nextId"/>.</summary>
        private static NewsDesk DeskAt(long nextId, List<INewsDetector> detectors = null)
        {
            var desk = detectors != null ? new NewsDesk(detectors) : new NewsDesk();
            desk.Load(new NewsDoc { Version = NewsDesk.DocVersion, Seq = nextId - 1 }, TestSupport.Tuning());
            return desk;
        }

        // ---- derivation ----

        [Fact]
        public void Derive_FollowsTheTraitThresholds_AndImplacableIsSilent()
        {
            Assert.Equal(NewsVoice.Business, NewsVoices.Derive(Personalities.Get("mercantile").Traits).Leaning);
            Assert.Equal(NewsVoice.Populist, NewsVoices.Derive(Personalities.Get("settler").Traits).Leaning);
            Assert.Equal(NewsVoice.Bellicose, NewsVoices.Derive(Personalities.Get("raider").Traits).Leaning);
            NewsVoiceProfile plain = NewsVoices.Derive(Personalities.Get("default").Traits);
            Assert.False(plain.Silent);
            Assert.Equal(NewsVoice.Official, plain.Leaning);
            Assert.True(NewsVoices.Derive(Personalities.Get("factorum").Traits).Silent);

            // Edges: the business threshold is inclusive; populist needs aggression strictly below.
            Assert.Equal(NewsVoice.Business, NewsVoices.Derive(new Traits { Mercantilism = 0.5, Aggression = 0.9 }).Leaning);
            Assert.Equal(NewsVoice.Bellicose, NewsVoices.Derive(new Traits { Expansionism = 1.0, Aggression = 0.7 }).Leaning);
            Assert.Equal(NewsVoice.Official, NewsVoices.Derive(new Traits { Expansionism = 0.9, Aggression = 0.5 }).Leaning);
        }

        [Fact]
        public void Profile_APlayerFactionAndTheNeutralGraveyardNeverSpeak()
        {
            Assert.True(NewsVoices.ProfileFor(new FactionState { Tag = "PLYR", PersonalityId = "mercantile", IsPlayerFaction = true }, null).Silent);
            Assert.True(NewsVoices.ProfileFor(new FactionState { Tag = NeutralFaction.Tag, PersonalityId = "default" }, null).Silent);
            Assert.True(NewsVoices.ProfileFor(null, null).Silent);
        }

        [Fact]
        public void Outlet_IsStablePerTag_NamesTheTag_AndFollowsTheLeaning()
        {
            string a = NewsVoices.OutletName("IGSL", NewsVoice.Business);
            Assert.Equal(a, NewsVoices.OutletName("IGSL", NewsVoice.Business));
            Assert.Contains("IGSL", a);
            Assert.NotEqual(a, NewsVoices.OutletName("IGSL", NewsVoice.Bellicose));
            NewsVoiceProfile p = NewsVoices.ProfileFor(new FactionState { Tag = "IGSL", PersonalityId = "mercantile" }, null);
            Assert.Equal(a, p.Outlet);
        }

        // ---- overrides ----

        [Fact]
        public void Override_ReplacesTheDerivedVoiceAndOutlet_SilenceIncluded()
        {
            List<string> errors;
            NewsVoiceOverrides o = NewsVoiceOverrides.Parse(
                "{ \"IGSL\": { \"Outlet\": \"IGSL Commons\", \"Voice\": \"populist\" },"
                + " \"NBS\": { \"Outlet\": \"NBS Bulletin\" },"
                + " \"MERC\": { \"Voice\": \"none\" },"
                + " \"FCTM\": { \"Voice\": \"official\" } }", out errors);
            Assert.Empty(errors);

            NewsVoiceProfile igsl = NewsVoices.ProfileFor(new FactionState { Tag = "IGSL", PersonalityId = "mercantile" }, o);
            Assert.Equal(NewsVoice.Populist, igsl.Leaning);
            Assert.Equal("IGSL Commons", igsl.Outlet);

            NewsVoiceProfile nbs = NewsVoices.ProfileFor(new FactionState { Tag = "NBS", PersonalityId = "raider" }, o);
            Assert.Equal(NewsVoice.Bellicose, nbs.Leaning);   // outlet only: the derived voice stands
            Assert.Equal("NBS Bulletin", nbs.Outlet);

            Assert.True(NewsVoices.ProfileFor(new FactionState { Tag = "MERC", PersonalityId = "mercantile" }, o).Silent);
            NewsVoiceProfile fctm = NewsVoices.ProfileFor(new FactionState { Tag = "FCTM", PersonalityId = "factorum" }, o);
            Assert.False(fctm.Silent);
            Assert.Equal(NewsVoice.Official, fctm.Leaning);

            // A player faction stays silent whatever the file says.
            NewsVoiceOverrides p = NewsVoiceOverrides.Parse("{ \"PLYR\": { \"Voice\": \"business\" } }", out errors);
            Assert.True(NewsVoices.ProfileFor(new FactionState { Tag = "PLYR", IsPlayerFaction = true }, p).Silent);
        }

        [Fact]
        public void Parse_ToleratesAnAbsentOrMalformedFile_AndNamesEveryBadEntry()
        {
            List<string> errors;
            Assert.Equal(0, NewsVoiceOverrides.Parse(null, out errors).Count);
            Assert.Empty(errors);
            Assert.Equal(0, NewsVoiceOverrides.Parse("  \n", out errors).Count);
            Assert.Empty(errors);

            Assert.Equal(0, NewsVoiceOverrides.Parse("{ \"IGSL\": ", out errors).Count);
            Assert.Single(errors);
            Assert.Equal(0, NewsVoiceOverrides.Parse("[1, 2]", out errors).Count);
            Assert.Single(errors);

            NewsVoiceOverrides o = NewsVoiceOverrides.Parse(
                "{ \"_comment\": \"ignored\","
                + " \"igsl\": { \"outlet\": \"  The Igsl Ledger  \", \"voice\": \"Shouty\" },"
                + " \"NBS\": { \"VOICE\": \"Bellicose\", \"_note\": 1 },"
                + " \"BAD\": 7,"
                + " \"EMPT\": { },"
                + " \"ODD\": { \"Colour\": \"red\", \"Outlet\": \"" + new string('x', 80) + "\" } }", out errors);
            Assert.Equal(3, o.Count);
            Assert.Equal("The Igsl Ledger", o.Get("IGSL").Outlet);
            Assert.False(o.Get("IGSL").HasVoice);
            Assert.Equal(NewsVoice.Bellicose, o.Get("nbs").Voice);
            Assert.Equal(NewsVoiceOverrides.OutletMaxLength, o.Get("ODD").Outlet.Length);
            Assert.Null(o.Get("BAD"));
            Assert.Null(o.Get("EMPT"));
            Assert.Equal(4, errors.Count);   // unknown voice, BAD not an object, EMPT empty, unknown field
            Assert.Contains(errors, e => e.Contains("Shouty"));
            Assert.Contains(errors, e => e.Contains("Colour"));
        }

        [Fact]
        public void Desk_AppliesItsOverrides_ToThePublishedSource()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "DELT", "ECHO");
            List<string> errors;
            NewsDesk desk = DeskAt(SequenceWhere("station-taken|DELT|ECHO", true), new List<INewsDetector>());
            desk.SetVoiceOverrides(NewsVoiceOverrides.Parse("{ \"DELT\": { \"Outlet\": \"Delta Free Press\", \"Voice\": \"bellicose\" } }", out errors));
            desk.Submit(StationTaken("DELT", "ECHO"));
            NewsItem item = desk.Step(states, world, OpenTuning(), new NewsInputs()).Single();
            Assert.Equal(NewsVoice.Bellicose, item.Voice);
            Assert.Equal("DELT", item.SourceTag);
            Assert.Equal("Delta Free Press", item.SourceName);
            Assert.True(item.Claim);
            Assert.Contains(NewsTemplates.Find(StationTaken("DELT", "ECHO"), NewsVoice.Bellicose).Variants,
                v => item.Headline == NewsTemplates.Render(v, StationTaken("DELT", "ECHO"), out _));

            desk.SetVoiceOverrides(null);
            Assert.Equal(0, desk.VoiceOverrides.Count);
        }

        // ---- speaker selection ----

        [Fact]
        public void Select_IsDeterministic_AndAWinnerSpeaksAboutHalfTheTime()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "DELT", "ECHO");
            NewsContext ctx = Ctx(states, world);
            int voiced = 0;
            for (long s = 1; s <= 400; s++)
            {
                NewsSource a = NewsVoiceSelector.Select(StationTaken("DELT", "ECHO"), ctx, null, s, null);
                NewsSource b = NewsVoiceSelector.Select(StationTaken("DELT", "ECHO"), ctx, null, s, null);
                Assert.Equal(a.Voice, b.Voice);
                Assert.Equal(a.Tag, b.Tag);
                Assert.Equal(a.Name, b.Name);
                if (a.IsWire) continue;
                voiced++;
                Assert.Equal("DELT", a.Tag);
                Assert.Equal(NewsVoice.Official, a.Voice);
            }
            Assert.InRange(voiced, 160, 240);
        }

        [Fact]
        public void Select_AnImplacableFactionNeverSpeaks()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "FCTM:factorum", "ECHO", "HOAR");
            NewsContext ctx = Ctx(states, world);
            for (long s = 1; s <= 100; s++)
                Assert.True(NewsVoiceSelector.Select(StationTaken("FCTM", "ECHO"), ctx, null, s, null).IsWire);

            // A two-sided story: only the other side speaks.
            NewsStoryDoc story = null;
            for (int i = 0; i < 4; i++)
            {
                NewsSource src = NewsVoiceSelector.Select(Border("FCTM", "ECHO", 2), ctx, story, i + 1, null);
                Assert.Equal("ECHO", src.Tag);
                story = new NewsStoryDoc { Key = "border|ECHO|FCTM", LastSpeakerTag = src.Tag };
            }

            // A bystander story where the only voiced bystander is implacable stays on the wire.
            List<FactionState> two;
            WorldModel w2 = World(out two, 2, "FCTM:factorum", "HOAR");
            Assert.True(NewsVoiceSelector.Select(Hoard("HOAR", 2), Ctx(two, w2), null, 1, null).IsWire);
        }

        [Fact]
        public void Select_AHoardIsToldByTheLowestStanding_NamedOnlyAsAPhrase()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "IGSL", "MERC:mercantile", "SETL:settler", "RAID:raider", "PLAN");
            states.Single(s => s.Tag == "MERC").Relations["IGSL"] = -0.2;
            states.Single(s => s.Tag == "SETL").Relations["IGSL"] = -0.6;
            states.Single(s => s.Tag == "RAID").Relations["IGSL"] = -0.4;
            states.Single(s => s.Tag == "PLAN").Relations["IGSL"] = -0.9;   // no leaning: no hoard row to speak in

            NewsDesk desk = DeskAt(1, new List<INewsDetector>());
            desk.Submit(Hoard("IGSL", 2));
            NewsItem item = desk.Step(states, world, OpenTuning(), new NewsInputs()).Single();
            Assert.Equal("SETL", item.SourceTag);
            Assert.Equal(NewsVoice.Populist, item.Voice);
            Assert.True(item.Claim);
            Assert.DoesNotContain("SETL", item.Headline);
            Assert.Contains("IGSL", item.Headline);
            string phrase = NewsVoices.SpeakersPhrase("SETL", NewsVoice.Populist);
            Assert.Contains(phrase, item.Headline, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void Select_ABorderStoryAlternatesSides()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "IMPR", "UVCO:raider");
            FactionTuning t = OpenTuning();
            NewsDesk desk = DeskAt(1, new List<INewsDetector>());
            var speakers = new List<string>();
            int[] stages = { 2, 3, 2, 3 };
            for (int i = 0; i < stages.Length; i++)
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Beat.Ticks * i);
                desk.Submit(i % 2 == 0 ? Border("IMPR", "UVCO", stages[i]) : Border("UVCO", "IMPR", stages[i]));
                NewsItem item = desk.Step(states, world, t, new NewsInputs()).Single();
                speakers.Add(item.SourceTag);
                Assert.Equal(item.SourceTag == "UVCO" ? NewsVoice.Bellicose : NewsVoice.Official, item.Voice);
                Assert.StartsWith(item.SourceTag, item.Headline);
            }
            for (int i = 1; i < speakers.Count; i++) Assert.NotEqual(speakers[i - 1], speakers[i]);
            Assert.Equal(speakers.Last(), desk.Stories.Get("border|IMPR|UVCO").LastSpeakerTag);
        }

        // ---- claims ----

        /// <summary>A credited rout voiced as a claim records its condition; the pirates holding a
        /// station again publishes the reversal once, and only once.</summary>
        [Fact]
        public void Claim_FollowedByItsContradiction_PublishesTheReversalOnce()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "DELT", "SPRT");
            foreach (SpatialNode n in world.Graph.OwnedBy("SPRT").ToList()) n.OwnerFactionTag = "DELT";
            FactionTuning t = OpenTuning();
            NewsDesk desk = DeskAt(SequenceWhere("pirates-routed|DELT|SPRT", true));
            desk.Submit(Routed("DELT", "SPRT"));

            NewsItem claim = desk.Step(states, world, t, new NewsInputs()).Single();
            Assert.True(claim.Claim);
            Assert.Equal(NewsVoice.Official, claim.Voice);
            Assert.Equal("DELT", claim.SourceTag);
            NewsStoryDoc story = desk.Stories.Get("pirates-routed|DELT|SPRT");
            Assert.Equal(NewsClaims.HoldsStation + "|SPRT", story.ContradictionCondition);
            Assert.Equal("DELT", story.ClaimSourceTag);

            var later = new List<NewsItem>();
            for (int i = 1; i <= 24; i++)   // two quiet hours: the claim stands
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Beat.Ticks * i);
                later.AddRange(desk.Step(states, world, t, new NewsInputs()));
            }
            Assert.DoesNotContain(later, x => x.Kind == NewsCandidateKind.Contradiction);

            world.Graph.Nodes["N-SPRT-0"].OwnerFactionTag = "SPRT";
            for (int i = 25; i <= 25 + 12 * 24; i++)   // a day with the pirates back
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Beat.Ticks * i);
                later.AddRange(desk.Step(states, world, t, new NewsInputs()));
            }
            NewsItem reversal = later.Single(x => x.Kind == NewsCandidateKind.Contradiction);
            Assert.Equal("pirates-routed|DELT|SPRT", reversal.StoryKey);
            Assert.Equal(NewsVoice.Wire, reversal.Voice);
            Assert.False(reversal.Claim);
            Assert.True(reversal.Major);
            Assert.Contains("DELT", reversal.Headline);
            Assert.Contains("SPRT", reversal.Headline);
            Assert.Contains("only hours", reversal.Headline);
            Assert.Null(desk.Stories.Get("pirates-routed|DELT|SPRT")?.ContradictionCondition);
        }

        [Fact]
        public void Claim_IsNotMadeWhenItsScopeIsAlreadyFalse()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "DELT", "SPRT");   // SPRT still holds stations
            NewsDesk desk = DeskAt(SequenceWhere("pirates-routed|DELT|SPRT", true), new List<INewsDetector>());
            desk.Submit(Routed("DELT", "SPRT"));
            NewsItem item = desk.Step(states, world, OpenTuning(), new NewsInputs()).Single();
            Assert.Equal(NewsVoice.Wire, item.Voice);
            Assert.False(item.Claim);
            Assert.Null(desk.Stories.Get("pirates-routed|DELT|SPRT").ContradictionCondition);
        }

        [Fact]
        public void Claim_ConditionAndSpeakerSurviveARestart()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "DELT", "SPRT");
            foreach (SpatialNode n in world.Graph.OwnedBy("SPRT").ToList()) n.OwnerFactionTag = "DELT";
            FactionTuning t = OpenTuning();
            NewsDesk desk = DeskAt(SequenceWhere("pirates-routed|DELT|SPRT", true));
            desk.Submit(Routed("DELT", "SPRT"));
            desk.Step(states, world, t, new NewsInputs());

            string json = JsonConvert.SerializeObject(desk.ToDoc());
            var reloaded = new NewsDesk();
            reloaded.Load(JsonConvert.DeserializeObject<NewsDoc>(json), t);
            NewsStoryDoc s = reloaded.Stories.Get("pirates-routed|DELT|SPRT");
            Assert.Equal(NewsClaims.HoldsStation + "|SPRT", s.ContradictionCondition);
            Assert.Equal("DELT", s.LastSpeakerTag);

            world.Graph.Nodes["N-SPRT-0"].OwnerFactionTag = "SPRT";
            world.UtcNow = T0 + TimeSpan.FromDays(9);
            NewsItem reversal = reloaded.Step(states, world, t, new NewsInputs()).Single();
            Assert.Equal(NewsCandidateKind.Contradiction, reversal.Kind);
            Assert.Contains("over a week", reversal.Headline);
        }

        // ---- templates ----

        /// <summary>A voiced row is used only where the selector gives the cell a speaker, and its voice
        /// slots match that speaker: <c>{speaker}</c>/<c>{rival}</c> only where a subject speaks,
        /// <c>{speakers}</c> only where a bystander does, <c>{since}</c> only on a contradiction.</summary>
        [Fact]
        public void Templates_EveryVoicedRowHasASpeakerAndItsSlotsMatchIt()
        {
            int voicedRows = 0;
            foreach (NewsTemplateRow row in NewsTemplates.All)
            {
                int index;
                NewsSpeakerRole role = NewsVoiceSelector.RoleOf(row.Archetype, row.Kind, row.Stage, row.Arity, out index);
                if (row.Voice != NewsVoice.Wire)
                {
                    voicedRows++;
                    Assert.True(role != NewsSpeakerRole.None, row.Archetype + "/" + row.Stage + "/" + row.Kind + "/" + row.Voice + " has no speaker");
                }
                foreach (string v in row.Variants)
                    foreach (string slot in NewsTemplates.SlotNames(v))
                    {
                        if (slot == NewsVoices.SpeakerSlot || slot == NewsVoices.RivalSlot)
                            Assert.True(row.Voice != NewsVoice.Wire && role != NewsSpeakerRole.Bystander, v);
                        if (slot == NewsVoices.SpeakersSlot)
                            Assert.True(row.Voice != NewsVoice.Wire && role == NewsSpeakerRole.Bystander, v);
                        if (slot == NewsVoices.SinceSlot)
                            Assert.Equal(NewsCandidateKind.Contradiction, row.Kind);
                    }
            }
            Assert.True(voicedRows > 20);
        }

        /// <summary>Every voiced success and grievance, rendered from a sentinel world through the
        /// desk: no figure, no node id, and no faction the item does not name as a subject.</summary>
        [Fact]
        public void Disclosure_VoicedHeadlinesNameOnlyTheirSubjects()
        {
            string[] specs = { "ALFA:mercantile", "BRAV:settler", "CHAR:raider", "DELT", "MERC:mercantile", "SETL:settler", "RAID:raider" };
            string[] tags = specs.Select(s => s.Split(':')[0]).ToArray();
            var digits = new Regex("[0-9]");
            var voices = new HashSet<NewsVoice>();
            for (long seq = 1; seq <= 40; seq++)
            {
                List<FactionState> states;
                WorldModel world = World(out states, 3, specs);
                states.Single(s => s.Tag == "RAID").Relations["ALFA"] = -1;
                NewsDesk desk = DeskAt(seq, new List<INewsDetector>());
                foreach (string w in new[] { "ALFA", "BRAV", "CHAR", "DELT" })
                {
                    string l = w == "DELT" ? "ALFA" : "DELT";
                    desk.Submit(StationTaken(w, l));
                    desk.Submit(new NewsCandidate { Archetype = NewsArchetype.TruceBroken, Kind = NewsCandidateKind.Event, Subjects = new[] { l, w }, Magnitude = 1 });
                    desk.Submit(new NewsCandidate { Archetype = NewsArchetype.ConvoyPlundered, Kind = NewsCandidateKind.Event, Subjects = new[] { l, w }, Magnitude = 1 });
                    desk.Submit(new NewsCandidate { Archetype = NewsArchetype.RaidDestroyed, Kind = NewsCandidateKind.Event, Subjects = new[] { w, l }, Magnitude = 1 });
                    desk.Submit(new NewsCandidate { Archetype = NewsArchetype.FactionFallen, Kind = NewsCandidateKind.Event, Subjects = new[] { l, w }, Magnitude = 1 });
                    desk.Submit(Border(w, l, 2 + (int)(seq % 2)));
                }
                desk.Submit(Hoard("ALFA", 1 + (int)(seq % 3)));
                foreach (NewsItem item in desk.Step(states, world, OpenTuning(), new NewsInputs()))
                {
                    voices.Add(item.Voice);
                    Assert.False(digits.IsMatch(item.Headline), item.Headline);
                    foreach (string tag in tags)
                        if (item.Headline.IndexOf(tag, StringComparison.Ordinal) >= 0)
                            Assert.Contains(tag, item.Subjects);
                }
            }
            foreach (NewsVoice v in Enum.GetValues(typeof(NewsVoice))) Assert.Contains(v, voices);
        }
    }
}
