using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// FAC-711: the navmesh unload guard holds a manager only while its heartbeat is expiring and its
    /// tile is still building. Anything else leaves vanilla's behaviour as it was.
    /// </summary>
    public class NavmeshUnloadRuleTests
    {
        private const int Limit = NavmeshUnloadRule.HeartbeatTicks;

        [Fact]
        public void An_expiring_manager_with_a_tile_building_is_held()
        {
            Assert.Equal(NavmeshUnloadRule.Verdict.Hold, NavmeshUnloadRule.Decide(true, Limit - 1, false));
        }

        [Fact]
        public void A_held_manager_stays_held_at_the_tick_it_was_held()
        {
            // The hold skips vanilla's increment, so the next tick reads the same idle count.
            Assert.Equal(NavmeshUnloadRule.Verdict.Hold, NavmeshUnloadRule.Decide(true, Limit - 1, false));
            Assert.Equal(NavmeshUnloadRule.Verdict.Unload, NavmeshUnloadRule.Decide(true, Limit - 1, true));
        }

        [Fact]
        public void An_expiring_manager_with_its_tile_done_unloads()
        {
            Assert.Equal(NavmeshUnloadRule.Verdict.Unload, NavmeshUnloadRule.Decide(true, Limit - 1, true));
        }

        [Fact]
        public void The_boundary_is_vanillas_post_increment_comparison()
        {
            // Vanilla: ticks++; alive = ticks < 5000. Idle 4998 becomes 4999 and survives.
            Assert.Equal(NavmeshUnloadRule.Verdict.Run, NavmeshUnloadRule.Decide(true, Limit - 2, false));
            Assert.Equal(NavmeshUnloadRule.Verdict.Hold, NavmeshUnloadRule.Decide(true, Limit - 1, false));
        }

        [Fact]
        public void A_manager_that_is_not_expiring_runs_vanilla_whatever_its_tile()
        {
            Assert.Equal(NavmeshUnloadRule.Verdict.Run, NavmeshUnloadRule.Decide(true, 0, false));
            Assert.Equal(NavmeshUnloadRule.Verdict.Run, NavmeshUnloadRule.Decide(true, 0, true));
        }

        [Fact]
        public void A_dead_manager_is_left_to_vanilla()
        {
            Assert.Equal(NavmeshUnloadRule.Verdict.Run, NavmeshUnloadRule.Decide(false, Limit - 1, false));
        }

        [Fact]
        public void A_path_request_during_a_hold_returns_the_manager_to_vanilla()
        {
            // Heartbeat() zeroes the idle count; the guard then sees a manager that is not expiring.
            Assert.Equal(NavmeshUnloadRule.Verdict.Run, NavmeshUnloadRule.Decide(true, 0, false));
        }
    }
}
