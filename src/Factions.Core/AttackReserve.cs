using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// What an NPC keeps home. The summed DPS of its attacks away — every Raid, Retaliate and Conquer it
    /// has in flight, outbound or homebound, calm or at war, and the one being sent — stays within
    /// <see cref="FactionTuning.NpcAttackStrengthShare"/> of its whole combat strength: the armed hulls
    /// parked across its estate (<see cref="RaidReach.CeilingDps"/>) plus every armed fleet it has in flight.
    /// Asked by <see cref="OffensiveDispatch.Dispatch"/> of every NPC attack, whichever manager sends it; a
    /// player faction is not limited.
    ///
    /// <para>The reserve is a limit on the total, not on one squadron: three answers in flight at a third
    /// each leave nothing for a fourth, and an attack cannot take more than the share however little is
    /// parked when it is sent.</para>
    ///
    /// <para>Provenance: FAC-685 review, 2026-12-17. It replaced a per-answer limit read from what was
    /// parked at that moment, which several answers in flight could each pass.</para>
    /// </summary>
    public static class AttackReserve
    {
        public struct Reading
        {
            /// <summary>Summed DPS of the faction's attacks in flight.</summary>
            public double AwayDps;
            /// <summary>Parked armed hulls plus every armed fleet in flight.</summary>
            public double WholeDps;
            /// <summary>The most a new attack may fly: <c>share × whole − away</c>.</summary>
            public double RoomDps;
        }

        /// <summary>True when <paramref name="kind"/> from <paramref name="st"/> is held to the reserve.</summary>
        public static bool Applies(FactionState st, ActionKind kind, FactionTuning t)
        {
            return st != null && !st.IsPlayerFaction && t != null && t.NpcAttackStrengthShare > 0
                && OffensiveDispatch.IsCombatFleetAction(kind);
        }

        /// <summary>The reserve as it stands, before anything more is drawn.</summary>
        public static Reading Read(FactionState st, WorldModel world, IPrefabCatalogue catalogue, FactionTuning t)
        {
            var r = new Reading();
            if (st == null || world == null || t == null) return r;
            double flying = 0;
            foreach (PendingFleetAction f in st.PendingFleets)
            {
                if (f.Intercepted || f.WeaponBands == null || !IsArmed(f.Kind)) continue;
                double dps = ShipPool.TotalDps(f.WeaponBands);
                flying += dps;
                if (OffensiveDispatch.IsCombatFleetAction(f.Kind)) r.AwayDps += dps;
            }
            r.WholeDps = RaidReach.CeilingDps(world.Graph.OwnedBy(st.Tag), catalogue ?? world.PrefabCatalogue, t) + flying;
            r.RoomDps = t.NpcAttackStrengthShare * r.WholeDps - r.AwayDps;
            return r;
        }

        private static bool IsArmed(ActionKind kind)
        {
            return OffensiveDispatch.IsCombatFleetAction(kind) || kind == ActionKind.Guard || kind == ActionKind.Patrol;
        }
    }
}
