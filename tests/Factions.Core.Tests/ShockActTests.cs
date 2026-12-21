using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks, slice 10: the acts. Secession by the abandonment path, the defector through
    /// <see cref="WorldModel.CaptureNode"/>, the permanent half of succession through the resolver; each only
    /// when acts are armed, each exactly once across a restart, never a player faction, never a faction's last
    /// <see cref="FactionTuning.ShockMinNodes"/> nodes, and dry acts change nothing (docs/world-shocks.md, Acts
    /// and Guarantees).</summary>
    public class ShockActTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);

        // ---- the world ----

        /// <summary>
        /// ALFA (mercantile) is dominant: <paramref name="alfaNodes"/> nodes and most of the money. BRAV
        /// (settler, 4 nodes) borders ALFA through N-ALFA-last and N-BRAV-0; CHAR (settler, 4 nodes) borders
        /// nobody. Every node is backwater; ALFA's holds rise with the index, so its act nodes are taken in id
        /// order. <paramref name="playerBrav"/> makes BRAV a player faction.
        /// </summary>
        private static WorldModel World(out List<FactionState> states, FactionTuning t, int alfaNodes = 8, bool playerBrav = false)
        {
            WorldModel world = TestSupport.World(5);
            world.Tuning = t;
            world.UtcNow = T0;
            states = new List<FactionState>();
            string[] tags = { "ALFA", "BRAV", "CHAR" };
            int[] counts = { alfaNodes, 4, 4 };
            long[] money = { 900000, 200000, 300000 };
            for (int f = 0; f < tags.Length; f++)
            {
                for (int i = 0; i < counts[f]; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 1000.0 + i * 10.0, 0, 0), 0.5, "N-" + tags[f] + "-" + i);
                    n.OwnerFactionTag = tags[f];
                    n.HoldStrength = 0.5 + 0.01 * i;
                    if (i > 0) Link(world, "N-" + tags[f] + "-" + (i - 1), n.Id);
                }
                world.SetTreasury(tags[f], money[f]);
                var st = new FactionState { Tag = tags[f], PersonalityId = f == 0 ? "mercantile" : "settler", RngSeed = 3 + f };
                if (f == 1) st.IsPlayerFaction = playerBrav;
                foreach (string o in tags) if (o != tags[f]) st.Relations[o] = 0.1;
                states.Add(st);
            }
            Link(world, "N-ALFA-" + (alfaNodes - 1), "N-BRAV-0");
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
            t.ShockMinNodes = 3;
            return t;
        }

        /// <summary>An engine with modifiers armed (unless <paramref name="armed"/> is false) and acts armed
        /// or not.</summary>
        private static ShockEngine Engine(FactionTuning t, bool actsArmed, bool armed = true)
        {
            var e = new ShockEngine();
            e.Load(new ShocksDoc { Version = ShockEngine.DocVersion, Mode = armed ? ShockMode.Armed : ShockMode.Dry, ActsArmed = actsArmed, Seed = 4242 }, t, 4242);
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
                foreach (FactionState st in states) inputs.OnDecision(st.Tag, ActionKind.Idle);
                e.Step(states, world, t, inputs);
                lines.AddRange(e.LastLines);
            }
            return lines;
        }

        private static ShockActiveDoc Force(ShockEngine e, ShockKind kind, string tag, List<FactionState> states, WorldModel world,
                                            FactionTuning t, double magnitude = 1.0)
        {
            ShockActiveDoc a;
            string refusal = e.Force(kind, tag, magnitude, null, states, world, t, out a);
            Assert.True(refusal == null, refusal);
            return a;
        }

        private static string Owner(WorldModel world, string node) { return world.Graph.Nodes[node].OwnerFactionTag; }

        private static int Owned(WorldModel world, string tag) { return world.Graph.Nodes.Values.Count(n => n.OwnerFactionTag == tag); }

        private static string Json(ShockEngine e)
        {
            return JsonConvert.SerializeObject(e.ToDoc(), new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
        }

        private static ShocksDoc RoundTrip(ShockEngine e) { return JsonConvert.DeserializeObject<ShocksDoc>(Json(e)); }

        // ---- secession ----

        [Fact]
        public void Secession_HandsBackwaterNodesToUnknByTheAbandonmentPath()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a = Force(e, ShockKind.Secession, "ALFA", states, world, t, 1.0);

            Assert.False(a.Dry);
            var gone = new[] { "N-ALFA-0", "N-ALFA-1", "N-ALFA-2" };
            foreach (string id in gone) Assert.Equal(NeutralFaction.Tag, Owner(world, id));
            Assert.Equal(5, Owned(world, "ALFA"));
            Assert.Equal(gone, world.RecentAbandonments.Select(x => x.NodeId).ToArray());
            Assert.All(world.RecentAbandonments, x => Assert.Equal("ALFA", x.PriorOwnerTag));
            foreach (string id in gone)
                Assert.Contains("SHOCK_ACT id=" + a.Id + " act=secede node=" + id + " from=ALFA to=UNKN", e.LastLines);
            Assert.Equal(gone, e.LastActs.Select(x => x.NodeId).ToArray());
            Assert.All(e.LastActs, x => Assert.Equal(ShockEngine.SecedeAct, x.Act));
            Assert.Equal(gone.Select(id => "secede:" + id).ToArray(), a.Acts.ToArray());
            Assert.Equal(3, a.Projection.Seceding);
        }

        [Fact]
        public void Secession_NeverTakesAFactionsLastThreeNodes()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t, alfaNodes: 5);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a = Force(e, ShockKind.Secession, "ALFA", states, world, t, 1.0);
            Assert.Equal(2, a.Projection.Seceding);
            Assert.Equal(3, Owned(world, "ALFA"));

            // At the floor itself, the faction is no target at all.
            ShockActiveDoc none;
            Assert.Equal("ALFA is excluded: min_nodes", e.Force(ShockKind.Defector, "ALFA", 1.0, null, states, world, t, out none));
            Assert.Equal("ALFA is excluded: min_nodes", e.Force(ShockKind.Secession, "ALFA", 1.0, null, states, world, t, out none));
            Assert.Equal(3, Owned(world, "ALFA"));
        }

        [Fact]
        public void Acts_NeverTakeACapital()
        {
            FactionTuning t = Tuning();
            t.NodeHubScore = 1;
            List<FactionState> states;
            WorldModel world = World(out states, t);
            SpatialNode capital = world.Graph.Nodes["N-ALFA-0"];
            capital.StableStationId = 77;
            capital.Capabilities[NodeCapabilityKind.Refinery] = 3;
            ShockEngine e = Engine(t, true);
            Force(e, ShockKind.Secession, "ALFA", states, world, t, 1.0);
            Assert.Equal("ALFA", Owner(world, "N-ALFA-0"));
            Assert.Equal(new[] { "N-ALFA-1", "N-ALFA-2", "N-ALFA-3" }, e.LastActs.Select(x => x.NodeId).ToArray());
        }

        // ---- the defector ----

        [Fact]
        public void Defector_MovesOneBackwaterNodeToTheWeakerNeighbourThroughCaptureNode()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a = Force(e, ShockKind.Defector, "ALFA", states, world, t);

            Assert.Equal(new[] { "ALFA", "BRAV" }, a.Subjects);
            // The node touching BRAV's ground goes, not the lowest-held one.
            Assert.Equal("BRAV", Owner(world, "N-ALFA-7"));
            Assert.Equal(t.ConquerCapturedHoldStrength, world.Graph.Nodes["N-ALFA-7"].HoldStrength);
            Assert.Equal(7, Owned(world, "ALFA"));
            Assert.Equal(5, Owned(world, "BRAV"));
            Assert.Contains("SHOCK_ACT id=" + a.Id + " act=defect node=N-ALFA-7 from=ALFA to=BRAV", e.LastLines);
            Assert.Equal(new[] { "defect:N-ALFA-7" }, a.Acts.ToArray());
            Assert.Empty(world.RecentAbandonments);
        }

        // ---- the mass mutiny ----

        /// <summary><see cref="World"/> with ALFA at 20 nodes and SPRT (pirate, 2 nodes) bordering nobody.
        /// ALFA's nodes 5, 6 and 7 hold two armed hulls, a damaged one and magazines each.</summary>
        private static WorldModel MutinyWorld(out List<FactionState> states, FactionTuning t)
        {
            WorldModel world = World(out states, t, alfaNodes: 20);
            var cat = new ReinforceMissionSupport.ArmedCatalogue();
            cat.Armed.Add("Hull");
            world.PrefabCatalogue = cat;
            for (int i = 0; i < 2; i++)
            {
                SpatialNode n = world.Graph.Add(new Vec3(5000.0 + i * 10.0, 0, 0), 0.5, "N-SPRT-" + i);
                n.OwnerFactionTag = "SPRT";
                n.HoldStrength = 0.5;
            }
            states.Add(new FactionState { Tag = "SPRT", PersonalityId = "raider", RngSeed = 9 });
            foreach (int i in new[] { 5, 6, 7 })
            {
                SpatialNode n = world.Graph.Nodes["N-ALFA-" + i];
                n.ShipStock["Hull"] = 2;
                n.ListedForSale["Hull"] = 1;
                n.DamagedHulls.Add(new DamagedHull { PrefabId = "Hull" });
                n.Inventory["NATO_25x184mm"] = 40;
            }
            return world;
        }

        [Fact]
        public void MassMutiny_TurnsAShareOfTheStationsWithTheirGarrisonsAndStores()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = MutinyWorld(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a = Force(e, ShockKind.MassMutiny, "ALFA", states, world, t, 1.0);

            Assert.False(a.Dry);
            Assert.Equal(new[] { "ALFA", "SPRT" }, a.Subjects);
            // A quarter of 20: the garrisoned ones first, then the lowest hold.
            var gone = new[] { "N-ALFA-5", "N-ALFA-6", "N-ALFA-7", "N-ALFA-0", "N-ALFA-1" };
            Assert.Equal(gone, e.LastActs.Select(x => x.NodeId).ToArray());
            Assert.All(e.LastActs, x => Assert.Equal(ShockEngine.MutinyAct, x.Act));
            Assert.Equal(15, Owned(world, "ALFA"));
            Assert.Equal(7, Owned(world, "SPRT"));
            SpatialNode n = world.Graph.Nodes["N-ALFA-5"];
            Assert.Equal("SPRT", n.OwnerFactionTag);
            Assert.Equal(2, n.ShipStock["Hull"]);
            Assert.Single(n.DamagedHulls);
            Assert.Equal(40, n.Inventory["NATO_25x184mm"]);
            Assert.Empty(n.ListedForSale);
            Assert.Equal(1.0, n.HoldStrength);
            Assert.Empty(states[0].PendingFleets);      // nothing flew home
            Assert.Empty(world.RecentAbandonments);
            Assert.Equal(6, a.Projection.ActHulls);
            Assert.True(a.Projection.ActDps > 0);
            Assert.Contains("SHOCK_ACT id=" + a.Id + " act=mutiny node=N-ALFA-5 from=ALFA to=SPRT", e.LastLines);
        }

        [Fact]
        public void MassMutiny_TheShareFollowsTheMagnitude()
        {
            FactionTuning t = Tuning();
            foreach (var c in new[] { new { Mag = 0.0, Want = 2 }, new { Mag = 1.0, Want = 5 } })
            {
                List<FactionState> states;
                WorldModel world = MutinyWorld(out states, t);
                ShockEngine e = Engine(t, false);
                Assert.Equal(c.Want, Force(e, ShockKind.MassMutiny, "ALFA", states, world, t, c.Mag).Projection.ActNodes.Count);
            }
        }

        [Fact]
        public void MassMutiny_LeavesOutTheGroundThatMayNotTurn()
        {
            FactionTuning t = Tuning();
            t.NodeHubScore = 1;
            List<FactionState> states;
            WorldModel world = MutinyWorld(out states, t);
            for (int i = 0; i < 20; i++) world.Graph.Nodes["N-ALFA-" + i].Position = new Vec3(i * 1000.0, 0, 0);
            SpatialNode capital = world.Graph.Nodes["N-ALFA-5"];
            capital.StableStationId = 77;
            capital.Capabilities[NodeCapabilityKind.Refinery] = 3;
            states[0].PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Guard, ActorTag = "ALFA", TargetNodeId = "N-ALFA-6" });
            world.PlayersPresent.Add(new PlayerPresence { PositionKm = world.Graph.Nodes["N-ALFA-7"].Position });
            world.Graph.Nodes["N-ALFA-0"].OwnedSinceUtc = T0.AddHours(-1);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a = Force(e, ShockKind.MassMutiny, "ALFA", states, world, t, 1.0);
            Assert.Equal(new[] { "N-ALFA-1", "N-ALFA-2", "N-ALFA-3", "N-ALFA-4", "N-ALFA-8" }, a.Projection.ActNodes.ToArray());
        }

        [Fact]
        public void MassMutiny_HitsOnlyALargeNpcFactionAndNeedsPiratesToTurnTo()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = MutinyWorld(out states, t);
            ShockEngine e = Engine(t, false);
            Assert.Null(e.TargetRefusal(ShockKind.MassMutiny, "ALFA", states, world, t));
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.MassMutiny, "BRAV", states, world, t));   // no larger than the median
            ShockActiveDoc none;

            t.MutinyExemptTags = new[] { "ALFA" };
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.MassMutiny, "ALFA", states, world, t));
            t.MutinyExemptTags = new string[0];
            states[0].IsPlayerFaction = true;
            Assert.Equal("ALFA is excluded: player", e.Force(ShockKind.MassMutiny, "ALFA", 1.0, null, states, world, t, out none));
            states[0].IsPlayerFaction = false;
            states[3].DormantUntilUtc = T0.AddDays(2);
            Assert.StartsWith("no plan for ALFA", e.Force(ShockKind.MassMutiny, "ALFA", 1.0, null, states, world, t, out none));
            states[3].DormantUntilUtc = DateTime.MinValue;
            t.ResurgenceFullStrengthNodes = 2;
            Assert.StartsWith("no plan for ALFA", e.Force(ShockKind.MassMutiny, "ALFA", 1.0, null, states, world, t, out none));
            Assert.Equal(20, Owned(world, "ALFA"));
        }

        [Fact]
        public void MassMutiny_DryChangesNothingAndProjectsWhatWouldChangeSides()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = MutinyWorld(out states, t);
            ShockEngine e = Engine(t, false);
            ShockActiveDoc a = Force(e, ShockKind.MassMutiny, "ALFA", states, world, t, 1.0);
            Assert.True(a.Dry);
            Assert.Null(a.Acts);
            Assert.Empty(e.LastActs);
            Assert.Equal(20, Owned(world, "ALFA"));
            Assert.Equal(2, Owned(world, "SPRT"));
            Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_PROJECTED id=" + a.Id, StringComparison.Ordinal)
                && l.Contains(" act_nodes=N-ALFA-5,N-ALFA-6,N-ALFA-7,N-ALFA-0,N-ALFA-1 act_to=SPRT act_hulls=6 act_dps="));
        }

        [Fact]
        public void MassMutiny_IsPerformedExactlyOnceAcrossARestart()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = MutinyWorld(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a = Force(e, ShockKind.MassMutiny, "ALFA", states, world, t, 0.0);
            Assert.Equal(new[] { "mutiny:N-ALFA-5", "mutiny:N-ALFA-6" }, a.Acts.ToArray());

            ShocksDoc doc = RoundTrip(e);
            world.RestoreNode("ALFA", "N-ALFA-5", states[3]);
            var back = new ShockEngine();
            back.Load(doc, t, 1);
            back.Attach(world);
            List<string> lines = Drive(back, world, states, t, 30);
            Assert.Equal("ALFA", Owner(world, "N-ALFA-5"));
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_ACT", StringComparison.Ordinal));
        }

        // ---- never a player faction ----

        [Fact]
        public void Acts_NeverActOnAPlayerFaction()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t, playerBrav: true);
            ShockEngine e = Engine(t, true);
            states[0].IsPlayerFaction = true;
            ShockActiveDoc none;
            Assert.Equal("ALFA is excluded: player", e.Force(ShockKind.Secession, "ALFA", 1.0, null, states, world, t, out none));
            Assert.Equal("ALFA is excluded: player", e.Force(ShockKind.Defector, "ALFA", 1.0, null, states, world, t, out none));
            states[0].IsPlayerFaction = false;

            // ALFA's only weaker neighbour is a player faction: no defection has anywhere to go.
            Assert.StartsWith("no plan for ALFA", e.Force(ShockKind.Defector, "ALFA", 1.0, null, states, world, t, out none));
            Assert.Equal(8, Owned(world, "ALFA"));
            Assert.Equal(4, Owned(world, "BRAV"));

            // A running defection naming a player recipient (a faction that turned player while it ran) is
            // never performed: it ends on the player breaker instead.
            var doc = new ShocksDoc
            {
                Version = ShockEngine.DocVersion, Mode = ShockMode.Armed, ActsArmed = true, Seed = 1, Seq = 9,
                Active = new List<ShockActiveDoc>
                {
                    new ShockActiveDoc
                    {
                        Id = 9, Kind = ShockKind.Defector, Subjects = new[] { "ALFA", "BRAV" },
                        Scope = ShockScopeDoc.From(ShockScope.Faction("ALFA")), Phase = ShockPhase.Plateau,
                        BrewUtc = T0, OnsetUtc = T0, PlateauUtc = T0, DecayUtc = T0.AddHours(24), EndUtc = T0.AddHours(24),
                        Projection = new ShockProjectionDoc { ActNodes = new List<string> { "N-ALFA-7" }, ActTo = "BRAV", Nodes = 1 },
                    },
                },
            };
            var back = new ShockEngine();
            back.Load(doc, t, 1);
            List<string> lines = Drive(back, world, states, t, 1);
            Assert.Equal("ALFA", Owner(world, "N-ALFA-7"));
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_ACT", StringComparison.Ordinal));
            Assert.Contains("SHOCK_BREAKER id=9 trip=player", lines);
        }

        // ---- only when armed ----

        [Fact]
        public void Acts_StayDryWhenActsAreNotArmed_EvenWithModifiersArmed_AndProjectWhereTheGroundWouldGo()
        {
            foreach (bool modifiersArmed in new[] { true, false })
            {
                FactionTuning t = Tuning();
                t.ShockFactionCooldownDays = 0;
                List<FactionState> states;
                WorldModel world = World(out states, t);
                ShockEngine e = Engine(t, false, modifiersArmed);
                ShockActiveDoc sec = Force(e, ShockKind.Secession, "ALFA", states, world, t, 1.0);
                List<string> secLines = e.LastLines.ToList();
                Assert.Empty(e.LastActs);
                ShockActiveDoc def;
                Assert.StartsWith("no plan for CHAR", e.Force(ShockKind.Defector, "CHAR", 1.0, null, states, world, t, out def));   // CHAR borders nobody
                ShockCancelResult cancelled;
                Assert.Null(e.Cancel("all", true, world.UtcNow, t, out cancelled));
                def = Force(e, ShockKind.Defector, "ALFA", states, world, t);
                List<string> defLines = e.LastLines.ToList();

                Assert.True(sec.Dry);
                Assert.True(def.Dry);
                Assert.Equal(8, Owned(world, "ALFA"));
                Assert.Equal(4, Owned(world, "BRAV"));
                Assert.Empty(world.RecentAbandonments);
                Assert.Null(sec.Acts);
                Assert.Null(def.Acts);
                Assert.Empty(e.LastActs);
                Assert.Contains(secLines, l => l.StartsWith("SHOCK_WOULD_FIRE id=" + sec.Id, StringComparison.Ordinal));
                Assert.Contains(secLines, l => l.StartsWith("SHOCK_PROJECTED id=" + sec.Id, StringComparison.Ordinal)
                                               && l.EndsWith(" act_nodes=N-ALFA-0,N-ALFA-1,N-ALFA-2 act_to=UNKN", StringComparison.Ordinal));
                Assert.Contains(defLines, l => l.StartsWith("SHOCK_PROJECTED id=" + def.Id, StringComparison.Ordinal)
                                               && l.EndsWith(" act_nodes=N-ALFA-7 act_to=BRAV", StringComparison.Ordinal));
                Assert.DoesNotContain(secLines.Concat(defLines), l => l.StartsWith("SHOCK_ACT", StringComparison.Ordinal));
            }
        }

        // ---- exactly once ----

        [Fact]
        public void Secession_IsPerformedExactlyOnceAcrossARestart()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a = Force(e, ShockKind.Secession, "ALFA", states, world, t, 0.0);
            Assert.Equal(NeutralFaction.Tag, Owner(world, "N-ALFA-0"));

            ShocksDoc doc = RoundTrip(e);
            Assert.Equal(new[] { "secede:N-ALFA-0" }, doc.Active.Single(x => x.Id == a.Id).Acts.ToArray());
            // ALFA takes the ground back: a second performance would have something to take.
            world.RestoreNode("ALFA", "N-ALFA-0", null);
            var back = new ShockEngine();
            back.Load(doc, t, 1);
            back.Attach(world);
            List<string> lines = Drive(back, world, states, t, 30);

            Assert.Equal("ALFA", Owner(world, "N-ALFA-0"));
            Assert.Equal(8, Owned(world, "ALFA"));
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_ACT", StringComparison.Ordinal));
            Assert.Contains("SHOCK_ENDED id=" + a.Id + " kind=Secession reason=expired", lines);
        }

        [Fact]
        public void Defector_IsPerformedExactlyOnceAcrossARestart()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            ShockActiveDoc a = Force(e, ShockKind.Defector, "ALFA", states, world, t);
            Assert.Equal("BRAV", Owner(world, "N-ALFA-7"));

            ShocksDoc doc = RoundTrip(e);
            world.RestoreNode("ALFA", "N-ALFA-7", states[1]);
            var back = new ShockEngine();
            back.Load(doc, t, 1);
            back.Attach(world);
            List<string> lines = Drive(back, world, states, t, 30);

            Assert.Equal("ALFA", Owner(world, "N-ALFA-7"));
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_ACT", StringComparison.Ordinal));
            Assert.Contains("SHOCK_ENDED id=" + a.Id + " kind=Defector reason=expired", lines);
        }

        // ---- succession, the permanent half ----

        private static PersonalityTrait SuccessionTraitOf(string personalityId, out double sign)
        {
            return ShockDefinitions.SuccessionTrait(Personalities.Get(personalityId), out sign);
        }

        [Fact]
        public void Succession_SettlesItsTraitWhenTheInterregnumEnds_AndTheResolverAppliesItAfterAReload()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            e.Attach(world);
            Personality basis = Personalities.Get("mercantile");
            double sign;
            PersonalityTrait trait = SuccessionTraitOf("mercantile", out sign);
            double base0 = EffectivePersonality.TraitOf(basis, trait);
            Assert.DoesNotContain("Settled", Json(e));

            ShockActiveDoc a = Force(e, ShockKind.Succession, "ALFA", states, world, t, 0.0);
            double peak = a.Projection.TraitDelta;
            Assert.Equal(0.1 * sign, peak, 6);
            Assert.Equal(Math.Round(base0 + peak, 4), a.Projection.SettleValue);

            // Just before the decay the interregnum's own offset is at its peak; just after, the settled
            // offset carries it, so the trait does not move at the hand-over.
            double hoursToDecay = (a.DecayUtc - world.UtcNow).TotalHours;
            List<string> lines = Drive(e, world, states, t, hoursToDecay - 0.25);
            double before = EffectivePersonality.TraitOf(EffectivePersonality.Resolve(basis, "ALFA", world.Modifiers), trait);
            Assert.Equal(base0 + peak, before, 6);
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_ACT", StringComparison.Ordinal));
            lines = Drive(e, world, states, t, 0.5);
            double after = EffectivePersonality.TraitOf(EffectivePersonality.Resolve(basis, "ALFA", world.Modifiers), trait);
            Assert.Equal(before, after, 6);
            string key = EffectivePersonality.TraitKey(trait);
            Assert.Contains(lines, l => l.StartsWith("SHOCK_ACT id=" + a.Id + " act=settle node=- from=ALFA to=ALFA trait=" + key, StringComparison.Ordinal));
            Assert.Equal(peak, e.SettledOffset("ALFA", trait), 6);

            // The interregnum ends; the settled leaning stays, and survives a reload into a fresh world.
            lines = Drive(e, world, states, t, 12);
            Assert.Contains("SHOCK_ENDED id=" + a.Id + " kind=Succession reason=expired", lines);
            Assert.Equal(base0 + peak, EffectivePersonality.TraitOf(EffectivePersonality.Resolve(basis, "ALFA", world.Modifiers), trait), 6);
            Assert.Contains("\"Settled\"", Json(e));

            List<FactionState> states2;
            WorldModel fresh = World(out states2, t);
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "ALFA", fresh.Modifiers));
            var back = new ShockEngine();
            back.Load(RoundTrip(e), t, 1);
            back.Attach(fresh);
            Dictionary<string, Personality> table = Personalities.All();
            Personality resolved = EffectivePersonality.Resolve(table, states2[0], fresh.Modifiers);
            Assert.NotSame(table["mercantile"], resolved);
            Assert.Same(table["mercantile"], resolved.Basis);
            Assert.Equal(base0 + peak, EffectivePersonality.TraitOf(resolved, trait), 6);
            Assert.Same(table["settler"], EffectivePersonality.Resolve(table, states2[1], fresh.Modifiers));

            // Disarming takes nothing back.
            int ended;
            Assert.Null(back.Disarm(fresh.UtcNow, t, "test", out ended));
            Assert.Equal(base0 + peak, EffectivePersonality.TraitOf(EffectivePersonality.Resolve(basis, "ALFA", fresh.Modifiers), trait), 6);
        }

        [Fact]
        public void Succession_SettlesExactlyOnceAcrossARestart()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, true);
            e.Attach(world);
            double sign;
            PersonalityTrait trait = SuccessionTraitOf("mercantile", out sign);
            ShockActiveDoc a = Force(e, ShockKind.Succession, "ALFA", states, world, t, 0.0);
            double peak = a.Projection.TraitDelta;
            Drive(e, world, states, t, (a.DecayUtc - world.UtcNow).TotalHours + 1);
            Assert.Equal(peak, e.SettledOffset("ALFA", trait), 6);

            // Saved mid-decay, the shock still running with its settle recorded.
            ShocksDoc doc = RoundTrip(e);
            Assert.Contains(doc.Active, x => x.Id == a.Id && x.Acts.Contains("settle:" + EffectivePersonality.TraitKey(trait)));
            var back = new ShockEngine();
            back.Load(doc, t, 1);
            back.Attach(world);
            List<string> lines = Drive(back, world, states, t, 12);

            Assert.Equal(peak, back.SettledOffset("ALFA", trait), 6);
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_ACT", StringComparison.Ordinal));
            Assert.Contains("SHOCK_ENDED id=" + a.Id + " kind=Succession reason=expired", lines);
        }

        [Fact]
        public void Succession_WithoutActsArmed_OrCutShort_LeavesNothingBehind()
        {
            FactionTuning t = Tuning();
            Personality basis = Personalities.Get("mercantile");
            double sign;
            PersonalityTrait trait = SuccessionTraitOf("mercantile", out sign);

            // Modifiers armed, acts not: the interregnum runs live and ends without residue.
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Engine(t, false);
            e.Attach(world);
            ShockActiveDoc a = Force(e, ShockKind.Succession, "ALFA", states, world, t, 1.0);
            Assert.False(a.Dry);
            List<string> lines = Drive(e, world, states, t, 2);
            Assert.NotSame(basis, EffectivePersonality.Resolve(basis, "ALFA", world.Modifiers));
            lines.AddRange(Drive(e, world, states, t, 50));
            Assert.Contains("SHOCK_ENDED id=" + a.Id + " kind=Succession reason=expired", lines);
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_ACT", StringComparison.Ordinal));
            Assert.Equal(0.0, e.SettledOffset("ALFA", trait));
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "ALFA", world.Modifiers));
            Assert.DoesNotContain("Settled", Json(e));

            // Acts armed, but cancelled during the interregnum: nothing settles.
            world = World(out states, t);
            e = Engine(t, true);
            e.Attach(world);
            a = Force(e, ShockKind.Succession, "ALFA", states, world, t, 1.0);
            Drive(e, world, states, t, 6);
            ShockCancelResult cancelled;
            Assert.Null(e.Cancel(a.Id.ToString(), false, world.UtcNow, t, out cancelled));
            lines = Drive(e, world, states, t, 50);
            Assert.Contains("SHOCK_ENDED id=" + a.Id + " kind=Succession reason=cancelled", lines);
            Assert.Equal(0.0, e.SettledOffset("ALFA", trait));
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "ALFA", world.Modifiers));
        }

        // ---- dry purity ----

        [Fact]
        public void DryPurity_DryActsEndIdenticalToAScenarioWithoutTheEngine()
        {
            var refusals = new List<string>();
            Func<bool, Action<int, ShockEngine, WorldModel, List<FactionState>>> make = succession => (tick, engine, world, states) =>
            {
                if (tick == 1)
                {
                    world.Graph.Nodes["N-ALFA-3"].Neighbors.Add("N-BRAV-0");
                    world.Graph.Nodes["N-BRAV-0"].Neighbors.Add("N-ALFA-3");
                    world.Tuning.ShockMinNodes = 3;
                    world.Tuning.ShockFactionCooldownDays = 0;
                }
                if (engine == null) return;
                ShockActiveDoc a;
                ShockCancelResult cancelled;
                if (tick == 44 || tick == 54) engine.Cancel("all", true, world.UtcNow, world.Tuning, out cancelled);
                if (tick == 35) refusals.Add(engine.Force(ShockKind.Secession, "ALFA", 1.0, null, states, world, world.Tuning, out a));
                if (tick == 45) refusals.Add(engine.Force(ShockKind.Defector, "ALFA", 1.0, null, states, world, world.Tuning, out a));
                if (succession && tick == 55) refusals.Add(engine.Force(ShockKind.Succession, "ALFA", 1.0, null, states, world, world.Tuning, out a));
            };
            string control = ShockPurityHarness.Run(null, onTick: make(true));

            // Wholly dry.
            var dry = new ShockEngine();
            dry.Load(null, TestSupport.Tuning(), 9);
            Assert.Equal(control, ShockPurityHarness.Run(dry, onTick: make(true)));
            Assert.Equal(new string[] { null, null, null }, refusals.ToArray());
            Assert.Contains(dry.History, h => h.Kind == ShockKind.Secession && h.Dry && h.Projection.ActNodes != null);
            Assert.Contains(dry.History, h => h.Kind == ShockKind.Defector && h.Dry && h.Projection.ActNodes != null);
            Assert.False(dry.Modifiers.HasSettled);

            // Modifiers armed, acts not: the node acts stay dry.
            refusals.Clear();
            var modsOnly = new ShockEngine();
            modsOnly.Load(new ShocksDoc { Version = ShockEngine.DocVersion, Mode = ShockMode.Armed, Seed = 9 }, TestSupport.Tuning(), 9);
            string controlNoSuccession = ShockPurityHarness.Run(null, onTick: make(false));
            Assert.Equal(controlNoSuccession, ShockPurityHarness.Run(modsOnly, onTick: make(false)));
            Assert.Equal(new string[] { null, null }, refusals.ToArray());

            // The same run with acts armed does change the world.
            var live = new ShockEngine();
            live.Load(new ShocksDoc { Version = ShockEngine.DocVersion, Mode = ShockMode.Armed, ActsArmed = true, Seed = 9 }, TestSupport.Tuning(), 9);
            Assert.NotEqual(controlNoSuccession, ShockPurityHarness.Run(live, onTick: make(false)));
        }
    }
}
