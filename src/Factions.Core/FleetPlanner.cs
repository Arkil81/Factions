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
        /// <summary>The design this slot's ships are being refitted to (<see cref="RosterSwap"/>), or null. A
        /// player's roster only, saved on <see cref="RosterSlotDoc"/> and never in tuning.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public string SwapTo;
        /// <summary>How many of the slot's ships may be out of service for the swap at once; 0 pauses it.</summary>
        [Newtonsoft.Json.JsonIgnore]
        public int SwapCap;
        /// <summary>The hold reason last logged, so one line is written per change. Not saved.</summary>
        [Newtonsoft.Json.JsonIgnore]
        internal string SwapHoldLogged;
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
                st.NestGuardSizes.Clear();
                st.RaidSizing = null;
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
                st.NestGuards.Clear();
                st.NestGuardSizes.Clear();
                var plain = new List<FleetRoster>(templates);
                bool sized = SizeRaid(st, plain, world, tuning);
                st.DerivedRosters = MusterForWar(st, plain, world, tuning) || sized ? plain : null;
                return;
            }

            double playerDps = 0;
            if (FeatureSwitch.IsOn(FeatureSwitch.PlayerThreat))
                for (int i = 0; i < st.PlayerForces.Count; i++)
                    if (st.PlayerForces[i].Dps > playerDps) playerDps = st.PlayerForces[i].Dps;

            var derived = new List<FleetRoster>(templates.Count + nests.Count);
            st.NestGuards.Clear();
            st.NestGuardSizes.Clear();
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
                    if (!st.NestGuards.ContainsKey(nest.Key))
                    {
                        st.NestGuards[nest.Key] = instance;
                        st.NestGuardSizes[nest.Key] = new NestGuardSizing
                        {
                            Nodes = nest.Nodes.Count,
                            FloorSquadrons = GuardSquadrons(t.Squadrons, nest.Nodes.Count, 0, squadronDps, tuning),
                        };
                    }
                }
            }
            SizeRaid(st, derived, world, tuning);
            MusterForWar(st, derived, world, tuning);
            st.DerivedRosters = derived;
        }

        /// <summary>The first Raid template of <paramref name="templates"/> that is switched on, or null.</summary>
        public static FleetRoster RaidTemplate(List<FleetRoster> templates)
        {
            if (templates == null) return null;
            foreach (FleetRoster t in templates)
                if (t != null && t.Squadrons > 0 && string.Equals(t.Duty, RosterDuty.Raid, StringComparison.Ordinal)) return t;
            return null;
        }

        /// <summary>The squadrons a Raid roster keeps: the template's count, or as many squadrons of the
        /// template's make-up as field <paramref name="needDps"/>, whichever is more. No maximum;
        /// <see cref="int.MaxValue"/> is the type's.</summary>
        public static int RaidSquadrons(int templateSquadrons, double needDps, double squadronDps)
        {
            int floor = Math.Max(0, templateSquadrons);
            if (needDps <= 0 || squadronDps <= 0 || double.IsInfinity(needDps) || double.IsNaN(needDps)) return floor;
            double need = Math.Ceiling(needDps / squadronDps);
            int n = need >= int.MaxValue ? int.MaxValue : (int)need;
            return Math.Max(floor, n);
        }

        /// <summary>Sizes the first Raid roster of <paramref name="rosters"/> to field the least demanding raid
        /// the faction could not (<see cref="RaidShortfall.Least"/>), at the template's proportions: the template
        /// is the shape of one squadron and the floor, the count is derived (operator, 2026-12-19). Records the
        /// reading on <see cref="FactionState.RaidSizing"/>. True when the roster was replaced by a larger
        /// instance. Provenance: FAC-702.</summary>
        private static bool SizeRaid(FactionState st, List<FleetRoster> rosters, WorldModel world, FactionTuning tuning)
        {
            st.RaidSizing = null;
            int at = -1;
            for (int i = 0; i < rosters.Count; i++)
            {
                FleetRoster r = rosters[i];
                if (r != null && r.Squadrons > 0 && string.Equals(r.Duty, RosterDuty.Raid, StringComparison.Ordinal)) { at = i; break; }
            }
            if (at < 0) return false;
            FleetRoster t = rosters[at];
            double squadronDps = SquadronDps(t, world.PrefabCatalogue);
            RaidShortfall.Prune(st, world.UtcNow, tuning);
            // A target the attack reserve would refuse even with the roster at that target's size sets nothing:
            // building toward a raid that can never fly buys nothing.
            int reserveBound = 0;
            Func<RaidShortfallRecord, bool> fits = ReserveFit(st, t, squadronDps, world, tuning);
            RaidShortfallRecord least = RaidShortfall.Least(st, world.UtcNow, tuning, r =>
            {
                if (fits(r)) return true;
                reserveBound++;
                return false;
            });
            int derived = RaidSquadrons(t.Squadrons, least != null ? RaidShortfall.RosterNeedDps(least) : 0, squadronDps);
            // Only a refusal newer than the one the size last took in may raise it; a record ageing out or being
            // cleared, even a cheaper one whose leaving would let a dearer one set the size, may only lower it.
            DateTime newest = RaidShortfall.NewestUtc(st, world.UtcNow, tuning, fits);
            bool fresh = st.RaidSizedSquadrons < 0 || newest > st.RaidSizedUtc;
            int squadrons = fresh ? derived : Math.Max(t.Squadrons, Math.Min(st.RaidSizedSquadrons, derived));
            bool held = !fresh && squadrons < derived;
            st.RaidSizedSquadrons = squadrons;
            if (fresh) st.RaidSizedUtc = newest;
            st.RaidSizing = new RaidRosterSizing
            {
                FloorSquadrons = t.Squadrons,
                Squadrons = squadrons,
                SquadronDps = squadronDps,
                Least = least,
                Shortfalls = RaidShortfall.LiveCount(st, world.UtcNow, tuning),
                Held = held,
                ReserveBound = reserveBound,
                RosterId = t.Id,
            };
            CountRaidHeld(st, world.PrefabCatalogue);
            if (squadrons == t.Squadrons) return false;
            rosters[at] = new FleetRoster
            {
                Id = t.Id, Name = t.Name, Duty = t.Duty, Priority = t.Priority,
                HomeNodeId = t.HomeNodeId, TargetNodeId = t.TargetNodeId,
                Squadrons = squadrons, Slots = t.Slots,
            };
            return true;
        }

        /// <summary>Whether the attack reserve lets a raid of a shortfall's acceptable-loss bar fly once the raid
        /// roster is at that shortfall's size: <c>NpcAttackStrengthShare</c> of the whole combat strength
        /// (<see cref="AttackReserve.Read"/>), counted with the roster's own hulls replaced by the size, must cover
        /// the bar. Every record fits a faction the reserve does not hold.</summary>
        private static Func<RaidShortfallRecord, bool> ReserveFit(FactionState st, FleetRoster template, double squadronDps,
                                                                 WorldModel world, FactionTuning tuning)
        {
            if (!AttackReserve.Applies(st, ActionKind.Raid, tuning) || world.Graph == null) return r => true;
            AttackReserve.Reading reserve = AttackReserve.Read(st, world, world.PrefabCatalogue, tuning);
            double rosterHulls = RosterHullDps(st, template, world.PrefabCatalogue);
            double without = Math.Max(0, reserve.WholeDps - rosterHulls);
            return r =>
            {
                double sized = RaidSquadrons(template.Squadrons, RaidShortfall.RosterNeedDps(r), squadronDps) * squadronDps;
                return r.NeedDps <= tuning.NpcAttackStrengthShare * (without + Math.Max(rosterHulls, sized));
            };
        }

        /// <summary>The catalogue DPS of every hull of <paramref name="st"/> that roster <paramref name="r"/> holds.</summary>
        private static double RosterHullDps(FactionState st, FleetRoster r, IPrefabCatalogue catalogue)
        {
            return r == null ? 0 : RosterHullDps(st, r.Id, catalogue);
        }

        private static double RosterHullDps(FactionState st, string rosterId, IPrefabCatalogue catalogue)
        {
            double dps = 0;
            if (st == null || rosterId == null || catalogue == null) return 0;
            foreach (Hull h in st.Hulls)
                if (h != null && string.Equals(h.RosterId, rosterId, StringComparison.Ordinal) && h.PrefabId != null)
                    dps += ShipPool.TotalDps(catalogue.WeaponBands(h.PrefabId));
            return dps;
        }

        /// <summary>Sets <see cref="RaidRosterSizing.HeldDps"/> from the hulls the sized Raid roster holds now.
        /// Run once the registry has shared hulls out (<see cref="HullRegistry.Refresh"/>).</summary>
        public static void CountRaidHeld(FactionState st, IPrefabCatalogue catalogue)
        {
            if (st == null || st.RaidSizing == null) return;
            st.RaidSizing.HeldDps = RosterHullDps(st, st.RaidSizing.RosterId, catalogue);
        }

        /// <summary>The weapon bands of one squadron of <paramref name="r"/>: every slot's prefab, its count of
        /// times. Empty without a catalogue.</summary>
        public static List<WeaponBand> SquadronBands(FleetRoster r, IPrefabCatalogue catalogue)
        {
            var bands = new List<WeaponBand>();
            if (r == null || r.Slots == null || catalogue == null) return bands;
            foreach (FleetRosterSlot slot in r.Slots)
            {
                if (slot == null || string.IsNullOrEmpty(slot.PrefabId) || slot.Count <= 0) continue;
                IReadOnlyList<WeaponBand> b = catalogue.WeaponBands(slot.PrefabId);
                if (b == null) continue;
                for (int i = 0; i < slot.Count; i++) bands.AddRange(b);
            }
            return bands;
        }

        /// <summary>The hulls in one squadron of <paramref name="r"/>.</summary>
        public static int SquadronHulls(FleetRoster r)
        {
            int n = 0;
            if (r == null || r.Slots == null) return 0;
            foreach (FleetRosterSlot slot in r.Slots)
                if (slot != null && !string.IsNullOrEmpty(slot.PrefabId) && slot.Count > 0) n += slot.Count;
            return n;
        }

        /// <summary>While <paramref name="st"/> knows of a player force stronger than its plan
        /// (<see cref="FactionState.MusterThreatDps"/>, set by the fleet pass from <see cref="MusterThreat"/>),
        /// enlarges its first Raid roster until the plan matches <see cref="FactionTuning.WarMusterRatio"/>
        /// times that force. Once for the faction, not per nest, so one threat is not multiplied by every
        /// nest's Guard.
        ///
        /// <para><b>Drones fill the gap; large ships come as parts allow</b> (operator, 2026-12-16). The
        /// roster gains template squadrons, so every line's target rises and the large ships keep building
        /// at the yards and the rate their parts allow. The roster's bulk hull — its slot with the largest
        /// count — is then raised until the bulk hulls planned plus the <b>other hulls that exist</b> reach
        /// the target: a large ship not yet built is not counted as strength, and each one that comes out
        /// lowers the bulk target. Hulls already built are never removed.</para>
        ///
        /// <para>When the threat goes the roster falls back to its template; nothing is scrapped, the lines
        /// stop building. True when it changed a roster. Provenance: FAC-686.</para></summary>
        public static bool MusterForWar(FactionState st, List<FleetRoster> rosters, WorldModel world, FactionTuning tuning)
        {
            if (st != null) { st.MusterAddedDps = 0; st.MusterPlannedDps = 0; st.MusterHasRaidRoster = false; }
            if (st == null || rosters == null || world == null || tuning == null) return false;
            double threat = st.MusterThreatDps * tuning.WarMusterRatio;
            if (threat <= 0) return false;
            IPrefabCatalogue cat = world.PrefabCatalogue;
            double planned = 0;
            int raidAt = -1;
            for (int i = 0; i < rosters.Count; i++)
            {
                FleetRoster r = rosters[i];
                if (r == null || r.Squadrons <= 0) continue;
                planned += r.Squadrons * SquadronDps(r, cat);
                if (raidAt < 0 && string.Equals(r.Duty, RosterDuty.Raid, StringComparison.Ordinal)) raidAt = i;
            }
            st.MusterPlannedDps = planned;
            st.MusterHasRaidRoster = raidAt >= 0;
            if (raidAt < 0 || planned >= threat) return false;
            FleetRoster raid = rosters[raidAt];
            double squadronDps = SquadronDps(raid, cat);
            if (squadronDps <= 0 || raid.Slots == null) return false;
            double addSq = Math.Ceiling((threat - planned) / squadronDps);
            double squadronsD = raid.Squadrons + addSq;
            int squadrons = squadronsD >= int.MaxValue ? int.MaxValue : (int)squadronsD;

            // The bulk hull: the slot with the largest count, ties to the cheaper gun line.
            FleetRosterSlot bulk = null;
            double bulkDps = 0;
            foreach (FleetRosterSlot s in raid.Slots)
            {
                if (s == null || string.IsNullOrEmpty(s.PrefabId) || s.Count <= 0) continue;
                double d = ShipPool.TotalDps(cat != null ? cat.WeaponBands(s.PrefabId) : null);
                if (d <= 0) continue;
                if (bulk == null || s.Count > bulk.Count || (s.Count == bulk.Count && d < bulkDps)) { bulk = s; bulkDps = d; }
            }

            var slots = new List<FleetRosterSlot>(raid.Slots.Count);
            foreach (FleetRosterSlot s in raid.Slots) slots.Add(s);
            if (bulk != null)
            {
                // Strength the plan stands on: every other hull that exists, every bulk hull planned
                // outside this roster, and this roster's bulk hulls.
                double other = 0;
                long bulkElsewhere = 0;
                var counted = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < rosters.Count; i++)
                {
                    FleetRoster r = rosters[i];
                    if (r == null || r.Squadrons <= 0 || r.Slots == null) continue;
                    foreach (FleetRosterSlot s in r.Slots)
                    {
                        if (s == null || string.IsNullOrEmpty(s.PrefabId) || s.Count <= 0) continue;
                        if (PrefabVersions.SameFamily(cat, s.PrefabId, bulk.PrefabId))
                        {
                            if (i != raidAt) bulkElsewhere += (long)s.Count * r.Squadrons;
                            continue;
                        }
                        if (!counted.Add(s.PrefabId)) continue;
                        long have = ShipyardManager.CountDoctrineHave(world, st, new DoctrineLine { PrefabId = s.PrefabId });
                        other += have * ShipPool.TotalDps(cat != null ? cat.WeaponBands(s.PrefabId) : null);
                    }
                }
                double bulkNeeded = Math.Ceiling((threat - other) / bulkDps) - bulkElsewhere;
                double perSquadron = Math.Ceiling(bulkNeeded / Math.Max(1, squadrons));
                if (perSquadron > bulk.Count)
                {
                    int idx = slots.IndexOf(bulk);
                    slots[idx] = new FleetRosterSlot
                    {
                        PrefabId = bulk.PrefabId, Concurrent = bulk.Concurrent,
                        Count = perSquadron >= int.MaxValue ? int.MaxValue : (int)perSquadron,
                    };
                }
            }
            var mustered = new FleetRoster
            {
                Id = raid.Id, Name = raid.Name, Duty = raid.Duty, Priority = raid.Priority,
                HomeNodeId = raid.HomeNodeId, TargetNodeId = raid.TargetNodeId,
                Squadrons = squadrons, Slots = slots,
            };
            st.MusterAddedDps = squadrons * SquadronDps(mustered, cat) - raid.Squadrons * squadronDps;
            rosters[raidAt] = mustered;
            return true;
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

        /// <summary>How often <c>ROSTER_SPLIT</c> is written per faction.</summary>
        public static readonly TimeSpan RosterSplitInterval = TimeSpan.FromHours(1);

        /// <summary>Writes <c>ROSTER_SPLIT</c> for an NPC with nest guards, at most once per
        /// <see cref="RosterSplitInterval"/>: its armed hulls held by the guards against those a raid can
        /// draw (parked, in no roster or in a Raid roster), and each nest's node count, squadrons, floor
        /// squadrons (what it keeps with no threat) and the guard DPS its hulls carry. Default on: one line
        /// an hour from each faction that has nests.
        ///
        /// <para>Provenance: FAC-697, where the guards held about 93 % of FCTM's armed hulls.</para></summary>
        public static void LogRosterSplit(FactionState st, IPrefabCatalogue catalogue, DateTime now, List<string> log)
        {
            if (st == null || log == null || catalogue == null || (st.NestGuards.Count == 0 && st.RaidSizing == null)) return;
            if (st.RosterSplitLoggedUtc != DateTime.MinValue && now - st.RosterSplitLoggedUtc < RosterSplitInterval) return;
            st.RosterSplitLoggedUtc = now;
            log.Add(st.Tag + " ROSTER_SPLIT " + DescribeSplit(st, catalogue));
            st.RaidRefusedWeak = 0;
            st.RaidRefusedBusy = 0;
            st.RaidRefusedPlacement = 0;
        }

        /// <summary><c>&lt;TAG&gt; RAID_ROSTER_RESIZED squadrons= was= floor= squadron_dps= target= target_tag= need_dps= shortfalls=</c>
        /// whenever the raid roster's derived squadrons differ from the last line's: the least demanding raid
        /// the faction could not field, which set the size (<c>target=none</c> when the size is the template's).
        /// The first pass after a restart writes one only when the roster is above its template.</summary>
        public static void LogRaidRoster(FactionState st, List<string> log)
        {
            if (st == null || log == null || st.RaidSizing == null) return;
            RaidRosterSizing s = st.RaidSizing;
            int was = st.RaidSizingLoggedSquadrons < 0 ? s.FloorSquadrons : st.RaidSizingLoggedSquadrons;
            st.RaidSizingLoggedSquadrons = s.Squadrons;
            if (was == s.Squadrons) return;
            CultureInfo inv = CultureInfo.InvariantCulture;
            log.Add(st.Tag + " RAID_ROSTER_RESIZED squadrons=" + s.Squadrons.ToString(inv)
                    + " was=" + was.ToString(inv)
                    + " floor=" + s.FloorSquadrons.ToString(inv)
                    + " squadron_dps=" + Math.Round(s.SquadronDps).ToString("0", inv)
                    + " target=" + (s.Least != null ? s.Least.Target : "none")
                    + " target_tag=" + (s.Least != null && !string.IsNullOrEmpty(s.Least.TargetTag) ? s.Least.TargetTag : "none")
                    + " need_dps=" + (s.Least != null ? Math.Round(RaidShortfall.RosterNeedDps(s.Least)).ToString("0", inv) : "0")
                    + " accept_dps=" + (s.Least != null ? Math.Round(s.Least.NeedDps).ToString("0", inv) : "0")
                    + " shortfalls=" + s.Shortfalls.ToString(inv)
                    + " held=" + (s.Held ? "1" : "0")
                    + " reserve_bound=" + s.ReserveBound.ToString(inv));
        }

        /// <summary>The <c>ROSTER_SPLIT</c> body. Nest names have their spaces replaced by underscores so
        /// every token stays one <c>key=value</c>.</summary>
        public static string DescribeSplit(FactionState st, IPrefabCatalogue catalogue)
        {
            var duty = new Dictionary<string, string>(StringComparer.Ordinal);
            if (st.DerivedRosters != null)
                foreach (FleetRoster r in st.DerivedRosters)
                    if (r != null && r.Id != null) duty[r.Id] = r.Duty;
            var byDps = new Dictionary<string, double>(StringComparer.Ordinal);
            var nestDps = new Dictionary<string, double>(StringComparer.Ordinal);
            int armed = 0, guard = 0, raid = 0, free = 0, other = 0, drawable = 0;
            double guardDps = 0, drawableDps = 0;
            foreach (Hull h in st.Hulls)
            {
                if (h == null || h.PrefabId == null) continue;
                double dps;
                if (!byDps.TryGetValue(h.PrefabId, out dps))
                    byDps[h.PrefabId] = dps = ShipPool.TotalDps(catalogue.WeaponBands(h.PrefabId));
                if (dps <= 0) continue;
                armed++;
                string d = null;
                if (h.RosterId != null) duty.TryGetValue(h.RosterId, out d);
                bool parked = h.State == HullState.Parked;
                if (h.RosterId == null)
                {
                    free++;
                    if (parked) { drawable++; drawableDps += dps; }
                }
                else if (string.Equals(d, RosterDuty.Guard, StringComparison.Ordinal))
                {
                    guard++;
                    guardDps += dps;
                    double x;
                    nestDps.TryGetValue(h.RosterId, out x);
                    nestDps[h.RosterId] = x + dps;
                }
                else if (string.Equals(d, RosterDuty.Raid, StringComparison.Ordinal))
                {
                    raid++;
                    if (parked) { drawable++; drawableDps += dps; }
                }
                else other++;
            }
            CultureInfo inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            RaidRosterSizing rs = st.RaidSizing;
            long raidWanted = 0;
            if (rs != null && st.DerivedRosters != null)
                foreach (FleetRoster r in st.DerivedRosters)
                    if (r != null && r.Slots != null && string.Equals(r.Duty, RosterDuty.Raid, StringComparison.Ordinal))
                    {
                        foreach (FleetRosterSlot slot in r.Slots)
                            if (slot != null && slot.Count > 0) raidWanted += (long)slot.Count * r.Squadrons;
                        break;
                    }
            if (rs != null && raidWanted == 0)
            {
                FleetRoster t = RaidTemplate(st.DerivedRostersFrom);
                if (t != null && t.Slots != null)
                    foreach (FleetRosterSlot slot in t.Slots)
                        if (slot != null && slot.Count > 0) raidWanted += (long)slot.Count * rs.Squadrons;
            }
            sb.Append("armed=").Append(armed.ToString(inv))
              .Append(" guard=").Append(guard.ToString(inv))
              .Append(" raid=").Append(raid.ToString(inv))
              .Append(" free=").Append(free.ToString(inv))
              .Append(" other=").Append(other.ToString(inv))
              .Append(" drawable=").Append(drawable.ToString(inv))
              .Append(" guard_dps=").Append(Math.Round(guardDps).ToString("0", inv))
              .Append(" drawable_dps=").Append(Math.Round(drawableDps).ToString("0", inv));
            if (rs != null)
                sb.Append(" raid_wanted=").Append(rs.Squadrons.ToString(inv))
                  .Append(" raid_floor=").Append(rs.FloorSquadrons.ToString(inv))
                  .Append(" raid_sq_dps=").Append(Math.Round(rs.SquadronDps).ToString("0", inv))
                  .Append(" raid_hulls=").Append(raid.ToString(inv)).Append('/').Append(raidWanted.ToString(inv))
                  .Append(" raid_need_dps=").Append(rs.Least != null ? Math.Round(RaidShortfall.RosterNeedDps(rs.Least)).ToString("0", inv) : "0")
                  .Append(" refused_weak=").Append(st.RaidRefusedWeak.ToString(inv))
                  .Append(" refused_busy=").Append(st.RaidRefusedBusy.ToString(inv))
                  .Append(" raid_held=").Append(rs.Held ? "1" : "0")
                  .Append(" raid_reserve_bound=").Append(rs.ReserveBound.ToString(inv))
                  .Append(" raid_held_dps=").Append(Math.Round(rs.HeldDps).ToString("0", inv))
                  .Append(" refused_placement=").Append(st.RaidRefusedPlacement.ToString(inv));
            sb.Append(" nests=");
            var keys = new List<string>(st.NestGuards.Keys);
            keys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                FleetRoster r = st.NestGuards[keys[i]];
                NestGuardSizing s;
                st.NestGuardSizes.TryGetValue(keys[i], out s);
                double x;
                nestDps.TryGetValue(r.Id ?? "", out x);
                if (i > 0) sb.Append(',');
                sb.Append(keys[i].Replace(' ', '_'))
                  .Append(':').Append((s != null ? s.Nodes : 0).ToString(inv))
                  .Append(':').Append(r.Squadrons.ToString(inv))
                  .Append(':').Append((s != null ? s.FloorSquadrons : 0).ToString(inv))
                  .Append(':').Append(Math.Round(x).ToString("0", inv));
            }
            return sb.ToString();
        }

        /// <summary>Rebuilds <see cref="FactionState.PlannedDoctrine"/> from the faction's rosters and
        /// writes <c>FLEET_PLAN</c> when the plan changes. A player's rosters are the player's whole fleet
        /// plan. <paramref name="catalogue"/> tells a swap between versions of one design from one between two
        /// designs (<see cref="RosterSwap.Effective"/>).</summary>
        public static void Refresh(FactionState st, FactionTuning tuning, List<string> log, IPrefabCatalogue catalogue = null)
        {
            if (st == null) return;
            List<FleetRoster> rosters = ActiveRosters(st, tuning);
            if (rosters != null && st.IsPlayerFaction) rosters = ByPriority(rosters);
            List<DoctrineLine> planned = Plan(RosterSwap.Effective(st, rosters, catalogue), st.PlannedDoctrine, st.IsPlayerFaction);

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

    /// <summary>How <see cref="FleetPlanner.DeriveRosters"/> sized a faction's raid roster this pass.</summary>
    public sealed class RaidRosterSizing
    {
        /// <summary>The template's squadrons.</summary>
        public int FloorSquadrons;
        /// <summary>The squadrons the roster keeps.</summary>
        public int Squadrons;
        /// <summary>One template squadron's catalogue DPS.</summary>
        public double SquadronDps;
        /// <summary>The least demanding shortfall in memory, which set the size; null when none.</summary>
        public RaidShortfallRecord Least;
        /// <summary>Shortfalls inside the memory window.</summary>
        public int Shortfalls;
        /// <summary>The size is kept below what the least demanding record asks, because no refusal since the size
        /// was set is newer than the one it took in: only a fresh refusal raises it.</summary>
        public bool Held;
        /// <summary>Records the attack reserve would refuse even at their own size, which set nothing.</summary>
        public int ReserveBound;
        /// <summary>The catalogue DPS of every hull the raid roster holds, wherever it is: what the roster fields at
        /// its present strength (<see cref="RaidShortfall.Placement"/>). Counted again once hulls are shared out
        /// (<see cref="FleetPlanner.CountRaidHeld"/>).</summary>
        public double HeldDps;
        /// <summary>The sized Raid roster's id.</summary>
        public string RosterId;
    }

    /// <summary>How a nest's Guard instance was sized this pass (<see cref="FactionState.NestGuardSizes"/>).
    /// Not persisted.</summary>
    public sealed class NestGuardSizing
    {
        /// <summary>The faction's nodes in the nest.</summary>
        public int Nodes;
        /// <summary>The squadrons the template and estate floors alone give, with no threat.</summary>
        public int FloorSquadrons;
    }
}
