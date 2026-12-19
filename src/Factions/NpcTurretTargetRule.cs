namespace Factions
{
    /// <summary>
    /// Which players a Factions fleet hull's turrets may fire on: its faction's enemies, never a neutral
    /// or a friend (FAC-675). A vanilla prefab can ship turrets set to target neutrals (DS_Sentinel's
    /// gatling turret, and 80 other files under Content/Data/Prefabs), and a fresh player is Neutral with
    /// every NPC faction, so such a hull would shoot every player who passes it. SE-free so the rule
    /// can be tested; <see cref="NpcTurretTargeting"/> applies it to SE's blocks and object builders.
    ///
    /// <para>The same rule covers the AI Offensive and Defensive combat blocks (FAC-687). Their target
    /// filter is the <c>SearchEnemyComponent</c>'s <c>TargetingLockOptions</c>, a byte of SE's
    /// <c>MyGridTargetingRelationFiltering</c> (Enemy=2, Neutral=4, Friend=8); a prefab block set to 6,
    /// "Enemies and Neutrals", steers the hull at the nearest neutral player and fires the fixed guns it
    /// is wired to. DS_Sentinel's Offensive block ships at 6.</para>
    /// </summary>
    internal static class NpcTurretTargetRule
    {
        /// <summary><paramref name="flags"/> with neutrals and friends excluded and every other bit kept.
        /// <paramref name="notNeutrals"/> and <paramref name="targetFriends"/> are SE's
        /// <c>MyTurretTargetFlags</c> bits, passed in so this file needs no SE reference.</summary>
        internal static ushort HostileOnly(ushort flags, ushort notNeutrals, ushort targetFriends)
        {
            return (ushort)((flags | notNeutrals) & ~targetFriends);
        }

        /// <summary>The object-builder form of <see cref="HostileOnly(ushort, ushort, ushort)"/>: both
        /// booleans cleared. True when either was set.</summary>
        internal static bool HostileOnly(ref bool targetNeutrals, ref bool targetFriends)
        {
            bool changed = targetNeutrals || targetFriends;
            targetNeutrals = false;
            targetFriends = false;
            return changed;
        }

        /// <summary>SE's <c>MyGridTargetingRelationFiltering</c> bits, as the combat block's search
        /// component stores them.</summary>
        internal const byte LockEnemy = 2, LockNeutral = 4, LockFriend = 8;

        /// <summary><paramref name="lockOptions"/> with the neutral and friend bits cleared and every other
        /// bit kept, as <see cref="HostileOnly(ushort, ushort, ushort)"/> does for a turret: 6 becomes 2,
        /// and a block the prefab kept off enemies stays off them.</summary>
        internal static byte HostileOnlyLock(byte lockOptions)
        {
            return (byte)(lockOptions & ~(LockNeutral | LockFriend));
        }
    }
}
