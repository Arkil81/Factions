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
        /// <summary>How many of this hull may build at once. 0 or less reads as 1 for an NPC, and as
        /// one in progress at each placeable yard for a player
        /// (<see cref="DoctrineLine.ConcurrencyPerYard"/>).</summary>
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
        /// (<see cref="FactionState.Rosters"/>), an NPC's from its personality, with its Guard templates
        /// instanced per nest when <see cref="DeriveRosters"/> has derived them from the current templates.
        /// Null when there are none.</summary>
        public static List<FleetRoster> ActiveRosters(FactionState st, FactionTuning tuning)
        {
            if (st == null) return null;
            if (st.IsPlayerFaction) return st.Rosters.Count > 0 ? st.Rosters : null;
            List<FleetRoster> templates = RostersFor(tuning, st.PersonalityId);
            if (templates != null && st.DerivedRosters != null && ReferenceEquals(st.DerivedRostersFrom, templates))
                return st.DerivedRosters;
            return templates;
        }

        /// <summary>Separates a Guard template's id from the nest an instance of it stands in:
        /// <c>guard@Vigil</c>.</summary>
        public const char InstanceSeparator = '@';

        /// <summary>True when <paramref name="a"/> and <paramref name="b"/> are instances of one template
        /// (<see cref="InstanceSeparator"/>).</summary>
        public static bool SameTemplate(string a, string b)
        {
            if (a == null || b == null) return false;
            int ia = a.IndexOf(InstanceSeparator), ib = b.IndexOf(InstanceSeparator);
            return ia > 0 && ia == ib && string.CompareOrdinal(a, 0, b, 0, ia) == 0;
        }

        /// <summary>One nest's share of a faction's estate, gathered by <see cref="DeriveRosters"/>.</summary>
        private sealed class NestEstate
        {
            public string Key;
            public readonly List<SpatialNode> Nodes = new List<SpatialNode>();
            public SpatialNode Yard;
            public int YardLevel;
            public double FightDps;
        }

        /// <summary>Derives the rosters an NPC keeps this pass (<see cref="FactionState.DerivedRosters"/>)
        /// from its personality's templates. Once per clock value; a player faction keeps its own.
        ///
        /// <para><b>A Guard template is instanced once per nest.</b> A nest is a feature authored
        /// <see cref="WorldFeature.Domain"/> in which the faction owns a node. Each instance is
        /// <c>&lt;template id&gt;@&lt;feature key&gt;</c>, homed at the nest's best yard (highest Shipyard level,
        /// then lowest node id), else at the owned node nearest the centroid of the faction's nodes there, so
        /// its hulls muster inside the nest and a defence there is answered from within the response radius.
        /// Owning a node is enough, not holding the domain (<see cref="WorldModel.DomainHolderOf"/>): a nest
        /// being conquered falls below the holder's two thirds exactly when its guard is needed. A faction
        /// with no node in any nest keeps the template as it is. Raid, Patrol and every other duty keep the
        /// template.</para>
        ///
        /// <para><b>Each instance keeps the largest of three counts, and no maximum</b> (operator
        /// 2026-12-09: the fleet scales to meet the threat; production rate is the limit): the template's
        /// <see cref="FleetRoster.Squadrons"/> (the floor); one per <see cref="FactionTuning.NodesPerGuardSquadron"/>
        /// of the faction's nodes in the nest (the estate floor); and the threat times
        /// <see cref="FactionTuning.NestResponseRatio"/> over one squadron's catalogue DPS. The threat is the
        /// larger of the strongest attacker the faction defended against at a node in the nest inside
        /// <see cref="FactionTuning.DefenceMemoryWindow"/>, and the strongest player force it remembers
        /// (<see cref="FactionState.PlayerForces"/>, read while <see cref="FeatureSwitch.PlayerThreat"/> is
        /// on), which carries no place and so counts at every nest. A template with no squadrons stays off.</para>
        ///
        /// <para>Provenance: FAC-629 slices 2 and 3.</para></summary>
        public static void DeriveRosters(FactionState st, WorldModel world, FactionTuning tuning)
        {
            if (st == null) return;
            List<FleetRoster> templates = st.IsPlayerFaction ? null : RostersFor(tuning, st.PersonalityId);
            if (templates == null || world == null)
            {
                st.DerivedRosters = null;
                st.DerivedRostersFrom = null;
                st.NestGuards.Clear();
                return;
            }
            if (ReferenceEquals(st.DerivedRostersFrom, templates) && st.DerivedRostersUtc == world.UtcNow) return;
            st.DerivedRostersFrom = templates;
            st.DerivedRostersUtc = world.UtcNow;

            bool anyGuard = false;
            foreach (FleetRoster t in templates)
                if (IsInstancedGuard(t)) { anyGuard = true; break; }
            List<NestEstate> nests = anyGuard ? NestsOf(st, world, tuning) : null;
            if (nests == null || nests.Count == 0)
            {
                st.DerivedRosters = null;
                st.NestGuards.Clear();
                return;
            }

            double playerDps = 0;
            if (FeatureSwitch.IsOn(FeatureSwitch.PlayerThreat))
                for (int i = 0; i < st.PlayerForces.Count; i++)
                    if (st.PlayerForces[i].Dps > playerDps) playerDps = st.PlayerForces[i].Dps;

            var derived = new List<FleetRoster>(templates.Count + nests.Count);
            st.NestGuards.Clear();
            foreach (FleetRoster t in templates)
            {
                if (!IsInstancedGuard(t)) { derived.Add(t); continue; }
                double squadronDps = SquadronDps(t, world.PrefabCatalogue);
                foreach (NestEstate nest in nests)
                {
                    var instance = new FleetRoster
                    {
                        Id = t.Id + InstanceSeparator + nest.Key,
                        Name = t.Name,
                        Duty = t.Duty,
                        Priority = t.Priority,
                        HomeNodeId = HomeOf(nest),
                        Squadrons = GuardSquadrons(t.Squadrons, nest.Nodes.Count, Math.Max(nest.FightDps, playerDps),
                                                   squadronDps, tuning),
                        Slots = t.Slots,
                    };
                    derived.Add(instance);
                    if (!st.NestGuards.ContainsKey(nest.Key)) st.NestGuards[nest.Key] = instance;
                }
            }
            st.DerivedRosters = derived;
        }

        private static bool IsInstancedGuard(FleetRoster t)
        {
            return t != null && t.Squadrons > 0 && !string.IsNullOrEmpty(t.Id)
                && string.Equals(t.Duty, RosterDuty.Guard, StringComparison.Ordinal);
        }

        /// <summary>The squadrons a Guard instance keeps: the largest of the template's count, the estate
        /// floor and the threat term. No maximum; <see cref="int.MaxValue"/> is the type's.</summary>
        public static int GuardSquadrons(int templateSquadrons, int nestNodes, double threatDps, double squadronDps,
                                         FactionTuning tuning)
        {
            double n = Math.Max(0, templateSquadrons);
            if (tuning != null && tuning.NodesPerGuardSquadron > 0 && nestNodes > 0)
                n = Math.Max(n, Math.Ceiling(nestNodes / (double)tuning.NodesPerGuardSquadron));
            if (tuning != null && threatDps > 0 && squadronDps > 0 && tuning.NestResponseRatio > 0)
                n = Math.Max(n, Math.Ceiling(threatDps * tuning.NestResponseRatio / squadronDps));
            return n >= int.MaxValue ? int.MaxValue : (int)n;
        }

        /// <summary>The summed catalogue DPS of one squadron of <paramref name="r"/>. 0 when the catalogue
        /// knows none of its hulls' guns.</summary>
        public static double SquadronDps(FleetRoster r, IPrefabCatalogue catalogue)
        {
            if (r == null || r.Slots == null || catalogue == null) return 0;
            double dps = 0;
            foreach (FleetRosterSlot slot in r.Slots)
                if (slot != null && !string.IsNullOrEmpty(slot.PrefabId) && slot.Count > 0)
                    dps += slot.Count * ShipPool.TotalDps(catalogue.WeaponBands(slot.PrefabId));
            return dps;
        }

        /// <summary>The nests <paramref name="st"/> owns a node in, by feature key, with the strongest
        /// attacker it defended against at each inside the memory window. One pass over the graph and one
        /// over the fight ledger.</summary>
        private static List<NestEstate> NestsOf(FactionState st, WorldModel world, FactionTuning tuning)
        {
            var nests = new List<NestEstate>();
            if (world.Features == null || world.Graph == null) return nests;
            Dictionary<string, NestEstate> byKey = null;
            Dictionary<string, bool> isDomain = null;
            foreach (SpatialNode n in world.Graph.Nodes.Values)
            {
                if (n.FeatureKey == null
                    || !string.Equals(n.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase)) continue;
                if (isDomain == null) isDomain = new Dictionary<string, bool>(StringComparer.Ordinal);
                bool domain;
                if (!isDomain.TryGetValue(n.FeatureKey, out domain))
                    isDomain[n.FeatureKey] = domain = world.Features.IsDomain(n.FeatureKey);
                if (!domain) continue;
                if (byKey == null) byKey = new Dictionary<string, NestEstate>(StringComparer.Ordinal);
                NestEstate nest;
                if (!byKey.TryGetValue(n.FeatureKey, out nest))
                {
                    byKey[n.FeatureKey] = nest = new NestEstate { Key = n.FeatureKey };
                    nests.Add(nest);
                }
                nest.Nodes.Add(n);
                int level;
                if (n.Capabilities.TryGetValue(NodeCapabilityKind.Shipyard, out level) && level >= 1
                    && (nest.Yard == null || level > nest.YardLevel
                        || (level == nest.YardLevel && string.CompareOrdinal(n.Id, nest.Yard.Id) < 0)))
                {
                    nest.Yard = n;
                    nest.YardLevel = level;
                }
            }
            if (nests.Count == 0) return nests;
            nests.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));

            if (tuning != null && tuning.DefenceMemoryWindow > TimeSpan.Zero)
            {
                DateTime since = world.UtcNow - tuning.DefenceMemoryWindow;
                foreach (FightRecord f in st.Fights)
                {
                    if (f.Attacking || f.Utc < since || f.AttackerDps <= 0 || f.NodeId == null) continue;
                    SpatialNode at;
                    NestEstate nest;
                    if (!world.Graph.Nodes.TryGetValue(f.NodeId, out at) || at.FeatureKey == null
                        || !byKey.TryGetValue(at.FeatureKey, out nest)) continue;
                    if (f.AttackerDps > nest.FightDps) nest.FightDps = f.AttackerDps;
                }
            }
            return nests;
        }

        /// <summary>Where a nest's Guard instance is homed: its best yard, else the owned node nearest the
        /// centroid of the faction's nodes there, ties to the lower node id.</summary>
        private static string HomeOf(NestEstate nest)
        {
            if (nest.Yard != null) return nest.Yard.Id;
            double x = 0, y = 0, z = 0;
            foreach (SpatialNode n in nest.Nodes) { x += n.Position.X; y += n.Position.Y; z += n.Position.Z; }
            var centre = new Vec3(x / nest.Nodes.Count, y / nest.Nodes.Count, z / nest.Nodes.Count);
            SpatialNode best = null;
            double bestD = double.MaxValue;
            foreach (SpatialNode n in nest.Nodes)
            {
                double d = n.Position.DistanceTo(centre);
                if (best == null || d < bestD || (d == bestD && string.CompareOrdinal(n.Id, best.Id) < 0))
                {
                    best = n; bestD = d;
                }
            }
            return best != null ? best.Id : null;
        }

        /// <summary>The Guard roster a defence of <paramref name="node"/> draws first: the instance of the
        /// nest the node stands in when it has a parked hull, else the instance with a parked hull whose home
        /// is nearest the node. Null when the faction has no nest instances with hulls parked; the caller
        /// falls back to <see cref="RosterDispatch.ForDuty"/>.</summary>
        public static FleetRoster NestGuardFor(FactionState st, WorldModel world, FactionTuning tuning, SpatialNode node)
        {
            if (st == null || world == null || node == null || st.NestGuards.Count == 0) return null;
            if (!ReferenceEquals(ActiveRosters(st, tuning), st.DerivedRosters)) return null;
            FleetRoster own;
            if (node.FeatureKey != null && st.NestGuards.TryGetValue(node.FeatureKey, out own)
                && own.Squadrons > 0 && RosterDispatch.HasParked(st, own.Id))
                return own;
            FleetRoster best = null;
            double bestD = double.MaxValue;
            foreach (FleetRoster r in st.NestGuards.Values)
            {
                if (r.Squadrons <= 0 || r.HomeNodeId == null || !RosterDispatch.HasParked(st, r.Id)) continue;
                SpatialNode home;
                if (!world.Graph.Nodes.TryGetValue(r.HomeNodeId, out home)) continue;
                double d = home.Position.DistanceTo(node.Position);
                if (best == null || d < bestD || (d == bestD && string.CompareOrdinal(r.Id, best.Id) < 0))
                {
                    best = r; bestD = d;
                }
            }
            return best;
        }

        /// <summary>Rebuilds <see cref="FactionState.PlannedDoctrine"/> from the faction's rosters and
        /// writes <c>FLEET_PLAN</c> when the plan changes. A player's rosters are the player's whole fleet
        /// plan.</summary>
        public static void Refresh(FactionState st, FactionTuning tuning, List<string> log)
        {
            if (st == null) return;
            List<FleetRoster> rosters = ActiveRosters(st, tuning);
            if (rosters != null && st.IsPlayerFaction) rosters = ByPriority(rosters);
            List<DoctrineLine> planned = Plan(rosters, st.PlannedDoctrine, st.IsPlayerFaction);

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

        /// <summary>The hull lines <paramref name="rosters"/> sum to, with an unset slot concurrency
        /// read as 1. <paramref name="previous"/> lends its line objects back by hull, so a line's log
        /// dedup survives the rebuild.</summary>
        public static List<DoctrineLine> Plan(IList<FleetRoster> rosters, IList<DoctrineLine> previous)
        {
            return Plan(rosters, previous, false);
        }

        /// <summary>As <see cref="Plan(IList{FleetRoster}, IList{DoctrineLine})"/>. With
        /// <paramref name="perYardDefault"/> (a player's rosters) a slot with no concurrency of its own
        /// plans to <see cref="DoctrineLine.ConcurrencyPerYard"/>, which outranks any explicit cap
        /// another slot of the same hull sets: the line takes the most permissive of its slots.</summary>
        public static List<DoctrineLine> Plan(IList<FleetRoster> rosters, IList<DoctrineLine> previous, bool perYardDefault)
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
                    int c = slot.Concurrent > 0 ? slot.Concurrent
                          : perYardDefault ? DoctrineLine.ConcurrencyPerYard : 1;
                    int prior;
                    if (!concurrency.TryGetValue(slot.PrefabId, out prior))
                        concurrency[slot.PrefabId] = c;
                    else if (prior != DoctrineLine.ConcurrencyPerYard
                             && (c == DoctrineLine.ConcurrencyPerYard || c > prior))
                        concurrency[slot.PrefabId] = c;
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
