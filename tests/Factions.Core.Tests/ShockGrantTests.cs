using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks, slice 4: grants. The fleet and cash windfalls sized against the roster
    /// median, the refusals, exactly-once across a restart, the money ledger, no replenishment, the
    /// windfall breaker and dry purity (docs/world-shocks.md, Grants and Guarantees).</summary>
    public class ShockGrantTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);
        private static readonly string[] Tags = { "ALFA", "BRAV", "CHAR", "DELT" };

        // ---- the world ----

        /// <summary>
        /// ALFA is dominant (8 nodes, 900 000 of the 1 000 000 credits); BRAV is weak and borders ALFA;
        /// DELT borders BRAV; CHAR borders nobody. Hulls: ALFA 10, DELT 6, CHAR 2, BRAV 0 (median 4).
        /// Treasuries: BRAV 20 000, CHAR 30 000, DELT 50 000 (median 40 000). Every hull is the armed
        /// prefab <c>Hull</c>; <c>Junk</c> carries no guns.
        /// </summary>
        private static WorldModel World(out List<FactionState> states, FactionTuning t, int[] hulls = null)
        {
            WorldModel world = TestSupport.World(5);
            world.Tuning = t;
            world.UtcNow = T0;
            var cat = new ReinforceMissionSupport.ArmedCatalogue();
            cat.Armed.Add("Hull");
            world.PrefabCatalogue = cat;
            states = new List<FactionState>();
            int[] counts = { 8, 4, 4, 4 };
            long[] money = { 900000, 20000, 30000, 50000 };
            hulls = hulls ?? new[] { 10, 0, 2, 6 };
            for (int f = 0; f < Tags.Length; f++)
            {
                for (int i = 0; i < counts[f]; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 1000.0 + i * 10.0, 0, 0), 0.5, "N-" + Tags[f] + "-" + i);
                    n.OwnerFactionTag = Tags[f];
                    n.HoldStrength = 0.8;
                    if (i > 0) Link(world, "N-" + Tags[f] + "-" + (i - 1), n.Id);
                }
                if (hulls[f] > 0) world.Graph.Nodes["N-" + Tags[f] + "-0"].ShipStock["Hull"] = hulls[f];
                world.SetTreasury(Tags[f], money[f]);
                var st = new FactionState { Tag = Tags[f], PersonalityId = f == 0 ? "mercantile" : "settler", RngSeed = 3 + f };
                foreach (string o in Tags) if (o != Tags[f]) st.Relations[o] = 0.1;
                states.Add(st);
            }
            Link(world, "N-ALFA-7", "N-BRAV-0");
            Link(world, "N-BRAV-3", "N-DELT-0");
            return world;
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
            return t;
        }

        /// <summary>An engine with modifiers armed and grants armed or not.</summary>
        private static ShockEngine Engine(FactionTuning t, bool grantsArmed, bool armed = true)
        {
            var e = new ShockEngine();
            e.Load(new ShocksDoc { Version = ShockEngine.DocVersion, Mode = armed ? ShockMode.Armed : ShockMode.Dry, GrantsArmed = grantsArmed, Seed = 4242 }, t, 4242);
            e.CombatHullPool = tag => new List<string> { "Junk", "Hull" };
            return e;
        }

        private static List<string> Drive(ShockEngine e, WorldModel world, List<FactionState> states, FactionTuning t, double hours)
        {
            var lines = new List<string>();
            var inputs = new ShockInputs();
            int ticks = (int)Math.Round(hours * 12);
            for (int i = 0; i < ticks; i++)
            {
                world.UtcNow = world.UtcNow + Tick;
                foreach (string tag in Tags) inputs.OnDecision(tag, ActionKind.Idle);
                e.Step(states, world, t, inputs);
                lines.AddRange(e.LastLines);
            }
            return lines;
        }

        private static int Hulls(WorldModel world, string tag)
        {
            return world.Graph.Nodes.Values.Where(n => n.OwnerFactionTag == tag).Sum(n => n.ShipStock.Values.Sum());
        }

        private static int AllHulls(WorldModel world) { return world.Graph.Nodes.Values.Sum(n => n.ShipStock.Values.Sum()); }

        private static FactionState S(List<FactionState> states, string tag) { return states.First(s => s.Tag == tag); }

        private static ShocksDoc RoundTrip(ShockEngine e)
        {
            var settings = new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore };
            return JsonConvert.DeserializeObject<ShocksDoc>(JsonConvert.SerializeObject(e.ToDoc(), settings));
        }

        // ---- the shared re-equip helper ----

        [Fact]
        public void HullGrant_PlacesTheFirstCombatHullOfThePool()
        {
            var cat = new ReinforceMissionSupport.ArmedCatalogue();
            cat.Armed.Add("Gunship");
            var n = new SpatialNode { Id = "N" };
            n.ShipStock["Gunship"] = 2;
            int placed;
            Assert.Equal("Gunship", HullGrant.Grant(n, new List<string> { "", "Hauler", "Gunship" }, cat, 3, out placed));
            Assert.Equal(3, placed);
            Assert.Equal(5, n.ShipStock["Gunship"]);
            Assert.Null(HullGrant.Grant(n, new List<string> { "Hauler" }, cat, 3, out placed));
            Assert.Equal(0, placed);
            Assert.Null(HullGrant.FirstCombatHull(null, cat));
            Assert.False(n.ShipStock.ContainsKey("Hauler"));
        }

        // ---- sizing ----

        [Fact]
        public void FleetGrant_LiftsTheRecipientToTheMedianAndNoFurther_AndHonoursTheHullCap()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.False(a.Dry);
            Assert.Equal(4, world.Graph.Nodes["N-BRAV-0"].ShipStock["Hull"]);          // the median, 4, less the 0 held
            Assert.False(world.Graph.Nodes["N-BRAV-0"].ShipStock.ContainsKey("Junk")); // the first combat hull of the pool
            Assert.Contains("SHOCK_GRANT id=" + a.Id + " tag=BRAV hulls=4 credits=0 node=N-BRAV-0 hull=Hull", e.LastLines);
            Assert.Equal(new[] { ShockEngine.HullGrantId }, a.Grants.ToArray());
            ShockFacts f = ShockFacts.Build(states, world, t, null);
            Assert.True(f.Hulls("BRAV") <= f.MedianHulls(), f.Hulls("BRAV") + " > median " + f.MedianHulls());

            t = Tuning();
            t.ShockFleetGrantMaxHulls = 2;
            world = World(out states, t);
            Assert.Null(Engine(t, true).Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal(2, Hulls(world, "BRAV"));                                   // the hull cap

            t = Tuning();
            t.ShockFleetGrantToMedian = 0.5;
            world = World(out states, t);
            Assert.Null(Engine(t, true).Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal(2, Hulls(world, "BRAV"));                                   // half the median of 4
        }

        [Fact]
        public void FleetGrant_ARecipientAlreadyAtTheMedianIsRefused()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t, new[] { 10, 6, 2, 6 });          // median 6, BRAV holds 6
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal(6, Hulls(world, "BRAV"));
            Assert.Equal(24, AllHulls(world));
            Assert.Null(a.Grants);
            Assert.DoesNotContain(e.LastLines, l => l.StartsWith("SHOCK_GRANT", StringComparison.Ordinal));
            ShockHistoryDoc h = e.History.Single(x => x.Id == a.Id);
            Assert.Equal("breaker", h.Reason);
            Assert.Equal("at_median", h.Projection.Breaker);
        }

        [Fact]
        public void CashGrant_ARecipientAboveTheMedianIsRefused()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.CashWindfall, "DELT", states, world, t));
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.CashWindfall, "DELT", 1.0, null, states, world, t, out a));   // 50 000 over a median of 40 000
            Assert.Equal(50000, world.GetTreasury("DELT"));
            Assert.Empty(world.PendingMoney);
            Assert.Equal("at_median", e.History.Single(x => x.Id == a.Id).Projection.Breaker);
        }

        // ---- the player refusal ----

        [Fact]
        public void Grants_APlayerFactionIsNeverGrantedShipsOrCash()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            S(states, "BRAV").IsPlayerFaction = true;
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a;
            Assert.Equal("BRAV is excluded: player", e.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal("BRAV is excluded: player", e.Force(ShockKind.CashWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal("player", e.TargetRefusal(ShockKind.FleetWindfall, "BRAV", states, world, t));

            // Chosen while an NPC faction; a player faction by the onset.
            S(states, "BRAV").IsPlayerFaction = false;
            e = new ShockEngine();
            e.Load(new ShocksDoc
            {
                Version = ShockEngine.DocVersion, Mode = ShockMode.Armed, GrantsArmed = true, Seed = 4242, Seq = 2,
                Active = new List<ShockActiveDoc>
                {
                    Brewing(1, ShockKind.FleetWindfall, "BRAV", T0.AddHours(1), 72),
                    Brewing(2, ShockKind.CashWindfall, "BRAV", T0.AddHours(1), 48),
                },
            }, t, 4242);
            e.CombatHullPool = tag => new List<string> { "Hull" };
            S(states, "BRAV").IsPlayerFaction = true;
            List<string> lines = Drive(e, world, states, t, 2);
            Assert.Equal(0, Hulls(world, "BRAV"));
            Assert.Equal(20000, world.GetTreasury("BRAV"));
            Assert.Empty(world.PendingMoney);
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_GRANT", StringComparison.Ordinal));
            Assert.All(e.History, h => Assert.Equal("player", h.Projection.Breaker));
            Assert.Equal(2, e.History.Count);
        }

        private static ShockActiveDoc Brewing(long id, ShockKind kind, string tag, DateTime onset, double hours)
        {
            return new ShockActiveDoc
            {
                Id = id,
                Kind = kind,
                Subjects = new[] { tag },
                Scope = ShockScopeDoc.From(ShockScope.Faction(tag)),
                Phase = ShockPhase.Brewing,
                BrewUtc = T0,
                OnsetUtc = onset,
                PlateauUtc = onset,
                DecayUtc = onset.AddHours(hours),
                EndUtc = onset.AddHours(hours),
                Magnitude = 1.0,
                Projection = new ShockProjectionDoc(),
            };
        }

        // ---- exactly once ----

        [Fact]
        public void Grants_AreMadeExactlyOnceAcrossARestart()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc fleet, cash;
            // The least magnitude grants half the room, so a second grant would still fit under the median.
            Assert.Null(e.Force(ShockKind.FleetWindfall, "BRAV", 0.0, null, states, world, t, out fleet));
            Assert.Null(e.Force(ShockKind.CashWindfall, "CHAR", 0.0, null, states, world, t, out cash));
            Assert.Equal(2, Hulls(world, "BRAV"));
            Assert.Equal(35000, world.GetTreasury("CHAR"));

            ShocksDoc doc = RoundTrip(e);
            Assert.Equal(new[] { ShockEngine.HullGrantId }, doc.Active.Single(x => x.Id == fleet.Id).Grants.ToArray());
            Assert.Equal(new[] { ShockEngine.CashGrantId }, doc.Active.Single(x => x.Id == cash.Id).Grants.ToArray());
            var back = new ShockEngine();
            back.Load(doc, t, 1);
            back.CombatHullPool = tag => new List<string> { "Hull" };
            back.Attach(world);
            List<string> lines = Drive(back, world, states, t, 80);

            Assert.Equal(2, Hulls(world, "BRAV"));
            Assert.Equal(35000, world.GetTreasury("CHAR"));
            Assert.Equal(5000, world.PendingMoney.Where(p => p.Entry.Cause == MoneyCause.ShockGrant).Sum(p => p.Entry.Amount));
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_GRANT", StringComparison.Ordinal));
            Assert.Contains(lines, l => l == "SHOCK_ENDED id=" + fleet.Id + " kind=FleetWindfall reason=expired");
            Assert.Contains(lines, l => l == "SHOCK_ENDED id=" + cash.Id + " kind=CashWindfall reason=expired");
        }

        // ---- the money ledger ----

        [Fact]
        public void CashGrant_TheLedgerShowsItUnderItsOwnCauseAndSupplyMovesByExactlyThatAmount()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            world.ClearPendingMoney();
            long before = world.GetCurrentMoneySupply();
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.CashWindfall, "BRAV", 1.0, null, states, world, t, out a));

            long paid = world.GetTreasury("BRAV") - 20000;
            Assert.Equal(10000, paid);                                                // 1% of a supply of 1 000 000; room to the median 20 000
            Assert.True(paid <= (long)(before * t.ShockCashGrantSupplyShare));
            Assert.Equal(paid, world.GetCurrentMoneySupply() - before);
            Assert.Contains("SHOCK_GRANT id=" + a.Id + " tag=BRAV hulls=0 credits=10000 node=- hull=-", e.LastLines);
            Assert.Equal(10000, a.Projection.Credits);
            Assert.Equal(3, a.Projection.Rank);                                       // 30 000: behind ALFA and DELT, level with CHAR

            MoneyLedger.Drain(states, world, 100, 48);
            MoneyEntry row = S(states, "BRAV").MoneyLedger.Single();
            Assert.Equal(MoneyCause.ShockGrant, row.Cause);
            Assert.Equal(paid, row.Amount);
            Assert.All(states.Where(s => s.Tag != "BRAV"), s => Assert.Empty(s.MoneyLedger));

            t.ShockCashGrantSupplyShare = 0.005;
            world = World(out states, t);
            Assert.Null(Engine(t, true).Force(ShockKind.CashWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal(25000, world.GetTreasury("BRAV"));                           // the supply cap binds: 0.5% of 1 000 000
        }

        // ---- never replenished ----

        [Fact]
        public void Grants_NoLaterStepAddsAHull()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal(4, Hulls(world, "BRAV"));
            world.Graph.Nodes["N-BRAV-0"].ShipStock["Hull"] = 1;                     // three lost in a raid
            int all = AllHulls(world);
            var counts = new List<int>();
            for (int day = 0; day < 6; day++)
            {
                Drive(e, world, states, t, 24);
                counts.Add(AllHulls(world));
            }
            Assert.All(counts, c => Assert.Equal(all, c));
            Assert.Equal(1, Hulls(world, "BRAV"));
            Assert.Contains(e.History, h => h.Id == a.Id && h.Reason == "expired");
        }

        // ---- the windfall breaker ----

        [Fact]
        public void WindfallBreaker_ARecipientPassingTheMedianIsBarredAndKeepsWhatItWasGiven()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal(ShockEngine.WatchNodes | ShockEngine.WatchMoney, a.Watch);
            Drive(e, world, states, t, 2);
            Assert.Single(e.Active);

            for (int i = 0; i < 4; i++) world.Graph.Nodes["N-ALFA-" + i].OwnerFactionTag = "BRAV";   // 8 nodes against a median of 4
            List<string> lines = Drive(e, world, states, t, 1);
            Assert.Contains("SHOCK_BREAKER id=" + a.Id + " trip=windfall", lines);
            Assert.Contains("SHOCK_ENDED id=" + a.Id + " kind=FleetWindfall reason=breaker", lines);
            Assert.Empty(e.Active);
            Assert.Equal(4, world.Graph.Nodes["N-BRAV-0"].ShipStock["Hull"]);        // nothing is clawed back

            for (int i = 0; i < 4; i++) world.Graph.Nodes["N-ALFA-" + i].OwnerFactionTag = "ALFA";
            world.UtcNow = world.UtcNow.AddDays(10);
            Assert.Equal("windfall_bar", e.TargetRefusal(ShockKind.CashWindfall, "BRAV", states, world, t));
            Assert.Equal("windfall_bar", e.TargetRefusal(ShockKind.FleetWindfall, "BRAV", states, world, t));
            Assert.NotEqual("windfall_bar", e.TargetRefusal(ShockKind.OreStrike, "BRAV", states, world, t));   // modifiers are not grants
            world.UtcNow = world.UtcNow.AddDays(ShockEngine.WindfallBarDays);
            Assert.Null(e.WindfallBar("BRAV", world.UtcNow));
        }

        // ---- dry ----

        [Fact]
        public void DryGrants_ProjectWhatTheyWouldGiveAndChangeNothing()
        {
            foreach (bool armedModifiers in new[] { false, true })
            {
                FactionTuning t = Tuning();
                List<FactionState> states;
                WorldModel world = World(out states, t);
                world.ClearPendingMoney();
                ShockEngine e = Engine(t, false, armedModifiers);
                ShockActiveDoc fleet, cash;
                Assert.Null(e.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out fleet));
                Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_PROJECTED id=" + fleet.Id + " kind=FleetWindfall modifiers=- nodes=0 ore_per_h=0.0 crossings=0 hulls=4 credits=0 rank=3 node=N-BRAV-0", StringComparison.Ordinal));
                Assert.Null(e.Force(ShockKind.CashWindfall, "CHAR", 1.0, null, states, world, t, out cash));
                Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_PROJECTED id=" + cash.Id + " kind=CashWindfall modifiers=- nodes=0 ore_per_h=0.0 crossings=0 hulls=0 credits=10000 rank=3 node=-", StringComparison.Ordinal));
                Assert.True(fleet.Dry && cash.Dry);
                List<string> lines = Drive(e, world, states, t, 80);
                Assert.Equal(18, AllHulls(world));
                Assert.Equal(30000, world.GetTreasury("CHAR"));
                Assert.Equal(1000000, world.GetCurrentMoneySupply());
                Assert.Empty(world.PendingMoney);
                Assert.Null(fleet.Grants);
                Assert.Null(cash.Grants);
                Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_GRANT", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void DryPurity_AScenarioWithDryGrantsEndsIdenticalToOneWithoutTheEngine()
        {
            var refusals = new List<string>();
            Action<int, ShockEngine, WorldModel, List<FactionState>> onTick = (tick, engine, world, states) =>
            {
                if (tick == 1)
                {
                    var cat = new ReinforceMissionSupport.ArmedCatalogue();
                    cat.Armed.Add("Hull");
                    world.PrefabCatalogue = cat;
                    world.Graph.Nodes["N-ALFA-0"].ShipStock["Hull"] = 8;
                    world.Graph.Nodes["N-BRAV-0"].ShipStock["Hull"] = 1;
                    world.Graph.Nodes["N-CHAR-0"].ShipStock["Hull"] = 6;
                }
                if (engine == null) return;
                ShockActiveDoc a;
                if (tick == 20) refusals.Add(engine.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, world.Tuning, out a));
                if (tick == 40) refusals.Add(engine.Force(ShockKind.CashWindfall, "ALFA", 1.0, null, states, world, world.Tuning, out a));
            };
            string control = ShockPurityHarness.Run(null, onTick: onTick);

            var dry = new ShockEngine();
            dry.Load(new ShocksDoc { Version = ShockEngine.DocVersion, Mode = ShockMode.Armed, Seed = 9 }, TestSupport.Tuning(), 9);
            string withDry = ShockPurityHarness.Run(dry, onTick: onTick);
            Assert.Equal(control, withDry);
            Assert.Equal(new string[] { null, null }, refusals.ToArray());
            Assert.True(dry.History.Any(h => h.Kind == ShockKind.FleetWindfall && h.Projection.Hulls > 0)
                        || dry.Active.Any(x => x.Kind == ShockKind.FleetWindfall && x.Projection.Hulls > 0));

            var live = new ShockEngine();
            live.Load(new ShocksDoc { Version = ShockEngine.DocVersion, Mode = ShockMode.Armed, GrantsArmed = true, Seed = 9 }, TestSupport.Tuning(), 9);
            Assert.NotEqual(control, ShockPurityHarness.Run(live, onTick: onTick));   // the same run with grants armed does change the world
        }
    }
}
