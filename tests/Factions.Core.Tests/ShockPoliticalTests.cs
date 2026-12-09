using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks, slice 8: the political set. The effective-personality resolver behind the
    /// <see cref="ShockChannel.TraitDelta"/> and <see cref="ShockChannel.TemperatureDelta"/> seams, the
    /// <see cref="ShockChannel.HoldDecay"/> seam on backwater nodes, succession and unrest: identity when
    /// dry or idle, movement when armed, preconditions, exclusions and projections
    /// (docs/world-shocks.md, Political).</summary>
    public class ShockPoliticalTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);
        private static readonly string[] Tags = { "ALFA", "BRAV", "CHAR" };

        /// <summary>ALFA (mercantile, 6 nodes, most of the money), BRAV and CHAR (settler, 4 nodes each).
        /// Every node is held at 0.8, never reinforced, and is backwater: no hull, no patrol, no player,
        /// not recently taken.</summary>
        private static WorldModel World(out List<FactionState> states, FactionTuning t)
        {
            WorldModel world = TestSupport.World(5);
            world.Tuning = t;
            world.UtcNow = T0;
            states = new List<FactionState>();
            int[] counts = { 6, 4, 4 };
            long[] money = { 900000, 200000, 300000 };
            for (int f = 0; f < Tags.Length; f++)
            {
                for (int i = 0; i < counts[f]; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 1000.0 + i * 10.0, 0, 0), 0.5, "N-" + Tags[f] + "-" + i);
                    n.OwnerFactionTag = Tags[f];
                    n.HoldStrength = 0.8;
                }
                world.SetTreasury(Tags[f], money[f]);
                var st = new FactionState { Tag = Tags[f], PersonalityId = f == 0 ? "mercantile" : "settler", RngSeed = 3 + f };
                foreach (string o in Tags) if (o != Tags[f]) st.Relations[o] = 0.1;
                states.Add(st);
            }
            return world;
        }

        private static FactionTuning Tuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ShockWarmupDays = 0;
            return t;
        }

        private static ShockEngine Dry(FactionTuning t)
        {
            var e = new ShockEngine();
            e.Load(null, t, 4242);
            return e;
        }

        private static ShockEngine Armed(FactionTuning t)
        {
            var e = new ShockEngine();
            e.Load(new ShocksDoc { Mode = ShockMode.Armed }, t, 4242);
            return e;
        }

        /// <summary>Steps every five minutes for <paramref name="hours"/>, every faction reporting
        /// <paramref name="kind"/> each tick, and returns every line.</summary>
        private static List<string> Drive(ShockEngine e, WorldModel world, List<FactionState> states, FactionTuning t,
                                          double hours, ActionKind kind = ActionKind.Idle)
        {
            var lines = new List<string>();
            var inputs = new ShockInputs();
            int ticks = (int)Math.Round(hours * 12);
            for (int i = 0; i < ticks; i++)
            {
                world.UtcNow = world.UtcNow + Tick;
                foreach (FactionState st in states) inputs.OnDecision(st.Tag, kind);
                e.Step(states, world, t, inputs);
                lines.AddRange(e.LastLines);
            }
            return lines;
        }

        private static ShockActiveDoc Force(ShockEngine e, ShockKind kind, string tag, List<FactionState> states, WorldModel world,
                                            FactionTuning t, double magnitude = 1.0, double? hours = null)
        {
            ShockActiveDoc a;
            string refusal = e.Force(kind, tag, magnitude, hours, states, world, t, out a);
            Assert.True(refusal == null, refusal);
            return a;
        }

        // ---- the resolver ----

        [Fact]
        public void Resolver_IsTheBaseProfileItselfWhenDryOrIdle()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            Dictionary<string, Personality> table = Personalities.All();
            Personality basis = table["mercantile"];

            // No engine attached.
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "ALFA", world.Modifiers));
            Assert.Same(basis, EffectivePersonality.Resolve(table, states[0], world.Modifiers));
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "ALFA", null));

            // A dry engine running a succession and an unrest on ALFA.
            ShockEngine dry = Dry(t);
            dry.Attach(world);
            Drive(dry, world, states, t, 1);
            Force(dry, ShockKind.Succession, "ALFA", states, world, t);
            Drive(dry, world, states, t, 8);
            Assert.True(dry.Active.Any(a => a.Kind == ShockKind.Succession && a.Dry));
            Assert.True(world.Modifiers.IsIdentity);
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "ALFA", world.Modifiers));

            // An armed engine whose only active shock lays no personality offset on ALFA.
            List<FactionState> s2;
            WorldModel w2 = World(out s2, t);
            ShockEngine armed = Armed(t);
            armed.Attach(w2);
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "ALFA", w2.Modifiers));
            Force(armed, ShockKind.Unrest, "ALFA", s2, w2, t);
            Drive(armed, w2, s2, t, 8);
            Assert.False(w2.Modifiers.IsIdentity);
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "ALFA", w2.Modifiers));
            Assert.Equal(0.65, basis.Traits.Mercantilism);
        }

        [Fact]
        public void Resolver_AnArmedSuccessionShiftsOneTraitAndTheTemperatureOnACopy()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Armed(t);
            e.Attach(world);
            Dictionary<string, Personality> table = Personalities.All();
            Personality basis = table["mercantile"];

            Force(e, ShockKind.Succession, "ALFA", states, world, t);
            Drive(e, world, states, t, 6);   // past the 4 h ramp

            Personality eff = EffectivePersonality.Resolve(table, states[0], world.Modifiers);
            Assert.NotSame(basis, eff);
            Assert.Same(basis, eff.Basis);
            // mercantile's furthest-from-middle trait is xenophobia (0.05), moved up by the peak 0.3.
            Assert.Equal(0.35, eff.Traits.Xenophobia, 9);
            Assert.Equal(basis.Traits.Mercantilism, eff.Traits.Mercantilism);
            Assert.Equal(basis.Traits.Aggression, eff.Traits.Aggression);
            Assert.Equal(basis.Traits.Expansionism, eff.Traits.Expansionism);
            Assert.Equal(basis.Temperature + 0.25, eff.Temperature, 9);
            foreach (Factions.Core.Drive d in new[] { Factions.Core.Drive.Security, Factions.Core.Drive.Growth, Factions.Core.Drive.Wealth, Factions.Core.Drive.Rivalry, Factions.Core.Drive.Caution })
                Assert.Equal(basis.Weights[d], eff.Weights[d]);

            // The shared base profile is untouched, and resolving the copy again adds nothing twice.
            Assert.Equal(0.05, basis.Traits.Xenophobia);
            Assert.Equal(0.6, basis.Temperature);
            Personality again = EffectivePersonality.Resolve(eff, "ALFA", world.Modifiers);
            Assert.Equal(0.35, again.Traits.Xenophobia, 9);
            Assert.Same(basis, again.Basis);

            // Another faction of the same personality is not shifted.
            Assert.Same(basis, EffectivePersonality.Resolve(basis, "BRAV", world.Modifiers));

            // Cancelled to identity at once: the base again.
            ShockCancelResult r;
            Assert.Null(e.Cancel("all", true, world.UtcNow, t, out r));
            Assert.Same(basis, EffectivePersonality.Resolve(eff, "ALFA", world.Modifiers));
        }

        [Fact]
        public void Resolver_ClampsTraitsToTheUnitRangeAndTemperatureAboveItsFloor()
        {
            var mods = new WorldModifiers();
            mods.Rebuild(new[]
            {
                new ShockModifierValue(ShockChannel.TraitDelta, EffectivePersonality.TraitScope("X", PersonalityTrait.Expansionism), 0.3),
                new ShockModifierValue(ShockChannel.TraitDelta, EffectivePersonality.TraitScope("X", PersonalityTrait.Xenophobia), -0.3),
                new ShockModifierValue(ShockChannel.TemperatureDelta, ShockScope.Faction("X"), -0.3),
            });
            mods.SetArmed(true);
            Personality settler = Personalities.Get("settler");   // exp 1.0, xeno 0.3, temp 0.4
            Personality eff = EffectivePersonality.Resolve(settler, "X", mods);
            Assert.Equal(1.0, eff.Traits.Expansionism);
            Assert.Equal(0.0, eff.Traits.Xenophobia, 9);
            Assert.Equal(0.1, eff.Temperature, 9);
            Personality factorum = Personalities.Get("factorum");   // temp 0.2
            Assert.Equal(EffectivePersonality.MinTemperature, EffectivePersonality.Resolve(factorum, "X", mods).Temperature);
            Assert.True(EffectivePersonality.Resolve(factorum, "X", mods).Traits.Implacable);
        }

        // ---- dry purity and the armed seams on the brain ----

        [Fact]
        public void DryPurity_PoliticalShocksFiringLeaveTheDecisionSequenceUnchanged()
        {
            var lines = new List<string>();
            Action<int, ShockEngine, WorldModel, List<FactionState>> onTick = (tick, engine, world, states) =>
            {
                if (tick == 1) world.Tuning.ShockMinNodes = 0;
                if (engine == null) return;
                ShockActiveDoc a;
                if (tick == 2) Assert.Null(engine.Force(ShockKind.Succession, "ALFA", 1.0, null, states, world, world.Tuning, out a));
                if (tick == 3) Assert.Null(engine.Force(ShockKind.Unrest, "BRAV", 1.0, null, states, world, world.Tuning, out a));
                if (tick == 2 || tick == 3) lines.AddRange(engine.LastLines);
                Assert.True(world.Modifiers.IsIdentity);
            };
            string without = ShockPurityHarness.Run(null, 288, 7, onTick);
            ShockEngine e = Dry(TestSupport.Tuning());
            string with = ShockPurityHarness.Run(e, 288, 7, onTick);
            Assert.Contains(lines, l => l.StartsWith("SHOCK_WOULD_FIRE", StringComparison.Ordinal) && l.Contains(" kind=Succession "));
            Assert.Contains(lines, l => l.StartsWith("SHOCK_PROJECTED", StringComparison.Ordinal) && l.Contains(" kind=Unrest "));
            Assert.Equal(without, with);

            // The same run with the modifier class armed does change the decisions and the holds.
            ShockEngine live = Armed(TestSupport.Tuning());
            Assert.NotEqual(without, ShockPurityHarness.Run(live, 288, 7, (tick, engine, world, states) =>
            {
                if (tick == 1) world.Tuning.ShockMinNodes = 0;
                ShockActiveDoc a;
                if (tick == 2) Assert.Null(engine.Force(ShockKind.Succession, "ALFA", 1.0, null, states, world, world.Tuning, out a));
                if (tick == 3) Assert.Null(engine.Force(ShockKind.Unrest, "BRAV", 1.0, null, states, world, world.Tuning, out a));
            }));
        }

        [Fact]
        public void TraitAndTemperatureSeams_AnArmedSuccessionAloneChangesTheBrainsDecisions()
        {
            Action<int, ShockEngine, WorldModel, List<FactionState>> onTick = (tick, engine, world, states) =>
            {
                if (tick == 1) world.Tuning.ShockMinNodes = 0;
                if (engine == null) return;
                ShockActiveDoc a;
                if (tick == 2) Assert.Null(engine.Force(ShockKind.Succession, "BRAV", 1.0, null, states, world, world.Tuning, out a));
            };
            string control = ShockPurityHarness.Run(null, 288, 7, onTick);
            Assert.Equal(control, ShockPurityHarness.Run(Dry(TestSupport.Tuning()), 288, 7, onTick));
            string armed = ShockPurityHarness.Run(Armed(TestSupport.Tuning()), 288, 7, onTick);
            Func<string, string> brav = s => string.Join("\n", s.Split('\n').Where(l => l.Contains(" BRAV ") && char.IsDigit(l[0])));
            Assert.NotEqual(brav(control), brav(armed));
        }

        // ---- the hold-decay seam ----

        [Fact]
        public void HoldDecaySeam_AnArmedUnrestSpeedsDecayOnlyOnTheTargetsBackwaterAndOnlyWhileItHoldsThem()
        {
            FactionTuning t = Tuning();
            List<FactionState> sa, sd;
            WorldModel armedWorld = World(out sa, t);
            WorldModel dryWorld = World(out sd, t);
            ShockEngine armed = Armed(t), dry = Dry(t);
            armed.Attach(armedWorld);
            dry.Attach(dryWorld);
            ShockActiveDoc a = Force(armed, ShockKind.Unrest, "ALFA", sa, armedWorld, t);
            Force(dry, ShockKind.Unrest, "ALFA", sd, dryWorld, t);
            Assert.Equal(6, a.Projection.Modifiers.Count);
            Drive(armed, armedWorld, sa, t, 8);
            Drive(dry, dryWorld, sd, t, 8);

            // One node changes hands before the decay pass: the factor lapses with ALFA's hold on it.
            armedWorld.Graph.Nodes["N-ALFA-5"].OwnerFactionTag = "BRAV";
            dryWorld.Graph.Nodes["N-ALFA-5"].OwnerFactionTag = "BRAV";

            armedWorld.DecayInfluence(0.01, 0.01, sa);
            dryWorld.DecayInfluence(0.01, 0.01, sd);
            for (int i = 0; i < 5; i++)
            {
                string id = "N-ALFA-" + i;
                Assert.Equal(0.79, dryWorld.Graph.Nodes[id].HoldStrength, 9);
                Assert.Equal(0.8 - 0.025, armedWorld.Graph.Nodes[id].HoldStrength, 9);   // peak x2.5 on the plateau
            }
            Assert.Equal(0.79, armedWorld.Graph.Nodes["N-ALFA-5"].HoldStrength, 9);
            foreach (string tag in new[] { "BRAV", "CHAR" })
                for (int i = 0; i < 4; i++)
                    Assert.Equal(dryWorld.Graph.Nodes["N-" + tag + "-" + i].HoldStrength, armedWorld.Graph.Nodes["N-" + tag + "-" + i].HoldStrength);
        }

        [Fact]
        public void HoldDecaySeam_ADryUnrestDecaysExactlyAsNoEngine()
        {
            FactionTuning t = Tuning();
            List<FactionState> sc, sd;
            WorldModel control = World(out sc, t);
            WorldModel dryWorld = World(out sd, t);
            ShockEngine dry = Dry(t);
            dry.Attach(dryWorld);
            Force(dry, ShockKind.Unrest, "ALFA", sd, dryWorld, t);
            for (int i = 0; i < 24; i++)
            {
                control.UtcNow = control.UtcNow + Tick;
                Drive(dry, dryWorld, sd, t, 1.0 / 12);
                control.DecayInfluence(0.003, 0.003, sc);
                dryWorld.DecayInfluence(0.003, 0.003, sd);
            }
            foreach (SpatialNode n in control.Graph.Nodes.Values)
                Assert.Equal(n.HoldStrength.ToString("R"), dryWorld.Graph.Nodes[n.Id].HoldStrength.ToString("R"));
        }

        // ---- preconditions and exclusions ----

        [Fact]
        public void Succession_RefusesWithoutStillDecisionsAndAcceptsAStagnantFaction()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Dry(t);
            e.Attach(world);
            Assert.StartsWith("precondition(ALFA:decisions=unread", e.TargetRefusal(ShockKind.Succession, "ALFA", states, world, t));

            ActionKind[] varied = { ActionKind.Trade, ActionKind.Claim, ActionKind.Raid, ActionKind.Reinforce, ActionKind.Expand, ActionKind.Develop, ActionKind.Patrol, ActionKind.Haul };
            var inputs = new ShockInputs();
            for (int i = 0; i < 48; i++)
            {
                world.UtcNow = world.UtcNow + Tick;
                foreach (ActionKind k in varied) inputs.OnDecision("ALFA", k);
                e.Step(states, world, t, inputs);
            }
            string lively = e.TargetRefusal(ShockKind.Succession, "ALFA", states, world, t);
            Assert.StartsWith("precondition(ALFA:stillness=", lively);

            ShockEngine still = Dry(t);
            still.Attach(world);
            Drive(still, world, states, t, 4, ActionKind.Idle);
            Assert.Null(still.TargetRefusal(ShockKind.Succession, "ALFA", states, world, t));
        }

        [Fact]
        public void Unrest_RefusesAFactionWithNoBackwater()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Dry(t);
            e.Attach(world);
            Assert.Null(e.TargetRefusal(ShockKind.Unrest, "ALFA", states, world, t));
            foreach (SpatialNode n in world.Graph.OwnedBy("ALFA")) n.OwnedSinceUtc = world.UtcNow;   // every node freshly taken
            Assert.Equal("precondition(ALFA:backwater=0,nodes=6)", e.TargetRefusal(ShockKind.Unrest, "ALFA", states, world, t));
        }

        [Fact]
        public void Political_APlayerFactionIsNeverATarget()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Dry(t);
            e.Attach(world);
            Drive(e, world, states, t, 4, ActionKind.Idle);
            states[0].IsPlayerFaction = true;
            Assert.Equal("player", e.TargetRefusal(ShockKind.Succession, "ALFA", states, world, t));
            Assert.Equal("player", e.TargetRefusal(ShockKind.Unrest, "ALFA", states, world, t));
            ShockActiveDoc a;
            Assert.Contains("player", e.Force(ShockKind.Succession, "ALFA", 1.0, null, states, world, t, out a));
            Assert.Contains("player", e.Force(ShockKind.Unrest, "ALFA", 1.0, null, states, world, t, out a));
            foreach (ShockKind k in new[] { ShockKind.Succession, ShockKind.Unrest })
            {
                ShockKindEvaluation ke = e.Evaluate(states, world, t).Kinds.First(x => x.Definition.Kind == k);
                Assert.DoesNotContain(ke.Candidates, c => c.Target == "ALFA");
            }
        }

        // ---- projections ----

        [Fact]
        public void Projection_SuccessionNamesTheTraitAndItsOffset()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = Dry(t);
            e.Attach(world);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.Succession, "BRAV", 0.5, null, states, world, t, out a));
            Assert.Equal("expansionism", a.Projection.Trait);   // settler: expansionism 1.0, moved down
            Assert.Equal(-0.2, a.Projection.TraitDelta, 9);
            Assert.Contains(a.Projection.Modifiers, m => m.Channel == ShockChannel.TemperatureDelta && Math.Abs(m.Peak - 0.175) < 1e-9);
            string projected = e.LastLines.First(l => l.StartsWith("SHOCK_PROJECTED", StringComparison.Ordinal));
            Assert.EndsWith(" trait=expansionism trait_delta=-0.200 settle_value=0.800", projected);   // what acts would settle
            Assert.Contains("TraitDelta:faction:BRAV/expansionism@-0.200", projected);
            Assert.Contains("TemperatureDelta:faction:BRAV@0.175", projected);
            Assert.DoesNotContain(e.LastLines, l => l.StartsWith("SHOCK_BREWING", StringComparison.Ordinal));
            Assert.True(a.EndUtc - a.OnsetUtc <= TimeSpan.FromHours(48) && a.EndUtc - a.OnsetUtc >= TimeSpan.FromHours(24));
        }

        [Fact]
        public void Projection_UnrestCountsTheBackwaterAndTheHoldLostPerDay()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            // Two of ALFA's six nodes are not backwater: freshly taken.
            world.Graph.Nodes["N-ALFA-0"].OwnedSinceUtc = world.UtcNow;
            world.Graph.Nodes["N-ALFA-1"].OwnedSinceUtc = world.UtcNow;
            world.Graph.Nodes["N-ALFA-3"].HoldStrength = 0.4;
            ShockEngine e = Dry(t);
            e.Attach(world);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.Unrest, "ALFA", 1.0, null, states, world, t, out a));
            Assert.Equal(4, a.Projection.Nodes);
            // (2.5 - 1) x 0.24 per hour x 24 h on each of 4 nodes.
            Assert.Equal(4 * 1.5 * 0.24 * 24, a.Projection.HoldLossPerDay, 6);
            Assert.Equal("node:N-ALFA-3/ALFA", a.Projection.Modifiers[0].Scope.ToScope().ToString());   // lowest hold first
            string projected = e.LastLines.First(l => l.StartsWith("SHOCK_PROJECTED", StringComparison.Ordinal));
            Assert.Contains(" nodes=4 ", projected);
            Assert.EndsWith(" hold_loss_per_day=34.56", projected);
        }

        [Fact]
        public void Unrest_LaysAtMostTheCapOfBackwaterNodes()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            for (int i = 6; i < 14; i++)
            {
                SpatialNode n = world.Graph.Add(new Vec3(i * 10.0, 0, 0), 0.5, "N-ALFA-" + i);
                n.OwnerFactionTag = "ALFA";
                n.HoldStrength = 0.8;
            }
            ShockEngine e = Dry(t);
            e.Attach(world);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.Unrest, "ALFA", 1.0, null, states, world, t, out a));
            Assert.Equal(ShockDefinitions.UnrestMaxNodes, a.Projection.Modifiers.Count);
            Assert.Equal(ShockDefinitions.UnrestMaxNodes, a.Projection.Nodes);
        }

        [Fact]
        public void Definitions_ThePoliticalRowsAreHarmfulModifiersInsideTheirBands()
        {
            ShockDefinition s = ShockDefinitions.Get(ShockKind.Succession);
            ShockDefinition u = ShockDefinitions.Get(ShockKind.Unrest);
            Assert.NotNull(s);
            Assert.NotNull(u);
            foreach (ShockDefinition d in new[] { s, u })
            {
                Assert.Equal(ShockDomain.Political, d.Domain);
                Assert.Equal(ShockAxis.Harm, d.Axis);
                Assert.Equal(ShockEffectClass.Modifiers, d.EffectClass);
                foreach (ShockModifierSpec m in d.Modifiers)
                {
                    Assert.Equal(m.PeakMin, ShockChannels.Clamp(m.Channel, m.PeakMin));
                    Assert.Equal(m.PeakMax, ShockChannels.Clamp(m.Channel, m.PeakMax));
                }
            }
            Assert.False(s.Foreshadowed);
            Assert.True(u.Foreshadowed);
            Assert.Equal(48, s.Envelope.MaxHours);
            Assert.Equal(72, u.Envelope.MaxHours);
            Assert.Equal(ShockRole.Stagnant, s.Role);
            Assert.Equal(ShockRole.Dominant, u.Role);
        }
    }
}
