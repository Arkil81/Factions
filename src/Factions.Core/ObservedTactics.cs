using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The stance one faction expects another to fight with, from what it has seen: its own fight records against
    /// that faction (<see cref="FactionState.Fights"/>, each carrying both sides' arms and break-offs) and those of its
    /// active NPC pact partners (<see cref="WarLedger.AreAllies"/>), the most recent first. Nothing seen gives
    /// <see cref="Neutral"/>: the other side's learned memory (<see cref="FactionState.TacticMemory"/>) and its
    /// personality are its own and are not read.
    ///
    /// <para>Used where a commit gate predicts a duel (<c>FleetManager.Matchup</c>). The duel itself resolves each
    /// side's real pick (<c>FleetResolution</c>), so a wrong prediction costs hulls rather than changing the fight.</para>
    ///
    /// <para>Provenance: FAC-696.</para>
    /// </summary>
    public static class ObservedTactics
    {
        /// <summary>The stance a side nobody has seen fight is predicted with: standoff, mid break-off.</summary>
        public static DuelStance Neutral(double mobility)
        {
            return new DuelStance { Arm = TacticArm.Standoff, BreakOff = BreakOffLevel.Mid, Mobility = mobility };
        }

        /// <summary>The stance <paramref name="observer"/> expects <paramref name="opponentTag"/> to fight with
        /// (see the class summary); <paramref name="seen"/> is false when it is <see cref="Neutral"/>.</summary>
        public static DuelStance Predict(FactionState observer, IList<FactionState> states, string opponentTag,
            double mobility, out bool seen)
        {
            seen = false;
            DuelStance best = Neutral(mobility);
            if (observer == null || string.IsNullOrEmpty(opponentTag) || opponentTag == observer.Tag) return best;
            DateTime bestUtc = DateTime.MinValue;
            Scan(observer, opponentTag, mobility, ref best, ref bestUtc, ref seen);
            if (states != null && !observer.IsPlayerFaction)
                for (int i = 0; i < states.Count; i++)
                {
                    FactionState ally = states[i];
                    if (ally == null || ally == observer || ally.IsPlayerFaction || ally.Tag == opponentTag) continue;
                    if (!WarLedger.AreAllies(observer, ally)) continue;
                    Scan(ally, opponentTag, mobility, ref best, ref bestUtc, ref seen);
                }
            return best;
        }

        private static void Scan(FactionState s, string opponentTag, double mobility, ref DuelStance best,
            ref DateTime bestUtc, ref bool seen)
        {
            if (s.Fights == null) return;
            for (int i = s.Fights.Count - 1; i >= 0; i--)
            {
                FightRecord f = s.Fights[i];
                if (f.Tactic == null || f.OpponentTag != opponentTag) continue;
                if (seen && f.Utc <= bestUtc) continue;
                // On our copy the opponent is the other side of the fight.
                best = f.Attacking
                    ? new DuelStance { Arm = f.Tactic.DefenderArm, BreakOff = f.Tactic.DefenderBreakOff, Mobility = mobility }
                    : new DuelStance { Arm = f.Tactic.AttackerArm, BreakOff = f.Tactic.AttackerBreakOff, Mobility = mobility };
                bestUtc = f.Utc;
                seen = true;
            }
        }
    }
}
