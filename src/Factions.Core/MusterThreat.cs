using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The strongest player force an NPC knows of, for <see cref="FleetPlanner.MusterForWar"/>: what it
    /// musters against. Read from what the faction legitimately holds, per player faction, the largest of:
    /// <list type="bullet">
    /// <item><c>war</c> — the strongest raid the player sent at it or a pact partner inside the active-war
    /// window (<see cref="WarStanding.ThreatDps"/>);</item>
    /// <item><c>fight</c> — its own fights against the player inside
    /// <see cref="FactionTuning.DefenceMemoryWindow"/>: the attacker's DPS when it defended, the defence it
    /// met when it attacked;</item>
    /// <item><c>sighting</c> — the strongest fleet of the player its own sensors graded at Armament, or it
    /// fought, inside <see cref="FactionIntelEstimate.FleetWindow"/> (<see cref="NpcFleetSightings"/>);
    /// <c>ally_sighting</c> when the strongest is a pact partner's own (<see cref="NpcFleetSightings.TryGetShared"/>,
    /// FAC-695).</item>
    /// </list>
    /// A sensed <see cref="PlayerForce"/> carries an owner, not a faction, and already sizes the Guard
    /// instances (<see cref="FleetPlanner.DeriveRosters"/>), so it is counted through them. What defends a
    /// player's stations is not a fleet that can come at it, so a scan of them is not a source.
    /// <para>Provenance: FAC-686.</para>
    /// </summary>
    public static class MusterThreat
    {
        public struct Reading
        {
            public double Dps;
            public string PlayerTag;
            public string Source;
            /// <summary>Whose sighting it is, for <c>sighting</c> and <c>ally_sighting</c>; null otherwise.</summary>
            public string SeenBy;
        }

        public static Reading Strongest(FactionState st, IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            var best = new Reading();
            if (st == null || st.IsPlayerFaction || states == null || world == null || t == null) return best;
            DateTime now = world.UtcNow;
            DateTime fightsSince = now - t.DefenceMemoryWindow;
            for (int i = 0; i < states.Count; i++)
            {
                FactionState p = states[i];
                if (p == null || !p.IsPlayerFaction || p.Tag == null) continue;
                WarStanding w = WarLedger.Standing(st, p.Tag, states, now, t);
                if (w.AtWar) Consider(ref best, w.ThreatDps, p.Tag, "war");
                foreach (FightRecord f in st.Fights)
                {
                    if (f.Utc < fightsSince || !string.Equals(f.OpponentTag, p.Tag, StringComparison.Ordinal)) continue;
                    Consider(ref best, f.Attacking ? f.DefenderDps : f.AttackerDps, p.Tag, "fight");
                }
                FleetSighting seen;
                string seenBy;
                if (NpcFleetSightings.TryGetShared(st, states, p.Tag, now, FactionIntelEstimate.FleetWindow(t), out seen, out seenBy))
                    Consider(ref best, seen.Dps, p.Tag, seenBy == st.Tag ? "sighting" : "ally_sighting", seenBy);
            }
            return best;
        }

        private static void Consider(ref Reading best, double dps, string tag, string source, string seenBy = null)
        {
            if (dps > best.Dps) { best.Dps = dps; best.PlayerTag = tag; best.Source = source; best.SeenBy = seenBy; }
        }
    }
}
