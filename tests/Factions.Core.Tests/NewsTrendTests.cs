using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Trend stories, long-running stories, the quiet floor and the novelty rule
    /// (docs/news-broadcasts.md, Trend stories, Long-running stories, The budget, Testing). Every run has
    /// a fixed world and a hand-advanced clock.</summary>
    public class NewsTrendTests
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
                    SpatialNode n = world.Graph.Add(new Vec3(f * 1000.0 + i * 10.0, 0, 0), 0.5, "N-" + tags[f] + "-" + i.ToString("000"));
                    n.OwnerFactionTag = tags[f];
                    n.HoldStrength = 0.8;
                }
                world.SetTreasury(tags[f], 100000);
                states.Add(new FactionState { Tag = tags[f], PersonalityId = "default", RngSeed = 11 + f });
            }
            return world;
        }

        private static NewsDesk Desk(params INewsDetector[] detectors)
        {
            return Watching(new NewsDesk(detectors.ToList()));
        }

        /// <summary>
        /// Marks every trend archetype as watched a day before <see cref="T0"/>, so a level set at
        /// <see cref="T0"/> is a change the desk saw rather than one it baselines. The tests that exercise
        /// the baseline window build their desks without this.
        /// </summary>
        internal static NewsDesk Watching(NewsDesk desk)
        {
            for (NewsArchetype a = NewsArchetype.Hoard; a <= NewsArchetype.Insolvent; a++)
                desk.Watched.Observe(a, T0.AddDays(-1));
            return desk;
        }

        /// <summary>Steps the desk once per beat over [<paramref name="from"/>, <paramref name="to"/>),
        /// calling <paramref name="each"/> before every step.</summary>
        private static List<NewsItem> Run(NewsDesk desk, List<FactionState> states, WorldModel world, FactionTuning t,
                                          DateTime from, DateTime to, Action<DateTime> each = null)
        {
            var items = new List<NewsItem>();
            for (DateTime now = from; now < to; now += Beat)
            {
                world.UtcNow = now;
                if (each != null) each(now);
                items.AddRange(desk.Step(states, world, t, new NewsInputs()));
            }
            return items;
        }

        /// <summary>Sets <paramref name="tag"/>'s treasury so it holds <paramref name="share"/> of the money.</summary>
        private static void SetShare(WorldModel world, List<FactionState> states, string tag, double share)
        {
            long others = states.Where(s => s.Tag != tag).Sum(s => world.GetTreasury(s.Tag));
            world.SetTreasury(tag, (long)Math.Round(share / (1.0 - share) * others));
        }

        private static FactionState S(List<FactionState> states, string tag) { return states.First(s => s.Tag == tag); }

        /// <summary>Moves <paramref name="count"/> stations from <paramref name="loser"/> to <paramref name="winner"/>,
        /// lowest id first, recording each conquest when <paramref name="record"/>.</summary>
        private static void Move(WorldModel world, string winner, string loser, int count, bool record = false)
        {
            foreach (SpatialNode n in world.Graph.OwnedBy(loser).OrderBy(x => x.Id, StringComparer.Ordinal).Take(count).ToList())
            {
                n.OwnerFactionTag = winner;
                if (record) world.RecordEvent(FactionEventKind.NodeConquered, winner, loser, n.Id);
            }
        }

        private static void War(List<FactionState> states, string a, string b, double fatigueA, double fatigueB)
        {
            S(states, a).Fatigue[b] = fatigueA;
            S(states, b).Fatigue[a] = fatigueB;
        }

        // ---- hysteresis ----

        [Fact]
        public void Hysteresis_ALevelFlickeringAcrossEnterFasterThanTheDwellPublishesNothing()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "AAAA", "BBBB", "CCCC", "DDDD", "EEEE", "FFFF", "GGGG", "HHHH", "IIII", "JJJJ");
            FactionTuning t = TestSupport.Tuning();
            double enter = HoardStoryDetector.Enters(t, 10)[0];
            int beat = 0;
            List<NewsItem> items = Run(Desk(new HoardStoryDetector()), states, world, t, T0, T0.AddHours(12),
                now => SetShare(world, states, "AAAA", (beat++ / 3) % 2 == 0 ? enter + 0.02 : enter - 0.10));
            Assert.Empty(items);
        }

        [Fact]
        public void Hysteresis_ALevelHoveringAtTheEnterEdgePublishesOnce()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "AAAA", "BBBB", "CCCC", "DDDD", "EEEE", "FFFF", "GGGG", "HHHH", "IIII", "JJJJ");
            FactionTuning t = TestSupport.Tuning();
            t.NewsQuietHours = 1000;   // no early ongoing item for the quiet floor
            double enter = HoardStoryDetector.Enters(t, 10)[0];
            int beat = 0;
            // Above for the first hour, then crossing the enter edge every beat, never below the exit.
            List<NewsItem> items = Run(Desk(new HoardStoryDetector()), states, world, t, T0, T0.AddHours(12),
                now => SetShare(world, states, "AAAA", beat++ < 12 || beat % 2 == 0 ? enter + 0.01 : enter - 0.03));
            NewsItem item = Assert.Single(items);
            Assert.Equal("hoard|AAAA", item.StoryKey);
            Assert.Equal(NewsCandidateKind.Stage, item.Kind);
            Assert.Equal(1, item.Stage);
            Assert.Equal(T0 + TimeSpan.FromMinutes(t.NewsTrendDwellMinutes), item.Utc);
        }

        [Fact]
        public void Hysteresis_RiseDwellFallPastExitDwell_PublishesAnOpeningAndAResolution()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "AAAA", "BBBB", "CCCC", "DDDD", "EEEE", "FFFF", "GGGG", "HHHH", "IIII", "JJJJ");
            FactionTuning t = TestSupport.Tuning();
            double enter = HoardStoryDetector.Enters(t, 10)[0];
            NewsDesk desk = Desk(new HoardStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(12),
                now => SetShare(world, states, "AAAA", now < T0.AddHours(4) ? enter + 0.02 : enter - t.NewsHysteresisGap - 0.02));
            Assert.Equal(2, items.Count);
            Assert.Equal(NewsCandidateKind.Stage, items[0].Kind);
            Assert.Equal(NewsCandidateKind.Resolved, items[1].Kind);
            Assert.Equal(1, items[1].Stage);   // a resolution names the stage it left
            NewsStoryDoc story = desk.Stories.Get("hoard|AAAA");   // closed, and forgotten after the novelty window
            Assert.True(story == null || !story.IsOpen);
        }

        [Fact]
        public void Hoard_InASmallRosterAnEvenShareIsNotHoarding()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "AAAA", "BBBB", "CCCC", "DDDD", "EEEE");   // a fifth each
            FactionTuning t = TestSupport.Tuning();
            Assert.True(0.2 > t.HoardStrainShareFloor, "the test needs an even share over the strain floor");
            Assert.Empty(Run(Desk(new HoardStoryDetector()), states, world, t, T0, T0.AddHours(6)));
        }

        [Fact]
        public void Hoard_ClimbsTheLadderOneStageAtATime()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "AAAA", "BBBB", "CCCC", "DDDD", "EEEE", "FFFF", "GGGG", "HHHH", "IIII", "JJJJ");
            FactionTuning t = TestSupport.Tuning();
            double[] e = HoardStoryDetector.Enters(t, 10);
            List<NewsItem> items = Run(Desk(new HoardStoryDetector()), states, world, t, T0, T0.AddHours(9),
                now => SetShare(world, states, "AAAA", now < T0.AddHours(3) ? e[0] + 0.01 : now < T0.AddHours(6) ? e[1] + 0.01 : e[2] + 0.01));
            Assert.Equal(new[] { 1, 2, 3 }, items.Select(i => i.Stage).ToArray());
            Assert.Contains("the lion's share", items[2].Headline);
        }

        [Fact]
        public void Hoard_AFallToALowerStageIsToldAsEasing()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "AAAA", "BBBB", "CCCC", "DDDD", "EEEE", "FFFF", "GGGG", "HHHH", "IIII", "JJJJ");
            FactionTuning t = TestSupport.Tuning();
            double[] e = HoardStoryDetector.Enters(t, 10);
            List<NewsItem> items = Run(Desk(new HoardStoryDetector()), states, world, t, T0, T0.AddHours(8),
                now => SetShare(world, states, "AAAA", now < T0.AddHours(1) ? e[0] + 0.01 : now < T0.AddHours(4) ? e[2] + 0.01 : e[1] + 0.01));
            Assert.Equal(new[] { 1, 3, 2 }, items.Select(i => i.Stage).ToArray());
            Assert.True(items[2].Headline.Contains("eases") || items[2].Headline.Contains("releases"), items[2].Headline);
        }

        // ---- restart ----

        [Fact]
        public void Restart_NoOpenStoryRepublishes_AndAgeAndMomentumSamplesSurvive()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 20, "AAAA", "BBBB", "CCCC", "DDDD", "EEEE", "FFFF", "GGGG", "HHHH", "IIII", "JJJJ");
            FactionTuning t = TestSupport.Tuning();
            double enter = HoardStoryDetector.Enters(t, 10)[0];
            War(states, "AAAA", "BBBB", 0.3, 0.2);
            Action<DateTime> hold = now => SetShare(world, states, "CCCC", enter + 0.02);

            NewsDesk desk = Watching(new NewsDesk());
            List<NewsItem> before = Run(desk, states, world, t, T0, T0.AddHours(2), hold);
            Assert.Contains(before, i => i.StoryKey == "hoard|CCCC");
            Assert.Contains(before, i => i.StoryKey == "border|AAAA|BBBB" && i.Stage == 3);
            NewsStoryDoc war = desk.Stories.Get("border|AAAA|BBBB");

            string json = JsonConvert.SerializeObject(desk.ToDoc());
            var reloaded = new NewsDesk();
            reloaded.Load(JsonConvert.DeserializeObject<NewsDoc>(json), t);
            NewsStoryDoc back = reloaded.Stories.Get("border|AAAA|BBBB");
            Assert.Equal(war.OpenedUtc, back.OpenedUtc);
            Assert.Equal(war.MomentumAtOpen, back.MomentumAtOpen);
            Assert.Equal(war.MomentumAtLast, back.MomentumAtLast);
            Assert.Equal(3, back.Stage);
            Assert.True(reloaded.Stories.Get("hoard|CCCC").IsOpen);

            List<NewsItem> after = Run(reloaded, states, world, t, T0.AddHours(2), T0.AddHours(6), hold);
            Assert.DoesNotContain(after, i => i.StoryKey == "hoard|CCCC" || i.StoryKey == "border|AAAA|BBBB");
        }

        // ---- long-running ----

        /// <summary>A war between AAAA and BBBB held at stage 3 from <see cref="T0"/>, with
        /// <paramref name="script"/> moving stations. 50 stations each, so one station is 0.01 of the
        /// balance.</summary>
        private static List<NewsItem> RunWar(double hours, Action<WorldModel, DateTime> script, out NewsDesk desk)
        {
            List<FactionState> states;
            WorldModel world = World(out states, 50, "AAAA", "BBBB");
            FactionTuning t = TestSupport.Tuning();
            t.NewsQuietHours = 1000;   // the refresh path; the quiet floor's early ongoing item is tested apart
            War(states, "AAAA", "BBBB", 0.3, 0.3);
            desk = Desk(new EventStoryDetector(), new BorderStoryDetector());
            var inputs = new NewsInputs();
            var items = new List<NewsItem>();
            for (DateTime now = T0; now < T0.AddHours(hours); now += Beat)
            {
                world.UtcNow = now;
                script(world, now);
                inputs.CapturePending(world);
                world.PendingEvents.Clear();
                items.AddRange(desk.Step(states, world, t, inputs));
            }
            return items;
        }

        [Fact]
        public void LongRunning_AWarGainingDailyPublishesOneOngoingADay_AndTheThirdOutscoresTheFirst()
        {
            NewsDesk desk;
            // AAAA gains three stations a day, one every eight hours: 0.03 of the balance a day.
            List<NewsItem> items = RunWar(24 * 3 + 2, (w, now) =>
            {
                double h = (now - T0).TotalHours;
                if (h > 0 && Math.Abs(h % 8.0) < 1e-9) Move(w, "AAAA", "BBBB", 1, record: true);
            }, out desk);

            Assert.Equal(NewsCandidateKind.Stage, items[0].Kind);
            List<NewsItem> ongoing = items.Where(i => i.Kind == NewsCandidateKind.Ongoing).ToList();
            Assert.Equal(3, ongoing.Count);
            Assert.All(ongoing, i => Assert.Contains("AAAA slowly", i.Headline));
            Assert.All(ongoing, i => Assert.Equal("border|AAAA|BBBB", i.StoryKey));
            Assert.True(ongoing[2].Score > ongoing[0].Score, ongoing[0].Score + " then " + ongoing[2].Score);
            Assert.Equal(NewsMomentum.AGaining, desk.Stories.Get("border|AAAA|BBBB").LastMomentumClass);
            // The conquests fed the war rather than each making an item of its own.
            Assert.DoesNotContain(items, i => i.Archetype == NewsArchetype.StationTaken);
            Assert.True(desk.Stats.Fed >= 8, "fed " + desk.Stats.Fed);
            foreach (NewsItem i in items) Assert.DoesNotMatch(new Regex("[0-9]"), i.Headline);
        }

        [Fact]
        public void LongRunning_AFlatWarUsesTheStalemateWording()
        {
            NewsDesk desk;
            List<NewsItem> items = RunWar(26, (w, now) => { }, out desk);
            NewsItem ongoing = Assert.Single(items, i => i.Kind == NewsCandidateKind.Ongoing);
            Assert.Equal(NewsMomentum.Stalemate, desk.Stories.Get("border|AAAA|BBBB").LastMomentumClass);
            Assert.True(ongoing.Headline.Contains("deadlock") || ongoing.Headline.Contains("neither side"), ongoing.Headline);
        }

        [Fact]
        public void LongRunning_AReversalThatHoldsPublishesOneTideBeforeTheRefresh()
        {
            NewsDesk desk;
            List<NewsItem> items = RunWar(47, (w, now) =>
            {
                double h = (now - T0).TotalHours;
                if (h == 4 || h == 12 || h == 20) Move(w, "AAAA", "BBBB", 1);   // AAAA gaining through day one
                if (h == 30) Move(w, "BBBB", "AAAA", 3);                        // then BBBB takes it back, and holds
            }, out desk);
            NewsItem tide = Assert.Single(items, i => i.Kind == NewsCandidateKind.Tide);
            Assert.Equal(T0.AddHours(30) + TimeSpan.FromMinutes(4 * TestSupport.Tuning().NewsTrendDwellMinutes), tide.Utc);
            Assert.Contains("BBBB", tide.Headline);
            Assert.Equal(NewsMomentum.BGaining, desk.Stories.Get("border|AAAA|BBBB").LastMomentumClass);
        }

        [Fact]
        public void LongRunning_AReversalShorterThanTheTideDwellPublishesNothing()
        {
            NewsDesk desk;
            List<NewsItem> items = RunWar(47, (w, now) =>
            {
                double h = (now - T0).TotalHours;
                if (h == 4 || h == 12 || h == 20) Move(w, "AAAA", "BBBB", 1);
                if (h == 30) Move(w, "BBBB", "AAAA", 3);
                if (h == 31) Move(w, "AAAA", "BBBB", 3);   // back within the hour
            }, out desk);
            Assert.DoesNotContain(items, i => i.Kind == NewsCandidateKind.Tide);
            Assert.DoesNotContain(items, i => i.Utc > T0.AddHours(30));
        }

        [Fact]
        public void LongRunning_AMajorConquestInAWarIsStillItsOwnStory()
        {
            NewsDesk desk;
            List<NewsItem> items = RunWar(3, (w, now) =>
            {
                if (now == T0.AddHours(2)) Move(w, "AAAA", "BBBB", 46, record: false);
                if (now == T0.AddHours(2).Add(Beat)) Move(w, "AAAA", "BBBB", 1, record: true);   // a quarter of what was left: major
            }, out desk);
            Assert.Contains(items, i => i.Archetype == NewsArchetype.StationTaken);
        }

        // ---- the baseline window ----

        /// <summary>Ten factions of twenty stations; AAAA and BBBB at war, CCCC holding a hoard share
        /// when <paramref name="hoard"/>.</summary>
        private static WorldModel StandingWorld(out List<FactionState> states, out FactionTuning t, out Action<DateTime> hold, bool hoard = true)
        {
            WorldModel world = World(out states, 20, "AAAA", "BBBB", "CCCC", "DDDD", "EEEE", "FFFF", "GGGG", "HHHH", "IIII", "JJJJ");
            t = TestSupport.Tuning();
            t.NewsQuietHours = 1000;   // no quiet-floor item unless a test asks for one
            double enter = HoardStoryDetector.Enters(t, 10)[0];
            War(states, "AAAA", "BBBB", 0.3, 0.2);
            List<FactionState> s = states;
            hold = now => { if (hoard) SetShare(world, s, "CCCC", enter + 0.02); };
            return world;
        }

        /// <summary>Steps <paramref name="desk"/> once per beat, recording each step's events as inputs.</summary>
        private static List<NewsItem> RunEvents(NewsDesk desk, List<FactionState> states, WorldModel world, FactionTuning t,
                                                DateTime from, DateTime to, Action<DateTime> each)
        {
            var inputs = new NewsInputs();
            var items = new List<NewsItem>();
            for (DateTime now = from; now < to; now += Beat)
            {
                world.UtcNow = now;
                if (each != null) each(now);
                inputs.CapturePending(world);
                world.PendingEvents.Clear();
                items.AddRange(desk.Step(states, world, t, inputs));
            }
            return items;
        }

        [Fact]
        public void Baseline_LevelsThatHeldBeforeTheDeskWatchedOpenSilentlyAtTheirStages()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold);
            var desk = new NewsDesk(new List<INewsDetector> { new HoardStoryDetector(), new BorderStoryDetector() });

            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(6), hold);

            Assert.Empty(items);
            Assert.Equal(2, desk.Stats.Baselined);
            Assert.Equal(3, desk.Stories.Get("border|AAAA|BBBB").Stage);
            Assert.True(desk.Stories.Get("border|AAAA|BBBB").IsOpen);
            Assert.Equal(1, desk.Stories.Get("hoard|CCCC").Stage);
            Assert.True(desk.Stories.Get("hoard|CCCC").IsOpen);
            Assert.Equal(T0, desk.Watched.Get(NewsArchetype.Hoard));
            Assert.Equal(T0, desk.Watched.Get(NewsArchetype.Border));
        }

        [Fact]
        public void Baseline_TheWindowIsOneStageDwellAndOneBeat()
        {
            FactionTuning t = TestSupport.Tuning();
            TimeSpan dwell = TimeSpan.FromMinutes(t.NewsTrendDwellMinutes);
            TimeSpan beat = TimeSpan.FromSeconds(t.NewsBeatSeconds);
            Assert.Equal(T0 + dwell + beat, new HoardStoryDetector().BaselineUntil(T0, t));
            Assert.Equal(T0 + TimeSpan.FromTicks(dwell.Ticks * (long)FortunesStoryDetector.DwellFactor) + beat,
                         new FortunesStoryDetector().BaselineUntil(T0, t));
        }

        [Fact]
        public void Baseline_ALevelThatChangesAfterTheWindowPublishes()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold, hoard: false);
            double[] enters = HoardStoryDetector.Enters(t, 10);
            var desk = new NewsDesk(new List<INewsDetector> { new HoardStoryDetector(), new BorderStoryDetector() });

            // The war held from the start; CCCC's hoard appears at hour 2 and deepens at hour 4.
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(6), now =>
            {
                double h = (now - T0).TotalHours;
                if (h >= 4) SetShare(world, states, "CCCC", enters[1] + 0.02);
                else if (h >= 2) SetShare(world, states, "CCCC", enters[0] + 0.02);
            });

            Assert.DoesNotContain(items, i => i.StoryKey == "border|AAAA|BBBB");
            List<NewsItem> hoard = items.Where(i => i.StoryKey == "hoard|CCCC").ToList();
            Assert.Equal(2, hoard.Count);
            Assert.All(hoard, i => Assert.Equal(NewsCandidateKind.Stage, i.Kind));
            Assert.Equal(new[] { 1, 2 }, hoard.Select(i => i.Stage).ToArray());
        }

        [Fact]
        public void Baseline_ABaselinedStoryThatChangesStageLaterPublishesTheChange()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold);
            double[] enters = HoardStoryDetector.Enters(t, 10);
            var desk = new NewsDesk(new List<INewsDetector> { new HoardStoryDetector() });

            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(5), now =>
                SetShare(world, states, "CCCC", (now - T0).TotalHours >= 3 ? enters[1] + 0.02 : enters[0] + 0.02));

            NewsItem item = Assert.Single(items);
            Assert.Equal("hoard|CCCC", item.StoryKey);
            Assert.Equal(NewsCandidateKind.Stage, item.Kind);
            Assert.Equal(2, item.Stage);
            Assert.Equal(1, desk.Stats.Baselined);
        }

        [Fact]
        public void Baseline_ALongRunningBaselinedStoryGetsItsOngoingItem()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold);
            t.NewsQuietHours = 2.0;   // the quiet floor's early ongoing item, once the novelty window has passed
            var desk = new NewsDesk(new List<INewsDetector> { new HoardStoryDetector() });

            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(8), hold);

            NewsItem first = Assert.Single(items);
            Assert.Equal("hoard|CCCC", first.StoryKey);
            Assert.Equal(NewsCandidateKind.Ongoing, first.Kind);
            Assert.True(first.Utc >= desk.Stories.Get("hoard|CCCC").OpenedUtc.AddHours(t.NewsNoveltyHours));
        }

        [Fact]
        public void Baseline_AnArchetypeNewToAnExistingDocBaselines()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold, hoard: false);
            double enter = HoardStoryDetector.Enters(t, 10)[0];

            // An earlier release ran only the hoard detector, with no hoard to report.
            var old = new NewsDesk(new List<INewsDetector> { new HoardStoryDetector() });
            Assert.Empty(Run(old, states, world, t, T0, T0.AddHours(2), hold));
            string json = JsonConvert.SerializeObject(old.ToDoc());
            Assert.Contains("\"WatchedSince\":{\"hoard\":", json);
            Assert.DoesNotContain("border", json);

            // This release adds the border detector; the war has run all along. CCCC's hoard appears an
            // hour after the restart.
            var desk = new NewsDesk(new List<INewsDetector> { new HoardStoryDetector(), new BorderStoryDetector() });
            desk.Load(JsonConvert.DeserializeObject<NewsDoc>(json), t);
            DateTime boot = T0.AddHours(2);
            List<NewsItem> items = Run(desk, states, world, t, boot, boot.AddHours(4), now =>
            {
                if (now >= boot.AddHours(1)) SetShare(world, states, "CCCC", enter + 0.02);
            });

            Assert.Equal(boot, desk.Watched.Get(NewsArchetype.Border));
            Assert.Equal(T0, desk.Watched.Get(NewsArchetype.Hoard));
            Assert.Equal(3, desk.Stories.Get("border|AAAA|BBBB").Stage);
            NewsItem item = Assert.Single(items);
            Assert.Equal("hoard|CCCC", item.StoryKey);
            Assert.Equal(1, desk.Stats.Baselined);
        }

        [Fact]
        public void Baseline_ADocWithoutWatchTimesLoadsAndBaselinesEveryArchetype()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold);
            var desk = new NewsDesk(new List<INewsDetector> { new HoardStoryDetector(), new BorderStoryDetector() });
            desk.Load(JsonConvert.DeserializeObject<NewsDoc>("{\"Version\":1,\"Seq\":3,\"BucketLevel\":2.0}"), t);
            Assert.Equal(0, desk.Watched.Count);
            Assert.Null(desk.ToDoc().WatchedSince);

            Assert.Empty(Run(desk, states, world, t, T0, T0.AddHours(3), hold));
            Assert.Equal(2, desk.Stats.Baselined);
        }

        [Fact]
        public void Baseline_IsNotRepeatedAfterARestart()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold, hoard: false);
            double enter = HoardStoryDetector.Enters(t, 10)[0];
            var detectors = new Func<List<INewsDetector>>(() => new List<INewsDetector> { new HoardStoryDetector(), new BorderStoryDetector() });

            var desk = new NewsDesk(detectors());
            Assert.Empty(Run(desk, states, world, t, T0, T0.AddHours(2), hold));
            Assert.Equal(1, desk.Stats.Baselined);

            // Restart; CCCC's hoard appears at the first beat after it.
            var reloaded = new NewsDesk(detectors());
            reloaded.Load(JsonConvert.DeserializeObject<NewsDoc>(JsonConvert.SerializeObject(desk.ToDoc())), t);
            DateTime boot = T0.AddHours(2);
            List<NewsItem> items = Run(reloaded, states, world, t, boot, boot.AddHours(2), now =>
                SetShare(world, states, "CCCC", enter + 0.02));

            Assert.Equal(T0, reloaded.Watched.Get(NewsArchetype.Hoard));
            Assert.Equal(T0, reloaded.Watched.Get(NewsArchetype.Border));
            Assert.Equal(0, reloaded.Stats.Baselined);
            NewsItem item = Assert.Single(items);
            Assert.Equal("hoard|CCCC", item.StoryKey);
            Assert.Equal(NewsCandidateKind.Stage, item.Kind);
            Assert.Equal(boot + TimeSpan.FromMinutes(t.NewsTrendDwellMinutes), item.Utc);
        }

        [Fact]
        public void Baseline_ARestartInsideTheWindowStartsANewWindow()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold);
            var detectors = new Func<List<INewsDetector>>(() => new List<INewsDetector> { new HoardStoryDetector(), new BorderStoryDetector() });

            // The levels hold from the first beat; the server restarts before their dwell completes.
            var desk = new NewsDesk(detectors());
            DateTime restart = T0 + TimeSpan.FromMinutes(t.NewsTrendDwellMinutes - 5);
            Assert.Empty(Run(desk, states, world, t, T0, restart, hold));
            Assert.Equal(0, desk.Stats.Baselined);
            Assert.Null(desk.ToDoc().BaselineSettled);

            var reloaded = new NewsDesk(detectors());
            reloaded.Load(JsonConvert.DeserializeObject<NewsDoc>(JsonConvert.SerializeObject(desk.ToDoc())), t);
            Assert.Empty(Run(reloaded, states, world, t, restart, restart.AddHours(3), hold));

            Assert.Equal(2, reloaded.Stats.Baselined);
            Assert.Equal(T0, reloaded.Watched.Get(NewsArchetype.Hoard));
            Assert.True(reloaded.Watched.IsSettled(NewsArchetype.Hoard));
            Assert.True(reloaded.Watched.IsSettled(NewsArchetype.Border));
            Assert.Equal(new List<string> { "border", "hoard" }, reloaded.ToDoc().BaselineSettled);
        }

        [Fact]
        public void Baseline_EventStoriesInsideTheWindowStillPublish()
        {
            List<FactionState> states;
            FactionTuning t;
            Action<DateTime> hold;
            WorldModel world = StandingWorld(out states, out t, out hold);
            var desk = new NewsDesk(new List<INewsDetector> { new EventStoryDetector(), new HoardStoryDetector() });

            List<NewsItem> items = RunEvents(desk, states, world, t, T0, T0.AddHours(1), now =>
            {
                hold(now);
                if (now == T0.AddMinutes(10)) Move(world, "DDDD", "EEEE", 1, record: true);
            });

            NewsItem item = Assert.Single(items);
            Assert.Equal(NewsArchetype.StationTaken, item.Archetype);
            Assert.True(item.Utc < desk.Watched.Get(NewsArchetype.Hoard) + TimeSpan.FromMinutes(t.NewsTrendDwellMinutes));
            Assert.Equal(1, desk.Stats.Baselined);
        }

        // ---- the novelty rule ----

        private static NewsCandidate StationTaken(string winner, string loser)
        {
            return new NewsCandidate
            {
                Archetype = NewsArchetype.StationTaken, Kind = NewsCandidateKind.Event,
                Subjects = new[] { winner, loser }, Magnitude = 0.5,
            }.WithSlot("holding", "a station held by " + loser);
        }

        [Fact]
        public void Novelty_AKeyThatPublishedIsHeldBackForTheNoveltyWindow_ThenMayPublishAgain()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            NewsDesk desk = Desk();
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(8), now =>
            {
                if ((now - T0).Ticks % TimeSpan.FromMinutes(40).Ticks == 0) desk.Submit(StationTaken("DELT", "SPRT"));
            });
            Assert.Equal(2, items.Count);
            Assert.True(items[1].Utc - items[0].Utc >= TimeSpan.FromHours(t.NewsNoveltyHours));
            Assert.True(desk.Stats.Suppressed > 0);
        }

        [Fact]
        public void Novelty_RepeatsWaitingInTheQueueMergeAndAreCountedInWords()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            t.NewsBurst = 1;
            NewsDesk desk = Desk();
            desk.Submit(new NewsCandidate { Archetype = NewsArchetype.TruceBroken, Kind = NewsCandidateKind.Event, Subjects = new[] { "XRAY", "YANK" }, Magnitude = 1.0 });
            desk.Step(states, world, t, new NewsInputs());   // spends the only token
            for (int i = 0; i < 3; i++) desk.Submit(StationTaken("DELT", "SPRT"));
            List<NewsItem> items = Run(desk, states, world, t, T0 + Beat, T0.AddMinutes(30));
            NewsItem item = Assert.Single(items);
            Assert.Contains("three", item.Headline);
            Assert.DoesNotMatch(new Regex("[0-9]"), item.Headline);
            Assert.Equal(2, desk.Stats.Merged);
        }

        [Fact]
        public void Novelty_AChangedStagePublishesInsideTheWindow()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            NewsDesk desk = Desk();
            desk.Submit(new NewsCandidate { Archetype = NewsArchetype.StationTurned, Kind = NewsCandidateKind.Event, Stage = 1, Subjects = new[] { "SPRT" }, Magnitude = 0.6 });
            Assert.Single(desk.Step(states, world, t, new NewsInputs()));
            world.UtcNow = T0 + Beat;
            desk.Submit(new NewsCandidate { Archetype = NewsArchetype.StationTurned, Kind = NewsCandidateKind.Event, Stage = 1, Subjects = new[] { "SPRT" }, Magnitude = 0.6 });
            desk.Submit(new NewsCandidate { Archetype = NewsArchetype.StationTurned, Kind = NewsCandidateKind.Event, Stage = 2, Subjects = new[] { "SPRT" }, Magnitude = 0.8 });
            NewsItem item = Assert.Single(desk.Step(states, world, t, new NewsInputs()));
            Assert.Equal(2, item.Stage);
            Assert.Equal(1, desk.Stats.Suppressed);   // the repeated stage 1, not the token, held it back
        }

        // ---- quiet floor ----

        [Fact]
        public void QuietFloor_AnInertWorldPublishesEachRankingOnce_OnePerQuietSpell_ThenStaysSilent()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 3, "ALFA", "BRAV", "CHAR", "DELT");
            FactionTuning t = TestSupport.Tuning();
            Move(world, "ALFA", "DELT", 2);
            world.SetTreasury("BRAV", 900000);
            S(states, "ALFA").Relations["BRAV"] = -0.8; S(states, "BRAV").Relations["ALFA"] = -0.8;
            S(states, "CHAR").Relations["DELT"] = 0.8; S(states, "DELT").Relations["CHAR"] = 0.8;

            NewsDesk desk = Desk(new RankingStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(30).Add(Beat));
            // Each ranking once, one per quiet spell; then, with no answer changed, the floor stays silent.
            Assert.Equal(4, items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                Assert.Equal(NewsCandidateKind.Standing, items[i].Kind);
                Assert.Equal(T0.AddHours(2 * (i + 1)), items[i].Utc);
            }
            var known = new[] { "ranking-landholder|ALFA", "ranking-wealthiest|BRAV", "ranking-rivals|ALFA|BRAV", "ranking-partners|CHAR|DELT" };
            Assert.Equal(known.OrderBy(k => k, StringComparer.Ordinal), items.Select(i => i.StoryKey).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(0, desk.QueueCount);   // the rest of each beat's rankings were dropped
        }

        [Fact]
        public void QuietFloor_AQueuedOngoingItemOutranksEveryRanking_AndTheRankingsAreDropped()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1, "ALFA");
            FactionTuning t = TestSupport.Tuning();
            NewsDesk desk = Desk();
            desk.Submit(new NewsCandidate
            {
                Archetype = NewsArchetype.Ranking, Kind = NewsCandidateKind.Standing, Stage = RankingStoryDetector.Landholder,
                Subjects = new[] { "ALFA" }, Magnitude = 1.0, QuietFloor = true,
            });
            desk.Submit(new NewsCandidate
            {
                Archetype = NewsArchetype.Border, Kind = NewsCandidateKind.Ongoing, Stage = 3, MomentumClass = NewsMomentum.Stalemate,
                Subjects = new[] { "ALFA", "BRAV" }, Magnitude = 0.05,
            }.WithSlot("AgeBand", "days").WithSlot("adverb", "slowly"));
            NewsItem item = Assert.Single(desk.Step(states, world, t, new NewsInputs()));
            Assert.Equal(NewsCandidateKind.Ongoing, item.Kind);
            Assert.Equal(0, desk.QueueCount);
        }

        // ---- the other trends ----

        [Fact]
        public void Border_InterleavedGroundOpensADispute_BlowsMakeItSkirmishes_ATruceEndsIt()
        {
            WorldModel world = TestSupport.World(7);
            world.UtcNow = T0;
            var states = new List<FactionState>
            {
                new FactionState { Tag = "ALFA", PersonalityId = "default", RngSeed = 1 },
                new FactionState { Tag = "BRAV", PersonalityId = "default", RngSeed = 2 },
            };
            for (int i = 0; i < 6; i++)
            {
                SpatialNode n = world.Graph.Add(new Vec3(i * 10.0, 0, 0), 0.5, "N-" + i);
                n.OwnerFactionTag = i % 2 == 0 ? "ALFA" : "BRAV";
                n.HoldStrength = 0.8;
            }
            FactionTuning t = TestSupport.Tuning();
            double level = Math.Min(world.Influence.Pressure("ALFA", "BRAV"), world.Influence.Pressure("BRAV", "ALFA"));
            Assert.True(level >= BorderStoryDetector.Enter, "interleaved ground reads only " + level);

            NewsDesk desk = Desk(new BorderStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(6), now =>
            {
                if (now >= T0.AddHours(2) && now < T0.AddHours(4)) S(states, "ALFA").LastHostileActUtc["BRAV"] = now;
                if (now == T0.AddHours(4)) S(states, "ALFA").TruceUntil["BRAV"] = T0.AddDays(2);
            });
            Assert.Equal(new[] { "Stage1", "Stage2", "Resolved2" }, items.Select(i => i.Kind + "" + i.Stage).ToArray());
        }

        [Fact]
        public void WarWeary_ClimbsWithFatigueAndATruceResolvesIt()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV");
            FactionTuning t = TestSupport.Tuning();
            List<NewsItem> items = Run(Desk(new WarWearyStoryDetector()), states, world, t, T0, T0.AddHours(8), now =>
            {
                double h = (now - T0).TotalHours;
                War(states, "ALFA", "BRAV", h < 2 ? 0.6 : 0.85, 0.4);
                if (h >= 5) S(states, "BRAV").TruceUntil["ALFA"] = T0.AddDays(1);
            });
            Assert.Equal(new[] { "Stage1", "Stage2", "Resolved2" }, items.Select(i => i.Kind + "" + i.Stage).ToArray());
            Assert.All(items, i => Assert.Equal("war-weary|ALFA|BRAV", i.StoryKey));
        }

        [Fact]
        public void Standing_SoursOnceAndThawsOnlyPastTheGap()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV");
            FactionTuning t = TestSupport.Tuning();
            double h0 = t.HostileRelationThreshold;
            Action<double> set = v => { S(states, "ALFA").Relations["BRAV"] = v; S(states, "BRAV").Relations["ALFA"] = v; };
            List<NewsItem> items = Run(Desk(new StandingStoryDetector()), states, world, t, T0, T0.AddHours(9), now =>
            {
                double h = (now - T0).TotalHours;
                if (h < 3) set(h0 - 0.1);
                else if (h < 6) set(h0 + t.NewsHysteresisGap / 2);   // back over the edge, inside the gap
                else set(0.0);
            });
            Assert.Equal(new[] { "Stage1", "Resolved1" }, items.Select(i => i.Kind + "" + i.Stage).ToArray());
            Assert.True(items[1].Utc >= T0.AddHours(6));
        }

        [Fact]
        public void Standing_IgnoresPlayerFactions()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV");
            FactionTuning t = TestSupport.Tuning();
            S(states, "ALFA").IsPlayerFaction = true;
            S(states, "ALFA").Relations["BRAV"] = -0.9; S(states, "BRAV").Relations["ALFA"] = -0.9;
            Assert.Empty(Run(Desk(new StandingStoryDetector()), states, world, t, T0, T0.AddHours(3)));
        }

        [Fact]
        public void Trends_AFallenSubjectClosesItsStoryWithoutAHeadline()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV");
            FactionTuning t = TestSupport.Tuning();
            War(states, "ALFA", "BRAV", 0.6, 0.6);
            NewsDesk desk = Desk(new WarWearyStoryDetector());
            Assert.Single(Run(desk, states, world, t, T0, T0.AddHours(1)));
            S(states, "BRAV").DormantUntilUtc = T0.AddDays(30);
            Assert.Empty(Run(desk, states, world, t, T0.AddHours(1), T0.AddHours(3)));
            Assert.False(desk.Stories.Get("war-weary|ALFA|BRAV").IsOpen);
        }

        // ---- templates ----

        [Fact]
        public void Templates_EveryCandidateTheTrendDetectorsMakeHasAWireRow()
        {
            var cells = new List<NewsCandidate>();
            Action<NewsArchetype, int, NewsCandidateKind, string, int> add = (a, stage, kind, cls, arity) =>
                cells.Add(new NewsCandidate { Archetype = a, Stage = stage, Kind = kind, MomentumClass = cls, Subjects = new string[arity] });
            foreach (NewsArchetype a in new[] { NewsArchetype.Hoard, NewsArchetype.Border, NewsArchetype.WarWeary, NewsArchetype.Standing })
            {
                int arity = a == NewsArchetype.Hoard ? 1 : 2;
                int top = a == NewsArchetype.WarWeary || a == NewsArchetype.Standing ? 2 : 3;
                for (int stage = 1; stage <= top; stage++)
                {
                    add(a, stage, NewsCandidateKind.Stage, null, arity);
                    add(a, stage, NewsCandidateKind.Resolved, null, arity);
                    if (stage < top && a != NewsArchetype.Standing) add(a, stage, NewsCandidateKind.Stage, NewsMomentum.Eased, arity);
                    if (!NewsMomentum.RunsLong(a, stage)) continue;
                    foreach (int d in new[] { 1, 0, -1 })
                    {
                        add(a, stage, NewsCandidateKind.Ongoing, NewsMomentum.Class(a, d), arity);
                        if (d != 0) add(a, stage, NewsCandidateKind.Tide, NewsMomentum.Class(a, d), arity);
                    }
                }
            }
            add(NewsArchetype.Ranking, RankingStoryDetector.Landholder, NewsCandidateKind.Standing, null, 1);
            add(NewsArchetype.Ranking, RankingStoryDetector.Wealthiest, NewsCandidateKind.Standing, null, 1);
            add(NewsArchetype.Ranking, RankingStoryDetector.Rivals, NewsCandidateKind.Standing, null, 2);
            add(NewsArchetype.Ranking, RankingStoryDetector.Partners, NewsCandidateKind.Standing, null, 2);
            foreach (NewsCandidate c in cells)
                Assert.True(NewsTemplates.Find(c, NewsVoice.Wire) != null,
                    "no wire row for " + c.Archetype + "/" + c.Stage + "/" + c.Kind + "/" + c.MomentumClass);

            var repeated = new NewsCandidate { Archetype = NewsArchetype.StationTaken, Kind = NewsCandidateKind.Event, Subjects = new string[2], Merged = 2 };
            Assert.True(NewsTemplates.Find(repeated, NewsVoice.Wire).Repeated);
        }

        [Fact]
        public void Ladder_ClimbsAndFallsWithAGapBelowEachEnter()
        {
            double[] e = { 0.2, 0.4, 0.6 };
            Assert.Equal(0, TrendStoryDetector.LadderTarget(0, 0.19, e, 0.05));
            Assert.Equal(2, TrendStoryDetector.LadderTarget(0, 0.45, e, 0.05));
            Assert.Equal(2, TrendStoryDetector.LadderTarget(2, 0.36, e, 0.05));   // inside the gap
            Assert.Equal(1, TrendStoryDetector.LadderTarget(2, 0.34, e, 0.05));
            Assert.Equal(0, TrendStoryDetector.LadderTarget(3, 0.10, e, 0.05));
            Assert.Equal(3, TrendStoryDetector.LadderTarget(1, 0.99, e, 0.05));
        }
    }
}
