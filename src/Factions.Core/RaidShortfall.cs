using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One raid an NPC wanted and could not field at the strength it believed it needed: refused by
    /// the commit gate on strength, or flown short of the squadron it was sized to. Persisted, so the raid
    /// roster it sizes survives a restart.</summary>
    public sealed class RaidShortfallRecord
    {
        /// <summary>What was refused: <c>node:&lt;id&gt;</c>, <c>site:&lt;id&gt;</c> or <c>fleet:&lt;id&gt;</c>.</summary>
        public string Target;
        public string TargetTag;
        /// <summary>The least squadron DPS the faction believed would have flown, read from its own intel.</summary>
        public double NeedDps;
        /// <summary>What it could assemble when it was refused.</summary>
        public double HaveDps;
        public DateTime Utc;
    }

    /// <summary>
    /// The raids an NPC with a Raid roster template could not field, and what they needed (operator,
    /// 2026-12-19: the template scaffolds a raid force's proportions, not its size; a roster that is too small
    /// for its targets needs to be bigger). <see cref="FleetPlanner.DeriveRosters"/> sizes the raid roster to
    /// field the <b>least demanding</b> one in memory, so a target the faction cannot afford is never what sets
    /// the size while a cheaper one is refused too.
    ///
    /// <para>A record is kept for <see cref="FactionTuning.DefenceMemoryWindow"/> after its last refusal, the
    /// window a nest guard remembers the attack that sized it for, and is dropped as soon as a raid on the same
    /// target flies at the strength it was sized to. One per target; past
    /// <see cref="FactionTuning.FightHistoryCap"/> the most demanding is dropped, the bound the faction's own
    /// fight memory is kept to.</para>
    ///
    /// <para>Only a strength refusal is a shortfall. A refusal for war size, for arriving late, the reserve,
    /// a probe sent for a fresh look, or a target no squadron of this make could beat at 1,024 times the size
    /// (<see cref="CombatStrength.LeastAdmittedDps"/>) is not.</para>
    ///
    /// <para>Provenance: FAC-702.</para>
    /// </summary>
    public static class RaidShortfall
    {
        public const string NodePrefix = "node:";
        public const string SitePrefix = "site:";
        public const string FleetPrefix = "fleet:";

        /// <summary>True when <paramref name="st"/> keeps raid shortfalls: an NPC whose personality has a Raid
        /// roster template, with a memory window.</summary>
        public static bool Tracks(FactionState st, FactionTuning tuning)
        {
            return st != null && !st.IsPlayerFaction && tuning != null && tuning.DefenceMemoryWindow > TimeSpan.Zero
                && FleetPlanner.RaidTemplate(FleetPlanner.RostersFor(tuning, st.PersonalityId)) != null;
        }

        /// <summary>Remembers a shortfall at <paramref name="target"/>, replacing any earlier one there.
        /// Ignored unless <see cref="Tracks"/> and <paramref name="needDps"/> is finite and above
        /// <paramref name="haveDps"/>. True when recorded.</summary>
        public static bool Record(FactionState st, string target, string targetTag, double needDps, double haveDps,
                                  DateTime nowUtc, FactionTuning tuning)
        {
            if (!Tracks(st, tuning) || string.IsNullOrEmpty(target)) return false;
            if (double.IsNaN(needDps) || double.IsInfinity(needDps) || needDps <= 0 || needDps <= haveDps) return false;
            Prune(st, nowUtc, tuning);
            List<RaidShortfallRecord> list = st.RaidShortfalls;
            for (int i = list.Count - 1; i >= 0; i--)
                if (string.Equals(list[i].Target, target, StringComparison.Ordinal)) list.RemoveAt(i);
            list.Add(new RaidShortfallRecord
            {
                Target = target, TargetTag = targetTag, NeedDps = needDps, HaveDps = Math.Max(0, haveDps), Utc = nowUtc,
            });
            int cap = tuning.FightHistoryCap > 0 ? tuning.FightHistoryCap : 1;
            while (list.Count > cap)
            {
                int worst = 0;
                for (int i = 1; i < list.Count; i++)
                    if (list[i].NeedDps > list[worst].NeedDps) worst = i;
                list.RemoveAt(worst);
            }
            return true;
        }

        /// <summary>Forgets the shortfall at <paramref name="target"/>: a raid there flew at the strength it
        /// was sized to. True when one was dropped.</summary>
        public static bool Clear(FactionState st, string target)
        {
            if (st == null || string.IsNullOrEmpty(target) || st.RaidShortfalls.Count == 0) return false;
            bool any = false;
            for (int i = st.RaidShortfalls.Count - 1; i >= 0; i--)
                if (string.Equals(st.RaidShortfalls[i].Target, target, StringComparison.Ordinal))
                {
                    st.RaidShortfalls.RemoveAt(i);
                    any = true;
                }
            return any;
        }

        /// <summary>Drops every record older than <see cref="FactionTuning.DefenceMemoryWindow"/>.</summary>
        public static void Prune(FactionState st, DateTime nowUtc, FactionTuning tuning)
        {
            if (st == null || tuning == null || st.RaidShortfalls.Count == 0) return;
            for (int i = st.RaidShortfalls.Count - 1; i >= 0; i--)
                if (!Live(st.RaidShortfalls[i], nowUtc, tuning)) st.RaidShortfalls.RemoveAt(i);
        }

        /// <summary>The least demanding shortfall still inside the window, ties to the newest; null when none.</summary>
        public static RaidShortfallRecord Least(FactionState st, DateTime nowUtc, FactionTuning tuning)
        {
            if (st == null || tuning == null) return null;
            RaidShortfallRecord best = null;
            foreach (RaidShortfallRecord r in st.RaidShortfalls)
            {
                if (r == null || !Live(r, nowUtc, tuning)) continue;
                if (best == null || r.NeedDps < best.NeedDps || (r.NeedDps == best.NeedDps && r.Utc > best.Utc)) best = r;
            }
            return best;
        }

        /// <summary>The records still inside the window.</summary>
        public static int LiveCount(FactionState st, DateTime nowUtc, FactionTuning tuning)
        {
            int n = 0;
            if (st == null || tuning == null) return 0;
            foreach (RaidShortfallRecord r in st.RaidShortfalls)
                if (r != null && Live(r, nowUtc, tuning)) n++;
            return n;
        }

        /// <summary>Summed DPS of the faction's own combat fleets in flight: what a refusal made while they
        /// are out could have flown with.</summary>
        public static double AwayDps(FactionState st)
        {
            double away = 0;
            if (st == null) return 0;
            foreach (PendingFleetAction f in st.PendingFleets)
                if (OffensiveDispatch.IsCombatFleetAction(f.Kind)) away += ShipPool.TotalDps(f.WeaponBands);
            return away;
        }

        /// <summary>The refusal's decision-log tokens, <c> needDps=&lt;n|inf&gt; awayDps=&lt;n&gt; short=&lt;weak|busy|beyond&gt;</c>,
        /// and counts it on <paramref name="st"/> for <c>ROSTER_SPLIT</c>. <c>busy</c>: what is out on other raids
        /// would have made up the need; <c>beyond</c>: no squadron of this make reaches it.</summary>
        public static string Tokens(FactionState st, double needDps, double haveDps)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            double away = AwayDps(st);
            bool beyond = double.IsInfinity(needDps) || double.IsNaN(needDps);
            string why = beyond ? "beyond" : haveDps + away >= needDps ? "busy" : "weak";
            if (st != null)
            {
                if (why == "busy") st.RaidRefusedBusy++;
                else if (why == "weak") st.RaidRefusedWeak++;
            }
            return " needDps=" + (beyond ? "inf" : needDps.ToString("0", inv))
                   + " awayDps=" + away.ToString("0", inv)
                   + " short=" + why;
        }

        private static bool Live(RaidShortfallRecord r, DateTime nowUtc, FactionTuning tuning)
        {
            return nowUtc - r.Utc < tuning.DefenceMemoryWindow;
        }
    }
}
