using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The counted and economic trends (<c>piracy</c>, <c>fortunes</c>, <c>trade-ties</c>,
    /// <c>insolvent</c>), <c>bank-policy</c>, and the quiet floor's ranking rule
    /// (docs/news-broadcasts.md, Trend stories, Long-running stories, The budget). Every run has a fixed
    /// world and a hand-advanced clock.</summary>
    public class NewsMoreTrendsTests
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
            return NewsTrendTests.Watching(new NewsDesk(detectors.ToList()));
        }

        private static FactionState S(List<FactionState> states, string tag) { return states.First(s => s.Tag == tag); }

        private static FactionEvent Ev(FactionEventKind kind, string actor, string other)
        {
            return new FactionEvent { Kind = kind, ActorTag = actor, OtherTag = other };
        }

        /// <summary>Steps the desk once per beat over [<paramref name="from"/>, <paramref name="to"/>):
        /// <paramref name="each"/> runs first, then whatever <paramref name="events"/> returns is handed to
        /// the desk stamped with the beat's time.</summary>
        private static List<NewsItem> Run(NewsDesk desk, List<FactionState> states, WorldModel world, FactionTuning t,
                                          DateTime from, DateTime to, Action<DateTime> each = null,
                                          Func<DateTime, IEnumerable<FactionEvent>> events = null)
        {
            var items = new List<NewsItem>();
            for (DateTime now = from; now < to; now += Beat)
            {
                world.UtcNow = now;
                if (each != null) each(now);
                var inputs = new NewsInputs();
                if (events != null)
                    foreach (FactionEvent e in events(now))
                    {
                        FactionEvent stamped = e;
                        stamped.Utc = now;
                        inputs.AddEvent(stamped);
                    }
                items.AddRange(desk.Step(states, world, t, inputs));
            }
            return items;
        }

        /// <summary>True on the beats that fall every <paramref name="minutes"/> from <see cref="T0"/>.</summary>
        private static bool Every(DateTime now, double minutes)
        {
            double k = (now - T0).TotalMinutes / minutes;
            return Math.Abs(k - Math.Round(k)) < 1e-9;
        }

        private static double H(DateTime now) { return (now - T0).TotalHours; }

        private static IEnumerable<FactionEvent> One(FactionEvent e) { return new[] { e }; }

        private static readonly FactionEvent[] None = new FactionEvent[0];

        private static void Move(WorldModel world, string winner, string loser, int count)
        {
            foreach (SpatialNode n in world.Graph.OwnedBy(loser).OrderBy(x => x.Id, StringComparer.Ordinal).Take(count).ToList())
                n.OwnerFactionTag = winner;
        }

        private static string Shape(IEnumerable<NewsItem> items)
        {
            return string.Join(" ", items.Select(i => i.StoryKey + ":" + i.Kind + i.Stage));
        }

        // ---- piracy ----

        [Fact]
        public void Piracy_PirateRaidsOpenTheStoryOnce_OthersDoNot_AndItSubsidesAfterAQuietWindow_CreditingTheDefender()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV", "SPRT");
            FactionTuning t = TestSupport.Tuning();
            t.NewsQuietHours = 1000;   // no early ongoing item for the quiet floor
            NewsDesk desk = Desk(new PiracyStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(24), null, now =>
            {
                double h = H(now);
                if (h < 6 && Every(now, 30)) return One(Ev(FactionEventKind.RaidResolved, "ALFA", "BRAV"));   // not a pirate
                if (h >= 6 && h < 10 && Every(now, 30))
                    return One(Ev(h >= 8 && Every(now, 60) ? FactionEventKind.RaidRepelled : FactionEventKind.RaidResolved,
                                  "SPRT", h >= 8 && Every(now, 60) ? "BRAV" : "ALFA"));
                return None;
            });

            Assert.Equal("piracy:Stage1 piracy:Resolved1", Shape(items));
            // The fourth pirate raid lands at 7:30; the dwell is half an hour.
            Assert.Equal(T0.AddHours(8), items[0].Utc);
            Assert.Null(items[0].Subjects);
            // Subsides once a whole window has passed without a raid, crediting who stopped the most.
            Assert.True(items[1].Utc >= T0.AddHours(16), items[1].Utc.ToString("o"));
            Assert.Equal(new[] { "BRAV" }, items[1].Subjects);
        }

        [Fact]
        public void Piracy_RunsLong_WorseningOngoingAfterTheRefresh_ThenATideWhenItAbates()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV", "SPRT");
            FactionTuning t = TestSupport.Tuning();
            t.NewsQuietHours = 1000;   // the refresh path, not the quiet floor's
            NewsDesk desk = Desk(new PiracyStoryDetector());
            // Hourly on day one, every 20 minutes on day two, every three hours from hour 36.
            Func<DateTime, IEnumerable<FactionEvent>> raids = now =>
            {
                double h = H(now);
                double every = h < 24 ? 60 : h < 36 ? 20 : 180;
                return Every(now, every) ? One(Ev(FactionEventKind.RaidResolved, "SPRT", "ALFA")) : None;
            };

            List<NewsItem> day = Run(desk, states, world, t, T0, T0.AddHours(30), null, raids);
            Assert.Equal("piracy:Stage1 piracy:Ongoing1", Shape(day));
            Assert.Equal(NewsMomentum.Worsening, desk.Stories.Get("piracy").LastMomentumClass);
            Assert.True(day[1].Utc - day[0].Utc >= TimeSpan.FromHours(t.NewsRefreshHours));

            List<NewsItem> after = Run(desk, states, world, t, T0.AddHours(30), T0.AddHours(48), null, raids);
            NewsItem tide = Assert.Single(after);
            Assert.Equal(NewsCandidateKind.Tide, tide.Kind);
            Assert.True(tide.Utc - day[1].Utc < TimeSpan.FromHours(t.NewsRefreshHours), "the tide waits for no refresh");
            Assert.Equal(NewsMomentum.Abating, desk.Stories.Get("piracy").LastMomentumClass);
        }

        // ---- insolvent ----

        [Fact]
        public void Insolvent_PinnedAtTheFloorOpensOnce_AndRecoversOnlyPastTheExit()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            double enter, exit;
            Assert.True(InsolventStoryDetector.Thresholds(t, out enter, out exit));
            NewsDesk desk = Desk(new InsolventStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(10), now =>
            {
                double h = H(now);
                double headroom = h < 3 ? 0 : h < 6 ? (enter + exit) / 2 : exit;   // pinned, half way back, recovered
                world.SetTreasury("ALFA", t.InsolvencyFloor + (long)headroom);
            });
            Assert.Equal("insolvent|ALFA:Stage1 insolvent|ALFA:Resolved1", Shape(items));
            Assert.Equal(T0.AddMinutes(t.NewsTrendDwellMinutes), items[0].Utc);
            Assert.True(items[1].Utc >= T0.AddHours(6));
        }

        [Fact]
        public void Insolvent_RunsLong_ClimbingBackIsTheRecoveringClass()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            t.NewsQuietHours = 1000;
            double enter, exit;
            InsolventStoryDetector.Thresholds(t, out enter, out exit);
            NewsDesk desk = Desk(new InsolventStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(26), now =>
            {
                double h = H(now);
                double headroom = h < 2 ? 0 : 0.6 * exit * (h - 2) / 24.0;   // climbing, still short of the exit
                world.SetTreasury("ALFA", t.InsolvencyFloor + (long)headroom);
            });
            Assert.Equal("insolvent|ALFA:Stage1 insolvent|ALFA:Ongoing1", Shape(items));
            Assert.Equal(NewsMomentum.Recovering, desk.Stories.Get("insolvent|ALFA").LastMomentumClass);
            Assert.DoesNotMatch(new Regex("[0-9]"), items[1].Headline);
        }

        [Fact]
        public void Insolvent_IgnoresPlayerAndPirateFactions()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV", "SPRT");
            FactionTuning t = TestSupport.Tuning();
            S(states, "ALFA").IsPlayerFaction = true;
            List<NewsItem> items = Run(Desk(new InsolventStoryDetector()), states, world, t, T0, T0.AddHours(3), now =>
            {
                world.SetTreasury("ALFA", t.InsolvencyFloor);
                world.SetTreasury("SPRT", t.InsolvencyFloor);
            });
            Assert.Empty(items);
        }

        // ---- fortunes ----

        [Fact]
        public void Fortunes_ComparesWithOneWindowAgo_TheGainerExpandsAndTheLoserRetreats_ThenBothSteady()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 8, "ALFA", "BRAV", "CHAR");
            Move(world, "BRAV", "ALFA", 4);   // ALFA 4, BRAV 12
            FactionTuning t = TestSupport.Tuning();
            NewsDesk desk = Desk(new FortunesStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(20), now =>
            {
                if (now == T0.AddHours(8)) Move(world, "ALFA", "BRAV", 3);   // ALFA 7 (+75%), BRAV 9 (-25%)
            });
            Assert.Equal("fortunes|ALFA:Stage1 fortunes|BRAV:Stage2 fortunes|ALFA:Resolved1 fortunes|BRAV:Resolved2",
                         Shape(items.OrderBy(i => i.Utc).ThenBy(i => i.StoryKey, StringComparer.Ordinal)));
            TimeSpan dwell = TimeSpan.FromMinutes(t.NewsTrendDwellMinutes * FortunesStoryDetector.DwellFactor);
            Assert.All(items.Take(2), i => Assert.Equal(T0.AddHours(8) + dwell, i.Utc));
            // Steady once the gain is a whole window old.
            Assert.All(items.Skip(2), i => Assert.Equal(T0.AddHours(8 + t.NewsTrendWindowHours) + dwell, i.Utc));
        }

        [Fact]
        public void Fortunes_NothingIsComparedBeforeAWindowOfSamples()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 8, "ALFA", "BRAV");
            FactionTuning t = TestSupport.Tuning();
            List<NewsItem> items = Run(Desk(new FortunesStoryDetector()), states, world, t, T0, T0.AddHours(t.NewsTrendWindowHours), now =>
            {
                if (now == T0.AddHours(1)) Move(world, "ALFA", "BRAV", 4);
            });
            Assert.Empty(items);
        }

        [Fact]
        public void Fortunes_AFactionLeftWithNoStationIsNotInRetreat()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 8, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            List<NewsItem> items = Run(Desk(new FortunesStoryDetector()), states, world, t, T0, T0.AddHours(12), now =>
            {
                if (now == T0.AddHours(8)) Move(world, "BRAV", "ALFA", 8);
            });
            Assert.Equal("fortunes|BRAV:Stage1", Shape(items));
        }

        [Fact]
        public void Fortunes_Target_NeedsThreeStationsAndAQuarter_AndHoldsWhileStillUp()
        {
            Assert.Equal(0, FortunesStoryDetector.Target(0, 22, 20));   // +2: too few stations
            Assert.Equal(0, FortunesStoryDetector.Target(0, 23, 20));   // +3 but 15%
            Assert.Equal(1, FortunesStoryDetector.Target(0, 25, 20));
            Assert.Equal(2, FortunesStoryDetector.Target(0, 15, 20));
            Assert.Equal(1, FortunesStoryDetector.Target(1, 21, 20));   // still up: holds
            Assert.Equal(0, FortunesStoryDetector.Target(1, 20, 20));
            Assert.Equal(2, FortunesStoryDetector.Target(1, 14, 20));   // straight into retreat
            Assert.Equal(1, FortunesStoryDetector.Target(0, 3, 0));     // from nothing
        }

        // ---- trade-ties ----

        [Fact]
        public void TradeTies_BoomsPastEnter_HoldsAboveExit_AndSlowsOnlyBelowIt()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 2, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            S(states, "CHAR").IsPlayerFaction = true;
            NewsDesk desk = Desk(new TradeTiesStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(24), null, now =>
            {
                double h = H(now);
                var list = new List<FactionEvent>();
                if (Every(now, 30)) list.Add(Ev(FactionEventKind.TradeResolved, "CHAR", "BRAV"));   // a player faction: never a story
                if (h < 6 && Every(now, 30)) list.Add(Ev(FactionEventKind.TradeResolved, h < 3 ? "ALFA" : "BRAV", h < 3 ? "BRAV" : "ALFA"));
                else if (h >= 6 && h < 12 && Every(now, 90)) list.Add(Ev(FactionEventKind.TradeResolved, "ALFA", "BRAV"));
                return list;
            });
            Assert.Equal("trade-ties|ALFA|BRAV:Stage1 trade-ties|ALFA|BRAV:Resolved1", Shape(items));
            // The eighth trade settles at 3:30 (either way round counts); the dwell is half an hour.
            Assert.Equal(T0.AddHours(4), items[0].Utc);
            Assert.True(items[1].Utc > T0.AddHours(12), items[1].Utc.ToString("o"));
        }

        // ---- bank-policy ----

        /// <summary>A world whose income pass sets the bank's mode from one faction's treasury: 500 is
        /// below the target (expand), 1,040 inside the band (hold), 1,200 above it (contract).</summary>
        private static WorldModel BankWorld(out FactionState[] states)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            world.HoldingCostOn = false;
            FactionTuning t = world.Tuning;
            t.UpkeepPerSource = 0; t.DebtInterestRate = 0; t.LoanAmount = 0;
            t.BaseYield = 0; t.OreYield = 0; t.ProcessedGoodYield = 0; t.UpkeepOre = 0; t.UpkeepProcessedGood = 0;
            t.CentralBankGrantAmount = 0; t.CentralBankSupportLoanAmount = 0;
            t.CentralBankGrantTreasuryBuffer = 0; t.CentralBankGrantRunwayTicks = 0; t.CentralBankGrantCollateralFraction = 0;
            t.CentralBankSupportTreasuryBuffer = 0; t.CentralBankSupportRunwayTicks = 0;
            t.CentralBankReserveRatio = 1.0; t.CentralBankMaxAdjustmentFractionPerTick = 0.1;
            t.CentralBankTerritoryNodeValue = 1000; t.CentralBankFoundedNodeValue = 0; t.CentralBankCapabilityLevelValue = 0;
            t.CentralBankShipValue = 1000; t.CentralBankContractionBand = 0.05;
            SpatialNode n = world.Graph.Add(new Vec3(0, 0, 0), 0.5, "A1");
            n.OwnerFactionTag = "A";
            n.HoldStrength = 0.8;
            states = new[] { new FactionState { Tag = "A", PersonalityId = "default" } };
            return world;
        }

        [Fact]
        public void BankPolicy_TheFirstModeIsABaseline_AShortFlipIsNothing_AndAChangeThatHoldsPublishesOnce()
        {
            FactionState[] roster;
            WorldModel world = BankWorld(out roster);
            FactionTuning t = world.Tuning;
            var states = roster.ToList();
            NewsDesk desk = Desk(new BankPolicyStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(16), now =>
            {
                double h = H(now);
                long treasury = h < 3 ? 1040 : h < 4 ? 1200 : h < 6 ? 1040 : 500;   // hold, a one-hour contract, hold, expand
                world.SetTreasury("A", treasury);
                world.AccrueIncome(roster);
            });
            NewsItem item = Assert.Single(items);
            Assert.Equal("expand", world.LastPolicyMode);
            Assert.Equal(NewsArchetype.BankPolicy, item.Archetype);
            Assert.Equal(BankPolicyStoryDetector.Expand, item.Stage);
            Assert.Equal("bank-policy", item.StoryKey);
            Assert.Equal(T0.AddHours(6).AddMinutes(4 * t.NewsTrendDwellMinutes), item.Utc);
            Assert.DoesNotMatch(new Regex("[0-9]"), item.Headline);
        }

        // ---- the quiet floor's rankings ----

        [Fact]
        public void QuietFloor_ARankingRepublishesOnlyWhenItsAnswerChanged_AndNotInsideTheRefresh()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 3, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            Move(world, "ALFA", "CHAR", 1);   // ALFA 4, BRAV 3, CHAR 2
            NewsDesk desk = Desk(new RankingStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(60), now =>
            {
                if (now == T0.AddHours(3)) Move(world, "BRAV", "ALFA", 2);   // BRAV 5, ALFA 2
            });
            Assert.Equal("ranking-landholder|ALFA:Standing1 ranking-landholder|BRAV:Standing1", Shape(items));
            Assert.Equal(T0.AddHours(2), items[0].Utc);
            Assert.Equal(items[0].Utc.AddHours(t.NewsRefreshHours), items[1].Utc);
            Assert.Equal("BRAV", desk.Rankings.Get("landholder").Answer);
        }

        [Fact]
        public void QuietFloor_ATieIsNoChange_AndAFirstTieNamesTheLowerTagAsAmongTheLeaders()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 3, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            Move(world, "ALFA", "CHAR", 1);
            NewsDesk desk = Desk(new RankingStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(60), now =>
            {
                if (now == T0.AddHours(3)) Move(world, "BRAV", "CHAR", 1);   // ALFA 4, BRAV 4: tied
            });
            Assert.Equal("ranking-landholder|ALFA:Standing1", Shape(items));

            // A fresh desk that has never published the ranking names the lower tag, worded as a tie.
            NewsDesk fresh = Desk(new RankingStoryDetector());
            NewsItem first = Assert.Single(Run(fresh, states, world, t, T0.AddHours(60), T0.AddHours(63)));
            Assert.Equal("ranking-landholder|ALFA", first.StoryKey);
            Assert.True(first.Headline.Contains("among") || first.Headline.StartsWith("No faction holds more"), first.Headline);
            Assert.Equal("ALFA" + RankingStoryDetector.TiedMark, fresh.Rankings.Get("landholder").Answer);
        }

        [Fact]
        public void QuietFloor_TheBankModeIsARanking()
        {
            FactionState[] roster;
            WorldModel world = BankWorld(out roster);
            var states = roster.Concat(new[] { new FactionState { Tag = "B", PersonalityId = "default" } }).ToList();
            world.SetTreasury("A", 1200);
            world.AccrueIncome(roster);
            // A also leads the treasuries; that ranking goes out on the first quiet spell, the bank's on the next.
            List<NewsItem> items = Run(Desk(new RankingStoryDetector()), states, world, world.Tuning, T0, T0.AddHours(5));
            NewsItem item = Assert.Single(items, i => i.StoryKey == "ranking-bank");
            Assert.Null(item.Subjects);
            Assert.Contains("draining money from circulation", item.Headline);
        }

        [Fact]
        public void QuietFloor_RankingMemorySurvivesARestart()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 3, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            Move(world, "ALFA", "CHAR", 1);
            NewsDesk desk = Desk(new RankingStoryDetector());
            Assert.Single(Run(desk, states, world, t, T0, T0.AddHours(3)));

            string json = JsonConvert.SerializeObject(desk.ToDoc());
            Assert.Contains("\"Rankings\"", json);
            NewsDesk reloaded = Desk(new RankingStoryDetector());
            reloaded.Load(JsonConvert.DeserializeObject<NewsDoc>(json), t);
            Assert.Empty(Run(reloaded, states, world, t, T0.AddHours(30), T0.AddHours(40)));
        }

        [Fact]
        public void QuietFloor_AnOpenLongRunningStoryFillsTheFloorBeforeItsRefresh_ButNotInsideTheNoveltyWindow()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 3, "ALFA", "BRAV", "CHAR");
            FactionTuning t = TestSupport.Tuning();
            Move(world, "BRAV", "CHAR", 1);   // BRAV the landholder; BRAV and CHAR tied for the treasury
            NewsDesk desk = Desk(new InsolventStoryDetector(), new RankingStoryDetector());
            List<NewsItem> items = Run(desk, states, world, t, T0, T0.AddHours(13), now =>
            {
                world.SetTreasury("ALFA", t.InsolvencyFloor);
                if (now == T0.AddHours(5)) { S(states, "BRAV").Relations["CHAR"] = -0.9; S(states, "CHAR").Relations["BRAV"] = -0.9; }
            });

            Assert.Equal("insolvent|ALFA:Stage1 ranking-landholder|BRAV:Standing1 ranking-wealthiest|BRAV:Standing2"
                         + " insolvent|ALFA:Ongoing1 ranking-rivals|BRAV|CHAR:Standing3 insolvent|ALFA:Ongoing1", Shape(items));
            DateTime opened = items[0].Utc;
            // Inside the novelty window the floor takes rankings; past it, long before the refresh, the
            // ongoing item, ahead of the rivals ranking that was also waiting.
            Assert.Equal(opened.AddHours(t.NewsQuietHours), items[1].Utc);
            Assert.Equal(opened.AddHours(t.NewsNoveltyHours), items[3].Utc);
            Assert.Equal(items[3].Utc.AddHours(t.NewsQuietHours), items[4].Utc);
            Assert.Equal(items[3].Utc.AddHours(t.NewsNoveltyHours), items[5].Utc);
        }

        // ---- shared ----

        [Fact]
        public void StoryKey_PiracyAndBankPolicyCarryNoTags()
        {
            Assert.Equal("piracy", NewsArchetypes.StoryKey(NewsArchetype.Piracy, new[] { "BRAV" }));
            Assert.Equal("bank-policy", NewsArchetypes.StoryKey(NewsArchetype.BankPolicy, 1, new string[0]));
            Assert.Equal("trade-ties|ALFA|BRAV", NewsArchetypes.StoryKey(NewsArchetype.TradeTies, new[] { "BRAV", "ALFA" }));
        }

        [Fact]
        public void Momentum_PiracyAndInsolventClassesAndDirections()
        {
            Assert.True(NewsMomentum.RunsLong(NewsArchetype.Piracy, 1));
            Assert.True(NewsMomentum.RunsLong(NewsArchetype.Insolvent, 1));
            Assert.False(NewsMomentum.RunsLong(NewsArchetype.Fortunes, 1));
            Assert.False(NewsMomentum.RunsLong(NewsArchetype.TradeTies, 1));
            Assert.Equal(NewsMomentum.Worsening, NewsMomentum.Class(NewsArchetype.Piracy, 1));
            Assert.Equal(NewsMomentum.Steady, NewsMomentum.Class(NewsArchetype.Piracy, 0));
            Assert.Equal(NewsMomentum.Abating, NewsMomentum.Class(NewsArchetype.Piracy, -1));
            Assert.Equal(NewsMomentum.Recovering, NewsMomentum.Class(NewsArchetype.Insolvent, 1));
            Assert.Equal(NewsMomentum.Stuck, NewsMomentum.Class(NewsArchetype.Insolvent, 0));
            Assert.Equal(NewsMomentum.Deepening, NewsMomentum.Class(NewsArchetype.Insolvent, -1));
            foreach (int d in new[] { 1, -1 })
            {
                Assert.Equal(d, NewsMomentum.DirectionOf(NewsMomentum.Class(NewsArchetype.Piracy, d)));
                Assert.Equal(d, NewsMomentum.DirectionOf(NewsMomentum.Class(NewsArchetype.Insolvent, d)));
            }
        }

        [Fact]
        public void Templates_EveryCandidateTheNewDetectorsMakeHasAWireRow_AndEveryVoicedCellFallsBackToIt()
        {
            var cells = new List<NewsCandidate>();
            Action<NewsArchetype, int, NewsCandidateKind, string, int> add = (a, stage, kind, cls, arity) =>
                cells.Add(new NewsCandidate { Archetype = a, Stage = stage, Kind = kind, MomentumClass = cls, Subjects = new string[arity] });
            foreach (NewsArchetype a in new[] { NewsArchetype.Piracy, NewsArchetype.Insolvent })
            {
                int arity = a == NewsArchetype.Piracy ? 0 : 1;
                add(a, 1, NewsCandidateKind.Stage, null, arity);
                add(a, 1, NewsCandidateKind.Resolved, null, arity);
                foreach (int d in new[] { 1, 0, -1 })
                {
                    add(a, 1, NewsCandidateKind.Ongoing, NewsMomentum.Class(a, d), arity);
                    if (d != 0) add(a, 1, NewsCandidateKind.Tide, NewsMomentum.Class(a, d), arity);
                }
            }
            add(NewsArchetype.Piracy, 1, NewsCandidateKind.Resolved, null, 1);   // credited
            foreach (int stage in new[] { FortunesStoryDetector.Expanding, FortunesStoryDetector.Retreat })
            {
                add(NewsArchetype.Fortunes, stage, NewsCandidateKind.Stage, null, 1);
                add(NewsArchetype.Fortunes, stage, NewsCandidateKind.Resolved, null, 1);
            }
            add(NewsArchetype.TradeTies, 1, NewsCandidateKind.Stage, null, 2);
            add(NewsArchetype.TradeTies, 1, NewsCandidateKind.Resolved, null, 2);
            foreach (int stage in new[] { BankPolicyStoryDetector.Expand, BankPolicyStoryDetector.Hold, BankPolicyStoryDetector.Contract })
                add(NewsArchetype.BankPolicy, stage, NewsCandidateKind.Event, null, 0);
            add(NewsArchetype.Ranking, RankingStoryDetector.Bank, NewsCandidateKind.Standing, null, 0);

            foreach (NewsCandidate c in cells)
                Assert.True(NewsTemplates.Find(c, NewsVoice.Wire) != null,
                    "no wire row for " + c.Archetype + "/" + c.Stage + "/" + c.Kind + "/" + c.MomentumClass + "/" + c.Subjects.Length);

            // A cell given a speaker role has at least one voiced row; any voice it lacks falls back to the wire.
            foreach (NewsCandidate c in cells)
            {
                int index;
                NewsSpeakerRole role = NewsVoiceSelector.RoleOf(c.Archetype, c.Kind, c.Stage, c.Subjects.Length, out index);
                bool voiced = new[] { NewsVoice.Official, NewsVoice.Business, NewsVoice.Populist, NewsVoice.Bellicose }
                    .Any(v => NewsTemplates.Find(c, v) != null);
                if (voiced) Assert.NotEqual(NewsSpeakerRole.None, role);
            }
            Assert.Equal(NewsSpeakerRole.Partners, NewsVoiceSelector.RoleOf(NewsArchetype.TradeTies, NewsCandidateKind.Stage, 1, 2, out _));
            Assert.Equal(NewsSpeakerRole.Bystander, NewsVoiceSelector.RoleOf(NewsArchetype.Insolvent, NewsCandidateKind.Stage, 1, 1, out _));
            Assert.Equal(NewsSpeakerRole.Winner, NewsVoiceSelector.RoleOf(NewsArchetype.Piracy, NewsCandidateKind.Resolved, 1, 1, out _));
            Assert.Equal(NewsSpeakerRole.None, NewsVoiceSelector.RoleOf(NewsArchetype.Piracy, NewsCandidateKind.Resolved, 1, 0, out _));
        }

        /// <summary>
        /// A week of every new story at once through the default desk, with sentinel node ids and amounts
        /// on the events: no headline carries a digit, the sentinel, or a tag outside its subjects, and
        /// every one rendered (none rejected for a missing template or slot).
        /// </summary>
        [Fact]
        public void Disclosure_TheNewStoriesCarryNoFigureNoNodeAndNoUnnamedFaction()
        {
            List<FactionState> states;
            string[] tags = { "ALFA", "BRAV", "CHAR", "DELT", "ECHO", "SPRT" };
            WorldModel world = World(out states, 8, tags);
            FactionTuning t = TestSupport.Tuning();
            t.NewsPerHourMax = 100000;
            t.NewsBurst = 1000;
            const string Node = "NODE-SENTINEL-XQ";
            const long Amount = 987654321;
            var desk = NewsTrendTests.Watching(new NewsDesk());
            var items = new List<NewsItem>();
            for (DateTime now = T0; now < T0.AddDays(4); now += Beat)
            {
                world.UtcNow = now;
                double h = H(now);
                if (h < 30) world.SetTreasury("DELT", t.InsolvencyFloor);
                else world.SetTreasury("DELT", 10 * Amount);
                if (now == T0.AddHours(8)) Move(world, "ALFA", "BRAV", 4);
                var inputs = new NewsInputs();
                Action<FactionEventKind, string, string> ev = (k, a, o) =>
                    inputs.AddEvent(new FactionEvent { Kind = k, ActorTag = a, OtherTag = o, NodeId = Node, Amount = Amount, Ratio = 0.5, Utc = now });
                if (h < 20 && Every(now, 30)) ev(FactionEventKind.RaidResolved, "SPRT", "CHAR");
                if (h < 20 && Every(now, 60)) ev(FactionEventKind.RaidRepelled, "SPRT", "ECHO");
                if (h < 20 && Every(now, 20)) ev(FactionEventKind.TradeResolved, "BRAV", "CHAR");
                items.AddRange(desk.Step(states, world, t, inputs));
            }
            foreach (NewsArchetype a in new[] { NewsArchetype.Piracy, NewsArchetype.Insolvent, NewsArchetype.Fortunes, NewsArchetype.TradeTies })
                Assert.Contains(items, i => i.Archetype == a);
            Assert.Equal(0, desk.Stats.Rejected);
            var digits = new Regex("[0-9]");
            foreach (NewsItem item in items)
            {
                Assert.False(digits.IsMatch(item.Headline), item.Headline);
                Assert.DoesNotContain(Node, item.Headline, StringComparison.Ordinal);
                foreach (string tag in tags)
                    if (item.Headline.IndexOf(tag, StringComparison.Ordinal) >= 0)
                        Assert.Contains(tag, item.Subjects ?? new string[0]);
            }
        }
    }
}
