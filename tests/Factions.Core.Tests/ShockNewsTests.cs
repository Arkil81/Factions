using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks in the news (docs/world-shocks.md, Reporting through the news desk, and the
    /// News testing bullet): a notice becomes a candidate with word-only slots, a dry shock reaches no
    /// candidate and no broadcast, a brewing notice publishes its lead once, every shock row resolves
    /// and discloses nothing.</summary>
    public class ShockNewsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);
        private static readonly string[] Tags = { "ALFA", "BRAV", "CHAR", "DELT" };
        private static readonly Regex Digits = new Regex("[0-9]");
        private const string NodeSentinel = "NODE-SENTINEL-XQ";
        private const long IdSentinel = 987654321;

        // ---- the world (as ShockEngineTests: ALFA dominant, BRAV weak beside it, DELT beside open ore) ----

        private static WorldModel World(out List<FactionState> states, FactionTuning t)
        {
            WorldModel world = TestSupport.World(5);
            world.Tuning = t;
            world.UtcNow = T0;
            states = new List<FactionState>();
            int[] counts = { 8, 4, 4, 4 };
            long[] money = { 900000, 20000, 30000, 50000 };
            string[] pers = { "mercantile", "settler", "settler", "default" };
            int[] hulls = { 10, 0, 2, 6 };
            for (int f = 0; f < Tags.Length; f++)
            {
                for (int i = 0; i < counts[f]; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 1000.0 + i * 10.0, 0, 0), 0.5, "N-" + Tags[f] + "-" + i);
                    n.OwnerFactionTag = Tags[f];
                    n.HoldStrength = 0.8;
                    if (Tags[f] != "CHAR") Ore(n);
                    if (i > 0) Link(world, "N-" + Tags[f] + "-" + (i - 1), n.Id);
                }
                if (hulls[f] > 0) world.Graph.Nodes["N-" + Tags[f] + "-0"].ShipStock["Hull"] = hulls[f];
                world.SetTreasury(Tags[f], money[f]);
                var st = new FactionState { Tag = Tags[f], PersonalityId = pers[f], RngSeed = 3 + f };
                foreach (string o in Tags) if (o != Tags[f]) st.Relations[o] = 0.1;
                states.Add(st);
            }
            Link(world, "N-ALFA-7", "N-BRAV-0");
            Link(world, "N-BRAV-3", "N-DELT-0");
            SpatialNode open = world.Graph.Add(new Vec3(5000, 0, 0), 0.5, "OPEN-0");
            Ore(open);
            open.Richness = 0.9;
            Link(world, "N-DELT-3", "OPEN-0");
            return world;
        }

        private static void Ore(SpatialNode n)
        {
            n.Deposit = new NodeDeposit();
            n.Deposit.Entries.Add(new DepositEntry("Iron", 6000, 6000));
            n.Deposit.PointsExamined = 200000;
            n.Richness = 0.5;
        }

        private static void Link(WorldModel world, string a, string b)
        {
            world.Graph.Nodes[a].Neighbors.Add(b);
            world.Graph.Nodes[b].Neighbors.Add(a);
        }

        private static FactionTuning Tuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ShockWarmupDays = 0;
            t.NewsPerHourMax = 100000;
            t.NewsBurst = 1000;
            return t;
        }

        private static ShockEngine Engine(FactionTuning t, bool armed)
        {
            var e = new ShockEngine();
            e.Load(null, t, 4242);
            if (armed)
            {
                ShocksDoc doc = e.ToDoc();
                doc.Mode = ShockMode.Armed;
                doc.GrantsArmed = true;
                e.Load(doc, t, 4242);
            }
            return e;
        }

        private static NewsDesk Desk() { return new NewsDesk(new List<INewsDetector>()); }

        /// <summary>
        /// Steps the engine and the desk every five minutes for <paramref name="hours"/>, every faction
        /// idling, routing each step's notices to the desk as the host does (engine first, then the desk,
        /// in one pass). Returns every notice and every broadcast.
        /// </summary>
        private static void Drive(ShockEngine e, NewsDesk desk, WorldModel world, List<FactionState> states, FactionTuning t,
                                  double hours, List<ShockNotice> notices, List<NewsItem> items)
        {
            var inputs = new ShockInputs();
            int ticks = (int)Math.Round(hours * 12);
            for (int i = 0; i < ticks; i++)
            {
                world.UtcNow = world.UtcNow + Tick;
                foreach (string tag in Tags) inputs.OnDecision(tag, ActionKind.Idle);
                IList<ShockNotice> n = e.Step(states, world, t, inputs);
                notices.AddRange(n);
                ShockStories.Submit(desk, n, states);
                items.AddRange(desk.Step(states, world, t, new NewsInputs()));
            }
        }

        private static ShockNotice Notice(ShockKind kind, ShockPhase phase, bool began = true, string reason = null)
        {
            return new ShockNotice
            {
                ShockId = IdSentinel,
                Kind = kind,
                Phase = phase,
                Subjects = new[] { "ALFA", "BRAV", "CHAR", "DELT" },
                Reason = reason ?? (phase == ShockPhase.Ended ? "breaker" : null),
                Scope = ShockStories.NamesCommodity(kind) ? ShockScope.Item("MyObjectBuilder_Ingot/Iron") : ShockScope.Node(NodeSentinel),
                Began = began,
                Utc = T0,
            };
        }

        private static IEnumerable<ShockNotice> EveryNotice()
        {
            foreach (ShockKind k in ShockStories.ReportedKinds())
            {
                yield return Notice(k, ShockPhase.Brewing);
                yield return Notice(k, ShockPhase.Ramp);
                yield return Notice(k, ShockPhase.Ended, true, "expired");
                yield return Notice(k, ShockPhase.Ended, false, "breaker");
            }
        }

        // ---- notice to candidate ----

        [Fact]
        public void Notice_BecomesACandidateWithWordOnlySlots()
        {
            int made = 0;
            foreach (ShockNotice n in EveryNotice())
            {
                NewsCandidate c = ShockStories.FromNotice(n, null);
                bool announced = ShockStories.IsAnnounced(n.Kind);
                if ((n.Phase == ShockPhase.Brewing || (n.Phase == ShockPhase.Ended && !n.Began)) && !announced)
                {
                    Assert.Null(c);
                    continue;
                }
                Assert.NotNull(c);
                made++;
                Assert.Equal((int)(byte)n.Kind, c.Stage);
                Assert.Equal(ShockStories.Arity(n.Kind), c.Subjects.Length);
                Assert.Equal(n.Subjects.Take(c.Subjects.Length), c.Subjects);
                Assert.Equal(ShockStories.Origin, c.Origin);
                Assert.Contains("shock=" + IdSentinel, c.Fact);
                switch (n.Phase)
                {
                    case ShockPhase.Brewing:
                        Assert.Equal(NewsArchetype.ShockWarning, c.Archetype);
                        Assert.Equal(NewsCandidateKind.Event, c.Kind);
                        Assert.False(c.Major);
                        break;
                    case ShockPhase.Ramp:
                        Assert.Equal(NewsArchetype.ShockBegins, c.Archetype);
                        Assert.Equal(NewsCandidateKind.Event, c.Kind);
                        Assert.True(c.Major);
                        break;
                    default:
                        Assert.Equal(n.Began ? NewsArchetype.ShockEnds : NewsArchetype.ShockWarning, c.Archetype);
                        Assert.Equal(n.Began ? NewsCandidateKind.Resolved : NewsCandidateKind.Contradiction, c.Kind);
                        Assert.False(c.Major);
                        break;
                }
                // Slots are words: only the commodity, only for a commodity shock, never a figure or the node.
                if (ShockStories.NamesCommodity(n.Kind))
                {
                    Assert.Equal(new[] { ShockStories.CommoditySlot }, c.Slots.Keys.ToArray());
                    Assert.Equal("iron ingots", c.Slot(ShockStories.CommoditySlot));
                }
                else Assert.Null(c.Slots);
                if (c.Slots != null)
                    foreach (string v in c.Slots.Values)
                    {
                        Assert.False(Digits.IsMatch(v), v);
                        Assert.DoesNotContain(NodeSentinel, v, StringComparison.Ordinal);
                    }
            }
            Assert.True(made > 60, "made " + made);
        }

        [Fact]
        public void Notice_ACommodityShockWithoutAWordForItsCommodityMakesNoCandidate()
        {
            ShockNotice n = Notice(ShockKind.CommodityBoom, ShockPhase.Ramp);
            n.Scope = ShockScope.Item("Component/Thrust2");
            Assert.Null(ShockStories.FromNotice(n, null));
            n.Scope = ShockScope.World;
            Assert.Null(ShockStories.FromNotice(n, null));
            Assert.Equal("iron ore", ShockStories.CommodityWord("Ore/Iron"));
            Assert.Equal("steel plate", ShockStories.CommodityWord("Component/SteelPlate"));
        }

        [Fact]
        public void Notice_FewerSubjectsThanTheHeadlineNamesMakesNoCandidate()
        {
            ShockNotice n = Notice(ShockKind.DiplomaticIncident, ShockPhase.Ramp);
            n.Subjects = new[] { "ALFA" };
            Assert.Null(ShockStories.FromNotice(n, null));
        }

        [Fact]
        public void Notice_APlayerFactionSubjectRaisesReach()
        {
            var states = new List<FactionState> { new FactionState { Tag = "BRAV", IsPlayerFaction = true } };
            Assert.True(ShockStories.FromNotice(Notice(ShockKind.Rapprochement, ShockPhase.Ramp), states).NamesPlayerFaction);
            Assert.False(ShockStories.FromNotice(Notice(ShockKind.OreStrike, ShockPhase.Ramp), states).NamesPlayerFaction);
        }

        /// <summary>The political upheavals the design does not announce get no lead and no rows to
        /// warn or call off with; every other kind has both.</summary>
        [Fact]
        public void Foreshadowing_TheUnannouncedKindsGetNoLead()
        {
            var unannounced = ShockStories.ReportedKinds().Where(k => !ShockStories.IsAnnounced(k)).ToList();
            Assert.Equal(new[] { ShockKind.Succession, ShockKind.Secession, ShockKind.Defector }, unannounced);
            foreach (ShockKind k in ShockStories.ReportedKinds())
            {
                bool hasWarning = NewsTemplates.All.Any(r => r.Archetype == NewsArchetype.ShockWarning && r.Stage == (byte)k);
                Assert.Equal(ShockStories.IsAnnounced(k), hasWarning);
            }
        }

        /// <summary>Every kind the engine defines has a news row, and the side its onset is told from
        /// agrees with the definition's axis.</summary>
        [Fact]
        public void Definitions_EveryDefinedKindIsReportedFromTheRightSide()
        {
            foreach (ShockDefinition d in ShockDefinitions.All())
            {
                Assert.True(ShockStories.IsReported(d.Kind), d.Kind.ToString());
                ShockStorySide side = ShockStories.SideOf(d.Kind);
                if (side == ShockStorySide.Mixed) continue;
                ShockStorySide expected = d.Axis == ShockAxis.Harm ? ShockStorySide.Harm
                    : d.Axis == ShockAxis.Windfall ? ShockStorySide.Windfall : ShockStorySide.World;
                Assert.True(expected == side, d.Kind + ": axis " + d.Axis + ", told as " + side);
                Assert.True(d.Role == ShockRole.World ? ShockStories.Arity(d.Kind) == 0 : ShockStories.Arity(d.Kind) >= 1, d.Kind.ToString());
            }
        }

        // ---- templates ----

        /// <summary>Every candidate a notice can make finds a wire row, and every variant of every shock
        /// row it can take, in every voice, resolves every slot.</summary>
        [Fact]
        public void Templates_EveryShockCandidateFindsAWireRowAndEverySlotResolves()
        {
            int rendered = 0;
            foreach (ShockNotice n in EveryNotice())
            {
                NewsCandidate c = ShockStories.FromNotice(n, null);
                if (c == null) continue;
                Assert.True(NewsTemplates.Find(c, NewsVoice.Wire) != null, c.Archetype + "/" + n.Kind + "/" + c.Kind);
                foreach (NewsVoice v in Enum.GetValues(typeof(NewsVoice)))
                {
                    NewsTemplateRow row = NewsTemplates.Find(c, v);
                    if (row == null) continue;
                    foreach (string variant in row.Variants)
                    {
                        string unresolved;
                        string text = NewsTemplates.Render(variant, c, out unresolved);
                        Assert.True(text != null, "\"" + variant + "\" leaves {" + unresolved + "}");
                        rendered++;
                    }
                }
            }
            Assert.True(rendered > 150, "rendered " + rendered);
        }

        /// <summary>Every shock row, rendered from sentinel subjects, an id and a node that are sentinels:
        /// no digit, no node id, no tag the candidate does not name.</summary>
        [Fact]
        public void Disclosure_ShockHeadlinesCarryNoFigureNoNodeAndNoUnnamedFaction()
        {
            foreach (ShockNotice n in EveryNotice())
            {
                NewsCandidate c = ShockStories.FromNotice(n, null);
                if (c == null) continue;
                foreach (NewsTemplateRow row in NewsTemplates.All)
                {
                    if (row.Archetype != c.Archetype || row.Stage != c.Stage || row.Kind != c.Kind) continue;
                    foreach (string variant in row.Variants)
                    {
                        string unresolved;
                        string text = NewsTemplates.Render(variant, c, out unresolved);
                        Assert.False(Digits.IsMatch(text), text);
                        Assert.DoesNotContain(NodeSentinel, text, StringComparison.Ordinal);
                        foreach (string tag in Tags)
                            if (text.IndexOf(tag, StringComparison.Ordinal) >= 0) Assert.Contains(tag, c.Subjects);
                    }
                }
            }
        }

        /// <summary>The voiced onset rows: a windfall is told by its recipient, a harm by the faction it
        /// hits; a world-wide or many-sided shock stays on the wire.</summary>
        [Fact]
        public void Voice_AWindfallIsToldByItsRecipientAndAHarmByItsTarget()
        {
            int index;
            Assert.Equal(NewsSpeakerRole.Winner, NewsVoiceSelector.RoleOf(NewsArchetype.ShockBegins, NewsCandidateKind.Event, (byte)ShockKind.FleetWindfall, 1, out index));
            Assert.Equal(0, index);
            Assert.Equal(NewsSpeakerRole.Aggrieved, NewsVoiceSelector.RoleOf(NewsArchetype.ShockBegins, NewsCandidateKind.Event, (byte)ShockKind.OreBust, 1, out index));
            Assert.Equal(0, index);
            Assert.Equal(NewsSpeakerRole.None, NewsVoiceSelector.RoleOf(NewsArchetype.ShockBegins, NewsCandidateKind.Event, (byte)ShockKind.SolarStorm, 0, out index));
            Assert.Equal(NewsSpeakerRole.None, NewsVoiceSelector.RoleOf(NewsArchetype.ShockWarning, NewsCandidateKind.Event, (byte)ShockKind.OreStrike, 1, out index));
            Assert.Equal(NewsSpeakerRole.None, NewsVoiceSelector.RoleOf(NewsArchetype.ShockEnds, NewsCandidateKind.Resolved, (byte)ShockKind.OreBust, 1, out index));
        }

        // ---- story keys ----

        [Fact]
        public void StoryKey_NamesTheKindSoTwoShocksOnOneFactionAreTwoStories()
        {
            Assert.Equal("shock-begins-ore-strike|ALFA", NewsArchetypes.StoryKey(NewsArchetype.ShockBegins, (byte)ShockKind.OreStrike, new[] { "ALFA" }));
            Assert.Equal("shock-warning-solar-storm", NewsArchetypes.StoryKey(NewsArchetype.ShockWarning, (byte)ShockKind.SolarStorm, new string[0]));
            Assert.NotEqual(NewsArchetypes.StoryKey(NewsArchetype.ShockBegins, (byte)ShockKind.OreStrike, new[] { "ALFA" }),
                            NewsArchetypes.StoryKey(NewsArchetype.ShockBegins, (byte)ShockKind.TechBreakthrough, new[] { "ALFA" }));
            Assert.True(NewsArchetypes.IsEvent(NewsArchetype.ShockWarning));
            Assert.True(NewsArchetypes.IsEvent(NewsArchetype.ShockBegins));
            Assert.True(NewsArchetypes.IsEvent(NewsArchetype.ShockEnds));

            List<FactionState> states;
            FactionTuning t = Tuning();
            WorldModel world = World(out states, t);
            NewsDesk desk = Desk();
            ShockStories.Submit(desk, new[] { Notice(ShockKind.OreStrike, ShockPhase.Ramp), Notice(ShockKind.TechBreakthrough, ShockPhase.Ramp) }, states);
            List<NewsItem> items = desk.Step(states, world, t, new NewsInputs()).ToList();
            Assert.Equal(2, items.Count);
            Assert.Equal(2, items.Select(i => i.StoryKey).Distinct().Count());
            Assert.All(items, i => Assert.True(i.Major));
        }

        /// <summary>A warning and then its onset, inside the desk's novelty window, are both published:
        /// they are different stories.</summary>
        [Fact]
        public void Desk_TheWarningDoesNotHoldBackItsOnset()
        {
            List<FactionState> states;
            FactionTuning t = Tuning();
            WorldModel world = World(out states, t);
            NewsDesk desk = Desk();
            ShockStories.Submit(desk, new[] { Notice(ShockKind.OreStrike, ShockPhase.Brewing) }, states);
            NewsItem warning = desk.Step(states, world, t, new NewsInputs()).Single();
            world.UtcNow = T0.AddHours(3);
            ShockStories.Submit(desk, new[] { Notice(ShockKind.OreStrike, ShockPhase.Ramp) }, states);
            NewsItem onset = desk.Step(states, world, t, new NewsInputs()).Single();
            world.UtcNow = T0.AddHours(5);
            ShockStories.Submit(desk, new[] { Notice(ShockKind.OreStrike, ShockPhase.Ended, true, "breaker") }, states);
            NewsItem end = desk.Step(states, world, t, new NewsInputs()).Single();
            Assert.Equal(NewsArchetype.ShockWarning, warning.Archetype);
            Assert.False(warning.Major);
            Assert.Equal(NewsArchetype.ShockBegins, onset.Archetype);
            Assert.Equal(NewsArchetype.ShockEnds, end.Archetype);
            Assert.Equal(NewsCandidateKind.Resolved, end.Kind);
        }

        // ---- dry: nothing ----

        /// <summary>
        /// Two still weeks with the engine dry and the host's routing in place: shocks are chosen, run and
        /// end, and not one candidate reaches the desk and not one broadcast goes out. A forced dry shock
        /// is the same.
        /// </summary>
        [Fact]
        public void Dry_AShockReachesNoCandidateAndNoBroadcast()
        {
            List<FactionState> states;
            FactionTuning t = Tuning();
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, false);
            NewsDesk desk = Desk();
            var notices = new List<ShockNotice>();
            var items = new List<NewsItem>();

            ShockActiveDoc forced;
            Assert.Null(e.Force(ShockKind.Anomaly, "DELT", 0.5, 10, states, world, t, out forced));
            Assert.True(forced.Dry);
            Assert.Equal(0, ShockStories.Submit(desk, e.LastNotices, states));
            Drive(e, desk, world, states, t, 14 * 24, notices, items);

            int fired = e.History.Count + e.Active.Count(a => a.Phase != ShockPhase.Brewing);
            Assert.True(fired >= 3, "only " + fired + " dry shocks fired");
            Assert.All(e.History, h => Assert.True(h.Dry));
            Assert.Empty(notices);
            Assert.Equal(0, desk.Stats.Candidates);
            Assert.Equal(0, desk.QueueCount);
            Assert.Empty(items);
            Assert.Empty(desk.Ring);
        }

        // ---- armed: the lead once, then the onset and the end ----

        /// <summary>
        /// Two still weeks with the engine armed: every brewing notice of an announced kind publishes its
        /// lead exactly once, between two and twelve hours before its onset is published; every onset is
        /// published as a major item; nothing a dry shock would have done is among them.
        /// </summary>
        [Fact]
        public void Armed_ABrewingNoticePublishesTheLeadOnceAheadOfTheOnset()
        {
            List<FactionState> states;
            FactionTuning t = Tuning();
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            NewsDesk desk = Desk();
            var notices = new List<ShockNotice>();
            var items = new List<NewsItem>();
            Drive(e, desk, world, states, t, 14 * 24, notices, items);

            List<ShockNotice> brewing = notices.Where(n => n.Phase == ShockPhase.Brewing).ToList();
            Assert.NotEmpty(brewing);
            Assert.NotEmpty(notices.Where(n => n.Phase == ShockPhase.Ramp));
            foreach (ShockNotice b in brewing)
            {
                Assert.True(ShockStories.IsAnnounced(b.Kind), b.Kind.ToString());
                string[] subjects = b.Subjects.Take(ShockStories.Arity(b.Kind)).ToArray();
                string key = NewsArchetypes.StoryKey(NewsArchetype.ShockWarning, (byte)b.Kind, subjects);
                // Two shocks of one kind on one faction share a story key; each lead falls before its own onset.
                List<NewsItem> leads = items.Where(i => i.StoryKey == key && i.Kind == NewsCandidateKind.Event
                                                        && i.Utc >= b.Utc && i.Utc <= b.Utc.AddHours(12.1)).ToList();
                Assert.Single(leads);
                Assert.False(leads[0].Major);

                ShockNotice onsetNotice = notices.FirstOrDefault(n => n.ShockId == b.ShockId && n.Phase == ShockPhase.Ramp);
                if (onsetNotice == null) continue;   // still brewing at the end of the run, or stopped at its onset
                string onsetKey = NewsArchetypes.StoryKey(NewsArchetype.ShockBegins, (byte)b.Kind, subjects);
                NewsItem onset = items.First(i => i.StoryKey == onsetKey && i.Utc >= leads[0].Utc);
                Assert.True(onset.Major);
                double lead = (onset.Utc - leads[0].Utc).TotalHours;
                Assert.InRange(lead, 2.0 - 0.1, 12.0 + 0.1);
            }
            Assert.Equal(brewing.Count, items.Count(i => i.Archetype == NewsArchetype.ShockWarning && i.Kind == NewsCandidateKind.Event));
            foreach (NewsItem i in items)
            {
                Assert.True(NewsArchetypes.IsShock(i.Archetype));
                Assert.False(Digits.IsMatch(i.Headline), i.Headline);
            }
        }

        /// <summary>A brewing shock whose target is excluded at its onset never began: its end calls the
        /// warning off, and no onset or end item is published for it.</summary>
        [Fact]
        public void Armed_AShockStoppedAtItsOnsetCallsTheWarningOff()
        {
            List<FactionState> states;
            FactionTuning t = Tuning();
            WorldModel world = World(out states, t);
            var e = new ShockEngine();
            e.Load(new ShocksDoc
            {
                Version = 1, Mode = ShockMode.Armed, Seed = 7, StartedUtc = T0,
                Active = new List<ShockActiveDoc>
                {
                    new ShockActiveDoc
                    {
                        Id = 1, Kind = ShockKind.OreStrike, Subjects = new[] { "BRAV" },
                        Scope = ShockScopeDoc.From(ShockScope.Faction("BRAV")), Phase = ShockPhase.Brewing,
                        BrewUtc = T0, OnsetUtc = T0.AddHours(1), PlateauUtc = T0.AddHours(7),
                        DecayUtc = T0.AddHours(40), EndUtc = T0.AddHours(60), Magnitude = 0.5, Cause = "test",
                    },
                },
            }, t, 7);
            NewsDesk desk = Desk();
            ShockStories.Submit(desk, new[] { Notice(ShockKind.OreStrike, ShockPhase.Brewing) }.Select(n => { n.Subjects = new[] { "BRAV" }; return n; }), states);
            states.First(s => s.Tag == "BRAV").DormantUntilUtc = T0.AddDays(30);
            var notices = new List<ShockNotice>();
            var items = new List<NewsItem>();
            Drive(e, desk, world, states, t, 2, notices, items);

            ShockNotice ended = notices.Single();
            Assert.Equal(ShockPhase.Ended, ended.Phase);
            Assert.Equal("breaker", ended.Reason);
            Assert.False(ended.Began);
            Assert.Equal(2, items.Count);
            Assert.Equal(NewsCandidateKind.Event, items[0].Kind);
            Assert.Equal(NewsArchetype.ShockWarning, items[1].Archetype);
            Assert.Equal(NewsCandidateKind.Contradiction, items[1].Kind);
            Assert.Equal(items[0].StoryKey, items[1].StoryKey);
        }

        /// <summary>A forced armed shock begins at once and, run to its end, reports both; its end notice
        /// says it began.</summary>
        [Fact]
        public void Armed_AForcedShockReportsItsOnsetAndItsEnd()
        {
            List<FactionState> states;
            FactionTuning t = Tuning();
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            NewsDesk desk = Desk();
            ShockActiveDoc forced;
            Assert.Null(e.Force(ShockKind.Anomaly, "DELT", 0.5, 10, states, world, t, out forced));
            Assert.Equal(ShockPhase.Ramp, e.LastNotices.Single().Phase);
            Assert.Equal(1, ShockStories.Submit(desk, e.LastNotices, states));
            var notices = new List<ShockNotice>();
            var items = new List<NewsItem>();
            Drive(e, desk, world, states, t, 11, notices, items);

            ShockNotice ended = notices.Single();
            Assert.Equal(ShockPhase.Ended, ended.Phase);
            Assert.True(ended.Began);
            Assert.Equal(new[] { NewsArchetype.ShockBegins, NewsArchetype.ShockEnds }, items.Select(i => i.Archetype).ToArray());
            Assert.All(items, i => Assert.DoesNotContain("OPEN-0", i.Headline, StringComparison.Ordinal));
        }
    }
}
