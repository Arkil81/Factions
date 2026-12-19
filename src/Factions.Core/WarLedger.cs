using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>One raid in a faction's war ledger (<see cref="FactionState.WarRaids"/>): a Raid or
    /// Conquer a player faction landed or had repelled on this faction's ground
    /// (<see cref="Incoming"/>), or one this faction sent at a player faction.</summary>
    public struct WarRaid
    {
        public DateTime Utc;
        public string OpponentTag;
        public string FleetId;
        public bool Incoming;
        /// <summary>The raid's summed DPS: for an incoming raid, the strength a symmetric answer may
        /// match.</summary>
        public long Dps;
        /// <summary>For an outgoing raid, the NPC whose war it answers when that is not the sender: the
        /// answer counts against that NPC's allowance, whoever sent it. Null reads as the sender's own,
        /// which is also what a calm raid and a ledger written before the field are.</summary>
        public string ForVictim;
    }

    /// <summary>Where an NPC stands in a war a player faction is waging on it or on one of its pact
    /// partners. The numbers are those of one raided NPC's war, <see cref="Victim"/>: the one, of the NPC
    /// and its partners, with the most answers left.</summary>
    public struct WarStanding
    {
        /// <summary>The raided NPC whose war an answer from this faction counts against.</summary>
        public string Victim;
        /// <summary>Distinct raids the player sent at <see cref="Victim"/> inside the window.</summary>
        public int Received;
        /// <summary>Raids and conquests any NPC sent back at the player for <see cref="Victim"/> inside the
        /// window.</summary>
        public int Sent;
        /// <summary><c>max(ActiveWarMinResponses, Received)</c> while at war; 0 in calm.</summary>
        public int Allowance;
        /// <summary>Answers left in <see cref="Victim"/>'s allowance.</summary>
        public int Room;
        /// <summary>The strongest of the player's raids on <see cref="Victim"/> inside the window: the most
        /// an answer to them may fly.</summary>
        public long AttackerDps;
        /// <summary>The strongest of the player's raids on this faction or any pact partner inside the
        /// window: the force it musters against.</summary>
        public long ThreatDps;
        public bool AtWar { get { return Received > 0; } }
    }

    /// <summary>
    /// The active-war rule (FAC-685; operator, 2026-12-16: <i>"if a player faction is actively raiding
    /// an NPC, the NPC response should be symmetric and not capped to 2 per day. 2 per day is the calm
    /// period floor but not the max when waging active war."</i>).
    ///
    /// <para>Calm: <see cref="NodeRaidGuard"/>'s owner gap (<see cref="FactionTuning.NodeRaidOwnerGapMinutes"/>,
    /// 12 h) holds every NPC to about two attacks a day on one player faction. Active war: while the
    /// player has raided an NPC — or one of its formal pact partners (<see cref="FactionState.PactWith"/>)
    /// — inside <see cref="FactionTuning.ActiveWarWindowMinutes"/>, that NPC may send
    /// <c>max(ActiveWarMinResponses, raids received)</c> Raids or Conquers at the player in the same
    /// rolling window, bypassing the owner gap and the one-in-flight rule. The allowance <b>belongs to the
    /// raided NPC's war</b>: every answer is recorded against the raid it answers (<see cref="WarRaid.ForVictim"/>)
    /// and counts against that NPC's allowance whoever sent it, so the answers to one NPC's raids total
    /// <c>max(ActiveWarMinResponses, raids it received)</c> however many partners it has, and two partners of
    /// it that hold no pact with each other do not each answer in full. The allowance falls back by itself as
    /// the player's raids age out. An NPC that is neither raided nor a partner of one that was keeps the calm
    /// rule.</para>
    ///
    /// <para>A raid counts once, by fleet id, when it reaches its target, landed or repelled: a siege
    /// that fights several rounds is one raid, and one intercepted on the way is none.</para>
    ///
    /// <para><b>Striking back is not a standing.</b> While the allowance has answers left, the player is a
    /// permitted target for the raided NPC and every partner whatever their standing toward it
    /// (<see cref="MayAnswer"/>): the hostility gates of nomination (<c>FactionBrain.AddRaids</c>,
    /// <c>AddConquers</c>) and of <see cref="TerrorCampaigns.IsRaidable"/>, and an open peace offer, give
    /// way. A pact or truce between the partner and the player still forbids it. The stored standing is
    /// not changed, so trade between them is not barred by the answer itself.</para>
    ///
    /// <para>Provenance: FAC-685. Pacts replaced a link between the two fleet-hunting personalities
    /// (SPRT, FCTM), whose relations to each other are hostile.</para>
    /// </summary>
    public static class WarLedger
    {
        /// <summary>Most entries one faction keeps; the oldest go first. A window's worth at the live
        /// raid rate is under a hundred.</summary>
        public const int Cap = 512;

        /// <summary>Records a player faction's raid that reached <paramref name="victim"/>'s ground.
        /// Once per fleet: a later round of the same siege is not a new raid.</summary>
        public static bool RecordIncoming(FactionState victim, FactionState attacker, PendingFleetAction fleet,
                                          DateTime nowUtc, FactionTuning t)
        {
            if (victim == null || attacker == null || victim.IsPlayerFaction || !attacker.IsPlayerFaction) return false;
            if (fleet.Kind != ActionKind.Raid && fleet.Kind != ActionKind.Conquer) return false;
            return Add(victim, attacker.Tag, fleet.FleetId, true, (long)ShipPool.TotalDps(fleet.WeaponBands), nowUtc, t);
        }

        /// <summary>Records a Raid or Conquer <paramref name="st"/> sent at <paramref name="targetTag"/>. With
        /// <paramref name="states"/>, an answer is recorded against the war it answers
        /// (<see cref="WarStanding.Victim"/>); without, against the sender's own.</summary>
        public static bool RecordOutgoing(FactionState st, PendingFleetAction fleet, DateTime nowUtc, FactionTuning t,
                                          IList<FactionState> states = null)
        {
            if (st == null || st.IsPlayerFaction || fleet.TargetTag == null) return false;
            if (fleet.Kind != ActionKind.Raid && fleet.Kind != ActionKind.Conquer) return false;
            string forVictim = null;
            if (states != null)
            {
                WarStanding w = Standing(st, fleet.TargetTag, states, nowUtc, t);
                if (w.AtWar && w.Room > 0 && w.Victim != st.Tag) forVictim = w.Victim;
            }
            return Add(st, fleet.TargetTag, fleet.FleetId, false, (long)ShipPool.TotalDps(fleet.WeaponBands), nowUtc, t,
                       forVictim);
        }

        private static bool Add(FactionState s, string opponent, string fleetId, bool incoming, long dps,
                                DateTime nowUtc, FactionTuning t, string forVictim = null)
        {
            if (string.IsNullOrEmpty(opponent)) return false;
            Prune(s, nowUtc, t);
            if (fleetId != null)
                for (int i = 0; i < s.WarRaids.Count; i++)
                {
                    WarRaid w = s.WarRaids[i];
                    if (w.Incoming == incoming && w.FleetId == fleetId
                        && string.Equals(w.OpponentTag, opponent, StringComparison.Ordinal)) return false;
                }
            s.WarRaids.Add(new WarRaid { Utc = nowUtc, OpponentTag = opponent, FleetId = fleetId, Incoming = incoming, Dps = dps,
                                         ForVictim = forVictim });
            if (s.WarRaids.Count > Cap) s.WarRaids.RemoveRange(0, s.WarRaids.Count - Cap);
            s.WarLedgerRevision++;
            return true;
        }

        /// <summary>Drops entries older than the window.</summary>
        public static void Prune(FactionState s, DateTime nowUtc, FactionTuning t)
        {
            if (s == null || t == null) return;
            DateTime since = nowUtc.AddMinutes(-t.ActiveWarWindowMinutes);
            if (s.WarRaids.Count > 0 && s.WarRaids.RemoveAll(w => w.Utc < since) > 0) s.WarLedgerRevision++;
        }

        /// <summary>True when <paramref name="a"/> and <paramref name="b"/> share the war: the same
        /// faction, or two NPCs in a formal pact (either side's <see cref="FactionState.PactWith"/>).</summary>
        public static bool AreAllies(FactionState a, FactionState b)
        {
            if (a == null || b == null) return false;
            if (a.Tag == b.Tag) return true;
            if (a.IsPlayerFaction || b.IsPlayerFaction) return false;
            return a.PactWith.Contains(b.Tag) || b.PactWith.Contains(a.Tag);
        }

        /// <summary><paramref name="npc"/>'s standing against <paramref name="playerTag"/>: of the wars the player
        /// is waging on it and on each of its pact partners, the one with the most answers left
        /// (<see cref="WarStanding.Victim"/>). Calm (<see cref="WarStanding.AtWar"/> false) when the window is off
        /// or the player raided none of them inside it.</summary>
        public static WarStanding Standing(FactionState npc, string playerTag, IList<FactionState> states,
                                           DateTime nowUtc, FactionTuning t)
        {
            var r = new WarStanding();
            if (npc == null || playerTag == null || t == null || t.ActiveWarWindowMinutes <= 0) return r;
            DateTime since = nowUtc.AddMinutes(-t.ActiveWarWindowMinutes);
            int n = states != null ? states.Count : 0;
            bool chosen = false;
            for (int si = -1; si < n; si++)
            {
                FactionState v = si < 0 ? npc : states[si];
                if (v == null || v.IsPlayerFaction || (si >= 0 && v.Tag == npc.Tag) || !AreAllies(npc, v)) continue;
                int received = 0;
                long strongest = 0;
                for (int i = 0; i < v.WarRaids.Count; i++)
                {
                    WarRaid w = v.WarRaids[i];
                    if (!w.Incoming || w.Utc < since || !string.Equals(w.OpponentTag, playerTag, StringComparison.Ordinal)) continue;
                    received++;
                    if (w.Dps > strongest) strongest = w.Dps;
                }
                if (received == 0) continue;
                if (strongest > r.ThreatDps) r.ThreatDps = strongest;
                int sent = SentFor(v.Tag, playerTag, npc, states, since);
                int allowance = Math.Max(t.ActiveWarMinResponses, received);
                int room = Math.Max(0, allowance - sent);
                if (chosen && room <= r.Room) continue;
                chosen = true;
                r.Victim = v.Tag; r.Received = received; r.Sent = sent; r.Allowance = allowance; r.Room = room;
                r.AttackerDps = strongest;
            }
            return r;
        }

        /// <summary>Answers any NPC sent at <paramref name="playerTag"/> since <paramref name="since"/> for
        /// <paramref name="victimTag"/>'s war.</summary>
        private static int SentFor(string victimTag, string playerTag, FactionState npc, IList<FactionState> states,
                                   DateTime since)
        {
            int sent = 0;
            int n = states != null ? states.Count : 0;
            for (int si = -1; si < n; si++)
            {
                FactionState s = si < 0 ? npc : states[si];
                if (s == null || s.IsPlayerFaction || (si >= 0 && s.Tag == npc.Tag)) continue;
                for (int i = 0; i < s.WarRaids.Count; i++)
                {
                    WarRaid w = s.WarRaids[i];
                    if (w.Incoming || w.Utc < since || !string.Equals(w.OpponentTag, playerTag, StringComparison.Ordinal)) continue;
                    if (string.Equals(w.ForVictim ?? s.Tag, victimTag, StringComparison.Ordinal)) sent++;
                }
            }
            return sent;
        }

        /// <summary>True when <paramref name="npc"/> may strike back at <paramref name="targetTag"/> whatever its
        /// standing: the fleet pass named the player in <see cref="FactionState.WarAnswerTargets"/> (at war with
        /// it or a pact partner, answers left in one of their allowances), and no pact or truce stands between
        /// them.</summary>
        public static bool MayAnswer(FactionState npc, string targetTag, DateTime nowUtc)
        {
            if (npc == null || targetTag == null || npc.IsPlayerFaction) return false;
            if (!npc.WarAnswerTargets.Contains(targetTag)) return false;
            if (Diplomacy.InPactWith(npc, targetTag)) return false;
            return !Diplomacy.UnderTruce(npc, targetTag, nowUtc);
        }

        /// <summary>Rebuilds <paramref name="npc"/>'s <see cref="FactionState.WarAnswerTargets"/>: every player
        /// faction at war with it or a pact partner (<see cref="Standing"/>) while one of their allowances has
        /// answers left. Run by the fleet pass before anything reads it.</summary>
        public static void RefreshAnswerTargets(FactionState npc, IList<FactionState> states, DateTime nowUtc, FactionTuning t)
        {
            if (npc == null) return;
            npc.WarAnswerTargets.Clear();
            if (npc.IsPlayerFaction || states == null || t == null || t.ActiveWarWindowMinutes <= 0) return;
            DateTime since = nowUtc.AddMinutes(-t.ActiveWarWindowMinutes);
            var players = new HashSet<string>(StringComparer.Ordinal);
            for (int si = 0; si < states.Count; si++)
            {
                FactionState s = states[si];
                if (!AreAllies(npc, s)) continue;
                for (int i = 0; i < s.WarRaids.Count; i++)
                    if (s.WarRaids[i].Incoming && s.WarRaids[i].Utc >= since) players.Add(s.WarRaids[i].OpponentTag);
            }
            foreach (string player in players)
            {
                WarStanding w = Standing(npc, player, states, nowUtc, t);
                if (w.AtWar && w.Room > 0) npc.WarAnswerTargets.Add(player);
            }
        }

        /// <summary><see cref="RefreshAnswerTargets"/> for every NPC: at load, so a restart does not leave the
        /// answer permits empty until the first fleet pass.</summary>
        public static void RefreshAll(IList<FactionState> states, DateTime nowUtc, FactionTuning t)
        {
            if (states == null) return;
            for (int i = 0; i < states.Count; i++) RefreshAnswerTargets(states[i], states, nowUtc, t);
        }

        /// <summary>The most DPS an active-war answer may fly: the player's strongest raid on the war it answers.
        /// Unbounded in calm. What it may take from home is <see cref="AttackReserve"/>'s, for every NPC attack.</summary>
        public static double SizeLimit(WarStanding w)
        {
            if (!w.AtWar || w.AttackerDps <= 0) return double.MaxValue;
            return w.AttackerDps;
        }

        /// <summary>The sum of every faction's <see cref="FactionState.WarLedgerRevision"/>: changes whenever any
        /// ledger does.</summary>
        public static long Revision(IList<FactionState> states)
        {
            long r = 0;
            if (states == null) return r;
            for (int i = 0; i < states.Count; i++) if (states[i] != null) r += states[i].WarLedgerRevision;
            return r;
        }

        /// <summary>The numbers that decided, for a log line.</summary>
        public static string Describe(WarStanding w)
        {
            var inv = CultureInfo.InvariantCulture;
            return "received=" + w.Received.ToString(inv) + " sent=" + w.Sent.ToString(inv)
                + " allowance=" + w.Allowance.ToString(inv) + " attackerDps=" + w.AttackerDps.ToString(inv)
                + " victim=" + (w.Victim ?? "none");
        }
    }
}