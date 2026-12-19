using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Whether a fleet attack may be sent at a node right now, beyond the war gates
    /// (<see cref="TerrorCampaigns.IsRaidable"/>, <see cref="OffensiveCampaigns.IsCampaignTarget"/>).
    /// Operator, 2026-11-30 (FAC-564), after a player node was raided 53 times in its first day:
    /// a fledgling node gets breathing room to muster.
    ///
    /// <list type="bullet">
    /// <item><b>Grace</b> — a node owned for less than <see cref="FactionTuning.NodeRaidGraceMinutes"/>
    /// is not attacked by anyone, whoever owns it, except a node a player took from an NPC, which is open
    /// to that NPC and its pact partners (<see cref="GraceHolds"/>).</item>
    /// <item><b>Station limit</b> — a Conquer at a player faction's node is refused once
    /// <see cref="StationTakeLimit"/>'s allowance is spent: <c>capture_limit</c>.</item>
    /// <item><b>Owner gap</b> — once a Raid or Conquer has landed on any node of a <i>player</i>
    /// faction, or had a dwell taken by that node's station shield, no Raid or Conquer goes at any
    /// of its nodes for
    /// <see cref="FactionTuning.NodeRaidOwnerGapMinutes"/>, and none while another is already in
    /// flight at it. Retaliation is exempt.</item>
    /// <item><b>Active war</b> — while that player faction has raided the attacker or its pact partners inside
    /// <see cref="FactionTuning.ActiveWarWindowMinutes"/>, the owner gap and the one-in-flight rule give
    /// way to <see cref="WarLedger"/>'s allowance: <c>war_allowance</c> once it is spent.</item>
    /// </list>
    ///
    /// <para>Abandoned ground (<see cref="NeutralFaction.Tag"/>) has no owner to protect and is never
    /// held.</para>
    /// </summary>
    public static class NodeRaidGuard
    {
        /// <summary>True while <paramref name="n"/> is inside its post-acquisition grace.</summary>
        public static bool InGrace(SpatialNode n, DateTime nowUtc, FactionTuning t)
        {
            if (n == null || t == null || t.NodeRaidGraceMinutes <= 0) return false;
            if (n.OwnerFactionTag == null || n.OwnerFactionTag == NeutralFaction.Tag) return false;
            if (n.OwnedSinceUtc == default(DateTime)) return false;
            return (nowUtc - n.OwnedSinceUtc).TotalMinutes < t.NodeRaidGraceMinutes;
        }

        /// <summary>True when <paramref name="n"/>'s grace holds <paramref name="attacker"/> off: it is in
        /// grace and is not a retake. A node a player faction took from an NPC by force
        /// (<see cref="SpatialNode.RetakeBy"/>) is open, inside its grace, to that NPC and its pact partners;
        /// everyone else, and every node founded or claimed, keeps the full grace (operator, 2026-12-16,
        /// FAC-685).</summary>
        public static bool GraceHolds(FactionState attacker, SpatialNode n, DateTime nowUtc, FactionTuning t)
        {
            return InGrace(n, nowUtc, t) && !IsRetake(attacker, n);
        }

        /// <summary>True when <paramref name="attacker"/> is the NPC <paramref name="n"/> was taken from, or
        /// one of its pact partners.</summary>
        public static bool IsRetake(FactionState attacker, SpatialNode n)
        {
            if (attacker == null || n == null || attacker.IsPlayerFaction || string.IsNullOrEmpty(n.RetakeBy)) return false;
            return attacker.Tag == n.RetakeBy || attacker.PactWith.Contains(n.RetakeBy);
        }

        /// <summary>When <paramref name="n"/>'s grace ends; default when it carries none.</summary>
        public static DateTime GraceEndsUtc(SpatialNode n, FactionTuning t)
        {
            if (n == null || t == null || n.OwnedSinceUtc == default(DateTime)) return default(DateTime);
            return n.OwnedSinceUtc.AddMinutes(t.NodeRaidGraceMinutes);
        }

        /// <summary>Why <paramref name="attacker"/> may not send <paramref name="kind"/> at
        /// <paramref name="n"/> now — <c>grace</c>, <c>owner_gap</c>, <c>owner_in_flight</c>, <c>war_allowance</c> or <c>capture_limit</c> — or null
        /// when it may. <paramref name="states"/> is every faction, read for the owner's state and for
        /// attacks already in flight.</summary>
        public static string Refusal(FactionState attacker, SpatialNode n, ActionKind kind,
                                     IList<FactionState> states, DateTime nowUtc, FactionTuning t)
        {
            if (n == null || t == null) return null;
            if (GraceHolds(attacker, n, nowUtc, t)) return "grace";
            if (kind == ActionKind.Retaliate) return null;
            FactionState owner = Find(states, n.OwnerFactionTag);
            if (owner == null || !owner.IsPlayerFaction) return null;
            // The station limit (StationTakeLimit): a Conquer is not sent once the takes in the window and
            // the NPC Conquers already flying at this player reach what the player took from NPCs.
            if (kind == ActionKind.Conquer && attacker != null && !attacker.IsPlayerFaction
                && !StationTakeLimit.MayTake(null, states, attacker, owner,
                                             StationTakeLimit.ConquersInFlight(owner.Tag, states), nowUtc, t))
                return "capture_limit";
            // Active war (FAC-685): a player raiding this faction or its pact partners is answered at its own
            // rate, shared between them, instead of the owner gap's calm pace.
            if (attacker != null && !attacker.IsPlayerFaction
                && (kind == ActionKind.Raid || kind == ActionKind.Conquer))
            {
                WarStanding war = WarLedger.Standing(attacker, owner.Tag, states, nowUtc, t);
                if (war.AtWar) return war.Room > 0 ? null : "war_allowance";
            }
            if (t.NodeRaidOwnerGapMinutes <= 0) return null;
            if (owner.LastNodeAttackLandedUtc != default(DateTime)
                && (nowUtc - owner.LastNodeAttackLandedUtc).TotalMinutes < t.NodeRaidOwnerGapMinutes)
                return "owner_gap";
            if (AttackInFlightAt(owner.Tag, states)) return "owner_in_flight";
            return null;
        }

        /// <summary>When the owner gap on <paramref name="owner"/> ends; default when none runs.</summary>
        public static DateTime OwnerGapEndsUtc(FactionState owner, FactionTuning t)
        {
            if (owner == null || t == null || owner.LastNodeAttackLandedUtc == default(DateTime)) return default(DateTime);
            return owner.LastNodeAttackLandedUtc.AddMinutes(t.NodeRaidOwnerGapMinutes);
        }

        /// <summary>Records a landed or shield-held Raid or Conquer on a node <paramref name="victim"/>
        /// held. Only a player faction carries the stamp; retaliation does not set it.</summary>
        public static void RecordLanded(FactionState victim, ActionKind kind, DateTime nowUtc)
        {
            if (victim == null || !victim.IsPlayerFaction) return;
            if (kind != ActionKind.Raid && kind != ActionKind.Conquer) return;
            victim.LastNodeAttackLandedUtc = nowUtc;
        }

        /// <summary>True when any faction has an unresolved Raid or Conquer flying at
        /// <paramref name="ownerTag"/>.</summary>
        private static bool AttackInFlightAt(string ownerTag, IList<FactionState> states)
        {
            if (states == null || ownerTag == null) return false;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState s = states[si];
                if (s == null || s.Tag == ownerTag) continue;
                for (int fi = 0; fi < s.PendingFleets.Count; fi++)
                {
                    PendingFleetAction f = s.PendingFleets[fi];
                    if (f.Resolved || f.Intercepted) continue;
                    if (f.Kind != ActionKind.Raid && f.Kind != ActionKind.Conquer) continue;
                    if (f.TargetSiteId != null) continue;   // a site raid is FAC-562's, not this gap's
                    if (string.Equals(f.TargetTag, ownerTag, StringComparison.Ordinal)) return true;
                }
            }
            return false;
        }

        private static FactionState Find(IList<FactionState> states, string tag)
        {
            if (states == null || tag == null) return null;
            for (int i = 0; i < states.Count; i++)
                if (states[i] != null && states[i].Tag == tag) return states[i];
            return null;
        }
    }
}
