using System;

namespace Factions.Core
{
    /// <summary>
    /// What a materialised squadron does when another faction's grid shoots it outside a hold fight
    /// (<see cref="TacticalRead.FightsAtHold"/>). Its escorts leave formation and fight beside the
    /// lead. A lead of a combat kind turns and fights; any other lead keeps its course and fires its
    /// fixed guns only at what is already in line with them. It ends once the squadron has gone
    /// <see cref="IncomingFire.RecentWindow"/> without a hit. See docs/fleet-tactics.md,
    /// "Self-defence".
    /// </summary>
    public static class SelfDefence
    {
        /// <summary>How long a lead whose defence lost its target keeps to its leg before it may turn
        /// again, so a target skirting the leash does not swap it between fight and autopilot.</summary>
        public const double TurnCooldownSeconds = 20.0;

        /// <summary>The kinds sent out to fight or to stand guard. Every other kind carries something
        /// and does not turn to meet an attacker.</summary>
        public static bool IsFightingKind(ActionKind kind)
        {
            switch (kind)
            {
                case ActionKind.Raid:
                case ActionKind.Retaliate:
                case ActionKind.Conquer:
                case ActionKind.Guard:
                case ActionKind.Patrol:
                case ActionKind.Reinforce:
                case ActionKind.Campaign:
                case ActionKind.Muster:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Whether <paramref name="fleet"/> answers fire at all here. Not while it fights at
        /// its hold, which covers it already; not while a player hunter holds its fire; and not once
        /// it has broken off a fight (<see cref="PendingFleetAction.RetreatReason"/>), when it only
        /// wants to get away.</summary>
        public static bool Applies(PendingFleetAction fleet, DateTime utcNow, FactionTuning tuning)
        {
            if (fleet.RetreatReason != null) return false;
            if (PlayerHunts.IsPlayerHunt(fleet) && (PlayerHunts.HoldsFire(fleet) || fleet.HoldsStation(utcNow, tuning))) return false;
            return !TacticalRead.FightsAtHold(fleet, utcNow, tuning);
        }
    }
}
