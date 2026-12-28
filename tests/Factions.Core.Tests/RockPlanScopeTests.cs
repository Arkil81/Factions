using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// FAC-543: a feature rock's authored deposit knobs must reach every build of it, including SE's
    /// regeneration from replicated storage after the first edit, where only the seed identifies it.
    /// </summary>
    public sealed class RockPlanScopeTests : IDisposable
    {
        private const float WorldCount = 2f;
        private const float WorldSize = 30f;

        private readonly Harmony _harmony = new Harmony("factions.tests.rockplan." + Guid.NewGuid().ToString("N"));

        public RockPlanScopeTests() { RockPlanScope.Clear(); }

        public void Dispose()
        {
            RockPlanScope.Clear();
            _harmony.UnpatchAll(_harmony.Id);
        }

        private static int UniqueSeed() { return Guid.NewGuid().GetHashCode(); }

        [Fact]
        public void A_regeneration_by_seed_alone_gets_the_registered_deposit_knobs()
        {
            int seed = UniqueSeed();
            RockPlanScope.Register(seed, RockPlan.Of("Iron", 20.0, 8.0));

            RockPlanScope.SeedState prior = RockPlanScope.EnterSeed(seed);
            try
            {
                Assert.Equal("Iron", RockPlanScope.WantedOre());
                Assert.Equal(20f, RockPlanScope.DepositCount(WorldCount));
                Assert.Equal(8f, RockPlanScope.DepositSize(WorldSize));
            }
            finally { RockPlanScope.LeaveSeed(prior); }

            // Out of scope: vanilla rock keeps the world's settings.
            Assert.Equal(WorldCount, RockPlanScope.DepositCount(WorldCount));
            Assert.Equal(WorldSize, RockPlanScope.DepositSize(WorldSize));
            Assert.Null(RockPlanScope.WantedOre());
        }

        /// <summary>FAC-739: a rock read before its plan was registered is told from one read after.</summary>
        [Fact]
        public void Only_the_same_plan_counts_as_registered()
        {
            int seed = UniqueSeed();
            Assert.False(RockPlanScope.IsRegistered(seed, RockPlan.Of("Cobalt", 20.0, 8.0)));
            RockPlanScope.Register(seed, RockPlan.Of("Cobalt", 20.0, 8.0));
            Assert.True(RockPlanScope.IsRegistered(seed, RockPlan.Of("Cobalt", 20.0, 8.0)));
            Assert.False(RockPlanScope.IsRegistered(seed, RockPlan.Of("Nickel", 20.0, 8.0)));
            Assert.False(RockPlanScope.IsRegistered(seed, RockPlan.Of("Cobalt", null, 8.0)));
        }

        /// <summary>FAC-745: SE sends a rock before the client has its plan. Registering the plan does not repair
        /// that rock, so it still has to count as generated without one.</summary>
        [Fact]
        public void A_rock_generated_before_its_plan_still_needs_its_ore_after_the_plan_is_registered()
        {
            int seed = UniqueSeed();
            RockPlanScope.LeaveSeed(RockPlanScope.EnterSeed(seed));
            RockPlanScope.Register(seed, RockPlan.Of("Ice", null, null));
            Assert.True(RockPlanScope.GeneratedWithoutPlan(seed));

            RockPlanScope.ClearGeneratedWithoutPlan(seed);
            RockPlanScope.LeaveSeed(RockPlanScope.EnterSeed(seed));
            Assert.False(RockPlanScope.GeneratedWithoutPlan(seed));
        }

        [Fact]
        public void A_rock_generated_under_a_plan_needs_nothing()
        {
            int registered = UniqueSeed(), scoped = UniqueSeed();
            RockPlanScope.Register(registered, RockPlan.Of("Ice", null, null));
            RockPlanScope.LeaveSeed(RockPlanScope.EnterSeed(registered));
            Assert.False(RockPlanScope.GeneratedWithoutPlan(registered));

            RockPlanScope.Want(RockPlan.Of("Ice", null, null));
            try { RockPlanScope.LeaveSeed(RockPlanScope.EnterSeed(scoped)); }
            finally { RockPlanScope.Clear(); }
            Assert.False(RockPlanScope.GeneratedWithoutPlan(scoped));
        }

        [Fact]
        public void An_unregistered_seed_keeps_the_world_settings()
        {
            RockPlanScope.SeedState prior = RockPlanScope.EnterSeed(UniqueSeed());
            try
            {
                Assert.Equal(WorldCount, RockPlanScope.DepositCount(WorldCount));
                Assert.Equal(WorldSize, RockPlanScope.DepositSize(WorldSize));
                Assert.Null(RockPlanScope.WantedOre());
            }
            finally { RockPlanScope.LeaveSeed(prior); }
        }

        [Fact]
        public void An_explicit_scope_wins_over_the_seed_registration()
        {
            int seed = UniqueSeed();
            RockPlanScope.Register(seed, RockPlan.Of("Iron", 20.0, 8.0));
            RockPlanScope.Want(RockPlan.Of("Ice", 4.0, null));
            RockPlanScope.SeedState prior = RockPlanScope.EnterSeed(seed);
            try
            {
                Assert.Equal("Ice", RockPlanScope.WantedOre());
                Assert.Equal(4f, RockPlanScope.DepositCount(WorldCount));
                Assert.Equal(WorldSize, RockPlanScope.DepositSize(WorldSize));
            }
            finally
            {
                RockPlanScope.LeaveSeed(prior);
                RockPlanScope.Clear();
            }
        }

        [Fact]
        public void Unset_knobs_inherit_and_a_zero_count_is_kept()
        {
            RockPlan inherit = RockPlan.Of("Iron", null, null);
            Assert.Equal(WorldCount, inherit.CountOr(WorldCount));
            Assert.Equal(WorldSize, inherit.SizeOr(WorldSize));

            // Zero pockets is a barren rock, not "inherit".
            RockPlan barren = RockPlan.Of("Iron", 0.0, 0.0);
            Assert.Equal(0f, barren.CountOr(WorldCount));
            // A denominator SE cannot use is unset, as the explicit builds always treated it.
            Assert.Equal(WorldSize, barren.SizeOr(WorldSize));
        }

        [Fact]
        public void Leaving_a_nested_seed_scope_restores_the_outer_one()
        {
            int outer = UniqueSeed(), inner = UniqueSeed();
            RockPlanScope.Register(outer, RockPlan.Of("Iron", 20.0, null));
            RockPlanScope.Register(inner, RockPlan.Of("Ice", 3.0, null));

            RockPlanScope.SeedState a = RockPlanScope.EnterSeed(outer);
            RockPlanScope.SeedState b = RockPlanScope.EnterSeed(inner);
            Assert.Equal(3f, RockPlanScope.DepositCount(WorldCount));
            RockPlanScope.LeaveSeed(b);
            Assert.Equal(20f, RockPlanScope.DepositCount(WorldCount));
            RockPlanScope.LeaveSeed(a);
            Assert.Equal(WorldCount, RockPlanScope.DepositCount(WorldCount));
        }

        // ---- The IL rewrite, applied to a method shaped like SE's read ---------------------------

        public sealed class FakeSessionSettings
        {
            public float DepositsCountCoefficient = WorldCount;
            public float DepositSizeDenominator = WorldSize;
        }

        public static class FakeGenerator
        {
            /// <summary>Mirrors <c>(int)(MySession.Static.Settings.DepositsCountCoefficient * num)</c>.</summary>
            [MethodImpl(MethodImplOptions.NoInlining)]
            public static int PocketCount(FakeSessionSettings settings, int sizeClass)
            {
                return (int)(settings.DepositsCountCoefficient * sizeClass);
            }
        }

        private static int _sites;

        private static IEnumerable<CodeInstruction> RouteCount(IEnumerable<CodeInstruction> code)
        {
            return RockPlanScope.FilterFieldReads(code,
                AccessTools.Field(typeof(FakeSessionSettings), "DepositsCountCoefficient"),
                AccessTools.Method(typeof(RockPlanScope), "DepositCount"), out _sites);
        }

        [Fact]
        public void The_rewritten_read_takes_the_plan_in_force_and_leaves_the_settings_untouched()
        {
            _harmony.Patch(AccessTools.Method(typeof(FakeGenerator), "PocketCount"),
                transpiler: new HarmonyMethod(AccessTools.Method(typeof(RockPlanScopeTests), "RouteCount")));
            Assert.Equal(1, _sites);

            var settings = new FakeSessionSettings();
            int seed = UniqueSeed();
            RockPlanScope.Register(seed, RockPlan.Of("Iron", 20.0, 8.0));

            Assert.Equal(6, FakeGenerator.PocketCount(settings, 3));

            RockPlanScope.SeedState prior = RockPlanScope.EnterSeed(seed);
            try { Assert.Equal(60, FakeGenerator.PocketCount(settings, 3)); }
            finally { RockPlanScope.LeaveSeed(prior); }

            Assert.Equal(WorldCount, settings.DepositsCountCoefficient);
            Assert.Equal(6, FakeGenerator.PocketCount(settings, 3));
        }
    }
}
