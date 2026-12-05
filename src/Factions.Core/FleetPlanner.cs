using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>One squadron's composition, the duty it is kept for, and how many such squadrons a
    /// faction keeps. See <see cref="FactionTuning.PersonalityRosters"/>.</summary>
    public sealed class FleetRoster
    {
        /// <summary>Unique within the faction (a personality's roster list for an NPC). Hulls name their
        /// roster by it.</summary>
        public string Id;
        /// <summary>A player's label, or null.</summary>
        public string Name;
        /// <summary>What the squadron is kept for: <see cref="RosterDuty"/>.</summary>
        public string Duty;
        /// <summary>How many squadrons of this composition the faction keeps. 0 switches it off.</summary>
        public int Squadrons;
        /// <summary>Where its hulls park and muster, or null for anywhere the faction owns.</summary>
        public string HomeNodeId;
        /// <summary>The node a Defend or Patrol duty covers, or null.</summary>
        public string TargetNodeId;
        /// <summary>Higher fills first when free hulls are shared out. For an NPC, earlier in the list
        /// ranks higher.</summary>
        public int Priority;
        public List<FleetRosterSlot> Slots = new List<FleetRosterSlot>();
    }

    /// <summary>The duties a roster can be kept for.</summary>
    public static class RosterDuty
    {
        /// <summary>Serves raid and conquest orders: a player's directives, an NPC's terror campaigns.</summary>
        public const string Raid = "Raid";
        /// <summary>Keeps a standing guard at the roster's target node.</summary>
        public const string Defend = "Defend";
        /// <summary>Keeps a standing picket at the roster's target node.</summary>
        public const string Patrol = "Patrol";
        /// <summary>Holds its hulls and dispatches nothing.</summary>
        public const string Standby = "Standby";
        /// <summary>Answers attacks on the faction's ground: a defence response draws its hulls first,
        /// nearest first, and the rest stay where they are.</summary>
        public const string Guard = "Guard";
        /// <summary>Mines from the roster's home station: the roster runs as a standing Mine order anchored
        /// there (<see cref="RosterMine"/>), and its hulls parked there stay drawable for that mining.</summary>
        public const string Mine = "Mine";
        /// <summary>Builds and replaces its count and reserves nothing: its hulls stay in the free pool, drawable
        /// by any dispatch. It has no home and no members.</summary>
        public const string Keep = "Keep";

        public static readonly string[] All = { Raid, Defend, Patrol, Standby, Guard, Mine, Keep };

        /// <summary>True for a duty whose roster holds no hulls (<see cref="Keep"/>).</summary>
        public static bool HoldsNoHulls(string duty)
        {
            return string.Equals(duty, Keep, StringComparison.Ordinal);
        }

        /// <summary>Whether a roster kept for <paramref name="duty"/> answers <c>Ship:{role}</c> work with its
        /// hulls: Keep answers every role, the other duties the role they are dispatched for.</summary>
        public static bool Answers(string duty, string role)
        {
            if (duty == null || role == null) return false;
            if (string.Equals(duty, Keep, StringComparison.Ordinal)) return true;
            if (string.Equals(duty, Mine, StringComparison.Ordinal)) return string.Equals(role, "Mine", StringComparison.Ordinal);
            if (string.Equals(duty, Raid, StringComparison.Ordinal)) return string.Equals(role, "Raid", StringComparison.Ordinal);
            if (string.Equals(duty, Patrol, StringComparison.Ordinal)) return string.Equals(role, "Patrol", StringComparison.Ordinal);
            if (string.Equals(duty, Guard, StringComparison.Ordinal) || string.Equals(duty, Defend, StringComparison.Ordinal))
                return string.Equals(role, "Guard", StringComparison.Ordinal);
            return false;
        }

        /// <summary>The canonical spelling of <paramref name="duty"/>, case ignored, or null.</summary>
        public static string Parse(string duty)
        {
            if (string.IsNullOrEmpty(duty)) return null;
            for (int i = 0; i < All.Length; i++)
                if (string.Equals(All[i], duty, StringComparison.OrdinalIgnoreCase)) return All[i];
            return null;
        }
    }

    /// <summary>One hull in a roster: which design and how many per squadron.</summary>
    public sealed class FleetRosterSlot
    {
        public string PrefabId;
        public int Count;
        /// <summary>How many of this hull may build at once. 0 or less reads as 1.</summary>
        public int Concurrent;
    }

    /// <summary>Turns an NPC's squadron rosters into hull lines for the doctrine evaluator
    /// (docs/fleet-doctrine-plan.md → Fleet planner and squadron rosters).
    ///
    /// <para>A line's target is the sum of <c>Count × Squadrons</c> over every roster slot naming that
    /// hull, so the number of lines grows with the distinct hulls named, not with the number of
    /// squadrons. Lines are ordered by the first roster slot that names each hull, and that order is
    /// the priority a contested yard is settled by. List the large hulls first.</para>
    ///
    /// <para>The evaluator places a line's builds by hull name with no role, so the yard never
    /// reselects them for a hull that finishes sooner (<see cref="ShipyardManager.IsNamedByHull"/>).
    /// That is what lets a warship finish beside a drone line.</para></summary>
    public static class FleetPlanner
    {
        /// <summary>The combat demand roles a planned NPC answers with its rosters rather than with a
        /// per-build choice.</summary>
        public static bool IsPlannedRole(string role)
        {
            return string.Equals(role, "Raid", StringComparison.Ordinal)
                || string.Equals(role, "Patrol", StringComparison.Ordinal)
                || string.Equals(role, "Guard", StringComparison.Ordinal);
        }

        /// <summary>True when <paramref name="st"/>'s combat hulls are built from its planned lines
        /// alone. Reads the lines <see cref="Refresh"/> wrote this pass.</summary>
        public static bool RunsCombat(FactionState st)
        {
            return st != null && !st.IsPlayerFaction && st.PlannedDoctrine.Count > 0;
        }

        /// <summary>The rosters configured for <paramref name="personalityId"/>, or null.</summary>
        public static List<FleetRoster> RostersFor(FactionTuning tuning, string personalityId)
        {
            if (tuning == null || tuning.PersonalityRosters == null || string.IsNullOrEmpty(personalityId)) return null;
            List<FleetRoster> rosters;
            return tuning.PersonalityRosters.TryGetValue(personalityId, out rosters) ? rosters : null;
        }

        /// <summary>The rosters <paramref name="st"/> keeps: a player faction's own
        /// (<see cref="FactionState.Rosters"/>), an NPC's from its personality. Null when there are none.</summary>
        public static List<FleetRoster> ActiveRosters(FactionState st, FactionTuning tuning)
        {
            if (st == null) return null;
            if (st.IsPlayerFaction) return st.Rosters.Count > 0 ? st.Rosters : null;
            return RostersFor(tuning, st.PersonalityId);
        }

        /// <summary>Rebuilds <see cref="FactionState.PlannedDoctrine"/> from the faction's rosters and
        /// writes <c>FLEET_PLAN</c> when the plan changes. A player's rosters are the player's whole fleet
        /// plan.</summary>
        public static void Refresh(FactionState st, FactionTuning tuning, List<string> log)
        {
            if (st == null) return;
            List<FleetRoster> rosters = ActiveRosters(st, tuning);
            if (rosters != null && st.IsPlayerFaction) rosters = ByPriority(rosters);
            List<DoctrineLine> planned = Plan(rosters, st.PlannedDoctrine);

            st.PlannedDoctrine.Clear();
            st.PlannedDoctrine.AddRange(planned);

            string signature = Describe(rosters, planned);
            if (string.Equals(signature, st.PlannedDoctrineSignature, StringComparison.Ordinal)) return;
            st.PlannedDoctrineSignature = signature;
            if (log != null) log.Add(st.Tag + " FLEET_PLAN " + (signature ?? "none"));
        }

        /// <summary><paramref name="rosters"/> highest <see cref="FleetRoster.Priority"/> first, list order
        /// breaking ties.</summary>
        public static List<FleetRoster> ByPriority(IList<FleetRoster> rosters)
        {
            var ranked = new List<KeyValuePair<int, FleetRoster>>();
            for (int i = 0; i < rosters.Count; i++)
                if (rosters[i] != null) ranked.Add(new KeyValuePair<int, FleetRoster>(i, rosters[i]));
            ranked.Sort((a, b) =>
            {
                int c = b.Value.Priority.CompareTo(a.Value.Priority);
                return c != 0 ? c : a.Key.CompareTo(b.Key);
            });
            var result = new List<FleetRoster>(ranked.Count);
            foreach (KeyValuePair<int, FleetRoster> kv in ranked) result.Add(kv.Value);
            return result;
        }

        /// <summary>The hull lines <paramref name="rosters"/> sum to. <paramref name="previous"/> lends
        /// its line objects back by hull, so a line's log dedup survives the rebuild.</summary>
        public static List<DoctrineLine> Plan(IList<FleetRoster> rosters, IList<DoctrineLine> previous)
        {
            var lines = new List<DoctrineLine>();
            if (rosters == null) return lines;

            var targets = new Dictionary<string, long>(StringComparer.Ordinal);
            var concurrency = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (FleetRoster roster in rosters)
            {
                if (roster == null || roster.Squadrons <= 0 || roster.Slots == null) continue;
                foreach (FleetRosterSlot slot in roster.Slots)
                {
                    if (slot == null || string.IsNullOrEmpty(slot.PrefabId) || slot.Count <= 0) continue;
                    long add = (long)slot.Count * roster.Squadrons;
                    long have;
                    if (!targets.TryGetValue(slot.PrefabId, out have)) { order.Add(slot.PrefabId); have = 0; }
                    targets[slot.PrefabId] = have + add;
                    int c = slot.Concurrent > 0 ? slot.Concurrent : 1;
                    int prior;
                    if (!concurrency.TryGetValue(slot.PrefabId, out prior) || c > prior) concurrency[slot.PrefabId] = c;
                }
            }

            var byHull = new Dictionary<string, DoctrineLine>(StringComparer.Ordinal);
            if (previous != null)
                foreach (DoctrineLine p in previous)
                    if (p != null && p.PrefabId != null) byHull[p.PrefabId] = p;

            for (int i = 0; i < order.Count; i++)
            {
                string hull = order[i];
                DoctrineLine line;
                if (!byHull.TryGetValue(hull, out line)) line = new DoctrineLine { Id = "PL-" + hull, PrefabId = hull };
                line.TargetCount   = (int)Math.Min(int.MaxValue, targets[hull]);
                line.MaxConcurrent = concurrency[hull];
                line.Priority      = order.Count - i;
                line.Paused        = false;
                lines.Add(line);
            }
            return lines;
        }

        /// <summary>The <c>FLEET_PLAN</c> body: active rosters with their squadron counts, then each hull
        /// line's target. Null when nothing is planned.</summary>
        private static string Describe(IList<FleetRoster> rosters, IList<DoctrineLine> lines)
        {
            if (lines.Count == 0) return null;
            var sb = new StringBuilder("rosters=");
            bool first = true;
            foreach (FleetRoster r in rosters)
            {
                if (r == null || r.Squadrons <= 0) continue;
                if (!first) sb.Append(',');
                first = false;
                sb.Append(r.Id ?? "?").Append(':').Append(r.Squadrons.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append(" hulls=");
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(lines[i].PrefabId).Append(':').Append(lines[i].TargetCount.ToString(CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
