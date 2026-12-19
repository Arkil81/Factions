using Factions;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The fleet-hull turret rule (FAC-675): enemies only, every other targeting bit as the
    /// prefab set it. The bit values are SE's <c>MyTurretTargetFlags</c>.</summary>
    public class NpcTurretTargetRuleTests
    {
        private const ushort Players = 0x1, SmallShips = 0x2, LargeShips = 0x4, Stations = 0x8,
                             Asteroids = 0x10, Missiles = 0x20, NotNeutrals = 0x80,
                             TargetFriends = 0x100, NotEnemies = 0x200;

        private static ushort Apply(ushort flags)
        {
            return NpcTurretTargetRule.HostileOnly(flags, NotNeutrals, TargetFriends);
        }

        [Fact]
        public void A_turret_that_targets_neutrals_stops()
        {
            // DS_Sentinel's gatling turret: characters, grids and stations, neutrals included.
            ushort sentinel = Players | SmallShips | LargeShips | Stations | Asteroids;
            Assert.Equal((ushort)(sentinel | NotNeutrals), Apply(sentinel));
        }

        [Fact]
        public void A_turret_that_targets_friends_stops()
        {
            ushort flags = Players | LargeShips | NotNeutrals | TargetFriends;
            Assert.Equal((ushort)(Players | LargeShips | NotNeutrals), Apply(flags));
        }

        [Fact]
        public void A_hostile_only_turret_is_unchanged()
        {
            ushort flags = Players | SmallShips | LargeShips | Missiles | NotNeutrals;
            Assert.Equal(flags, Apply(flags));
        }

        [Fact]
        public void A_turret_the_prefab_kept_off_enemies_stays_off_them()
        {
            ushort flags = Asteroids | Missiles | NotEnemies;
            Assert.Equal((ushort)(flags | NotNeutrals), Apply(flags));
        }

        [Fact]
        public void Every_flag_combination_keeps_its_other_bits()
        {
            for (int i = 0; i <= ushort.MaxValue; i++)
            {
                ushort flags = (ushort)i;
                ushort result = Apply(flags);
                Assert.Equal(NotNeutrals, (ushort)(result & NotNeutrals));
                Assert.Equal(0, result & TargetFriends);
                ushort others = unchecked((ushort)~(NotNeutrals | TargetFriends));
                Assert.Equal(flags & others, result & others);
                Assert.Equal(result, Apply(result));
            }
        }

        [Fact]
        public void The_builder_form_clears_both_and_reports_a_change()
        {
            bool neutrals = true, friends = false;
            Assert.True(NpcTurretTargetRule.HostileOnly(ref neutrals, ref friends));
            Assert.False(neutrals);
            Assert.False(friends);

            neutrals = false; friends = true;
            Assert.True(NpcTurretTargetRule.HostileOnly(ref neutrals, ref friends));
            Assert.False(friends);
        }

        // The combat block's search component (FAC-687): SE's MyGridTargetingRelationFiltering.
        private const byte LockEnemy = 2, LockNeutral = 4, LockFriend = 8;

        [Fact]
        public void A_combat_block_that_locks_neutrals_locks_enemies_only()
        {
            // DS_Sentinel's Offensive combat block: TargetingLockOptions=6, "Enemies and Neutrals".
            Assert.Equal(LockEnemy, NpcTurretTargetRule.HostileOnlyLock(LockEnemy | LockNeutral));
        }

        [Fact]
        public void A_combat_block_that_locks_every_relation_keeps_enemies()
        {
            Assert.Equal(LockEnemy, NpcTurretTargetRule.HostileOnlyLock(LockEnemy | LockNeutral | LockFriend));
        }

        [Fact]
        public void A_hostile_only_combat_block_is_unchanged()
        {
            Assert.Equal(LockEnemy, NpcTurretTargetRule.HostileOnlyLock(LockEnemy));
        }

        [Fact]
        public void A_combat_block_kept_off_enemies_stays_off_them()
        {
            Assert.Equal((byte)0, NpcTurretTargetRule.HostileOnlyLock(LockNeutral));
            Assert.Equal((byte)0, NpcTurretTargetRule.HostileOnlyLock(0));
        }

        [Fact]
        public void Every_lock_value_loses_neutrals_and_friends_and_keeps_its_other_bits()
        {
            for (int i = 0; i <= byte.MaxValue; i++)
            {
                byte lockOptions = (byte)i;
                byte result = NpcTurretTargetRule.HostileOnlyLock(lockOptions);
                Assert.Equal(0, result & LockNeutral);
                Assert.Equal(0, result & LockFriend);
                byte others = unchecked((byte)~(LockNeutral | LockFriend));
                Assert.Equal(lockOptions & others, result & others);
                Assert.Equal(result, NpcTurretTargetRule.HostileOnlyLock(result));
            }
        }

        [Fact]
        public void The_lock_bits_are_ses()
        {
            // VRage.Game.ModAPI.Ingame.MyGridTargetingRelationFiltering, SE 1.211.017.
            Assert.Equal(2, NpcTurretTargetRule.LockEnemy);
            Assert.Equal(4, NpcTurretTargetRule.LockNeutral);
            Assert.Equal(8, NpcTurretTargetRule.LockFriend);
        }

        [Fact]
        public void The_builder_form_reports_no_change_when_already_hostile_only()
        {
            bool neutrals = false, friends = false;
            Assert.False(NpcTurretTargetRule.HostileOnly(ref neutrals, ref friends));
        }
    }
}
