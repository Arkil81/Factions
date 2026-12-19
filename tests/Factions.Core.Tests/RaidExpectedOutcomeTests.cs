using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A station raid the attacker expects to lose is not launched (FAC-694).
    ///
    /// <para>Test server 2026-12-17: FCTM's raid 42C0AA flew to IGSL's N353 with 33 hulls and
    /// 60,982 Dps against a defence priced at 584k, and 15D4B6 to N042 with 35 hulls and 74,480 against
    /// 638k. The commit gate (<see cref="CombatStrength.Survives(IReadOnlyList{WeaponBand},SpatialNode,FactionTuning,double,double,DuelMatchup)"/>)
    /// admitted both because, on the bad roll it reads, the squadron breaks off after the first turn
    /// instead of being destroyed: a defence that kites at 2,000 m deals 80 to 100 per cent of the
    /// squadron's margin-scaled HP in that turn, which leaves it below its break-off fraction with HP
    /// still in hand. That is a loss either way. They lost 2 of 33 with every survivor at 25 per cent,
    /// and 30 of 35.</para>
    ///
    /// <para>The fixtures are those two raids: the squadrons as they flew, the defenders' real bands
    /// (catalogue rows), FCTM's and IGSL's default stances (factorum brawls and stays to 20 per cent,
    /// mercantile kites), and an IGSL depot whose 2,000 m guns land the first turn inside that
    /// window.</para></summary>
    public class RaidExpectedOutcomeTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 17, 4, 24, 0, DateTimeKind.Utc);

        internal sealed class LiveBands : IPrefabCatalogue
        {
            private static readonly Dictionary<string, WeaponBand[]> Bands = new Dictionary<string, WeaponBand[]>
            {
                { "DS_FactorumCorvette", new[] { B(1575, 800), B(150, 2000) } },
                { "DS_Factorum_RailDrone", new[] { B(2286, 1400) } },
                { "FactorumScout", new[] { B(1488, 800) } },
                { "Nagamaki", new[] { B(9419, 800), B(14667, 1400) } },
                { "Wakizashi", new[] { B(11688, 800), B(1333, 1400) } },
                { "Alsvidr", new[] { B(33757, 2000), B(14819, 800) } },
            };
            private static WeaponBand B(float dps, float r) { return new WeaponBand { Dps = dps, RangeM = r }; }
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                WeaponBand[] b; return Bands.TryGetValue(prefabId, out b) ? b : new WeaponBand[0];
            }
            public string GridSize(string prefabId) { return prefabId == "DS_FactorumCorvette" ? "Large" : "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint)
            {
                return role == "Raid" ? new List<string>(Bands.Keys) : new List<string>();
            }
            /// <summary>Combat acceleration as the test server's snapshot read it: FCTM's slowest hull
            /// 2.9 m/s², IGSL's Guards 6.5, so IGSL sets the range when it kites.</summary>
            public static double AccelOf(string prefabId) { return prefabId.Contains("Factorum") ? 2.9 : 6.5; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                var band = new ThrustBand
                {
                    ThrusterType = "Hydrogen", ForceMagnitudeN = (float)(AccelOf(prefabId) * 1000),
                    MinPlanetaryInfluence = 0, MaxPlanetaryInfluence = 1,
                    EffectivenessAtMinInfluence = 1, EffectivenessAtMaxInfluence = 1,
                };
                var all = new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
                foreach (ThrustDirection d in (ThrustDirection[])Enum.GetValues(typeof(ThrustDirection))) all[d] = new[] { band };
                return all;
            }
            public double DryMassKg(string prefabId) { return 1000; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        /// <summary>42C0AA: 16 corvettes, 12 rail drones and 4 scouts against four Alsvidr and sixteen
        /// Nagamaki a kilometre from the target. Refused, and the line says why: the gate's own duel at the
        /// mean roll has it destroyed. A squadron the old rule refused reads <c>destroyed_on_bad_roll</c>,
        /// so <c>expected=destroyed</c> is also the proof that the old gate admitted this one: on the bad
        /// roll it reads, the 2,000 m turn leaves it below its break-off fraction with HP in hand.</summary>
        [Fact]
        public void TheRaidOnN353_IsRefused_AsAnExpectedLoss()
        {
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = Raid(out st, out owner, out origin, out target, alsvidr: 4, nagamaki: 16);
            Squadron(origin, corvettes: 16, drones: 12, scouts: 4);

            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);

            Assert.Empty(st.PendingFleets);
            Assert.DoesNotContain(log, l => l.Contains("FLEET_DISPATCH"));
            Assert.Contains(log, l => l.StartsWith("A RAID_REFUSED") && l.Contains("haveDps=60984") && l.Contains("expected=destroyed") && !l.Contains("bad_roll"));
            Assert.Equal(16, origin.ShipStock["DS_FactorumCorvette"]);      // handed back
        }

        /// <summary>The expected-to-win rule is the NPC's: a player who orders the N353 raid gets it, under the
        /// survival rule alone, and the same order by an NPC is refused.</summary>
        [Fact]
        public void APlayerOrderedRaidOfTheN353Shape_StillLaunches_AndAnNpcsIsRefused()
        {
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = Raid(out st, out owner, out origin, out target, alsvidr: 4, nagamaki: 16, player: true);
            Squadron(origin, corvettes: 16, drones: 12, scouts: 4);
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            Assert.Single(st.PendingFleets);
            Assert.DoesNotContain(log, l => l.Contains("RAID_REFUSED"));
            // The line that shows the player kept the survival rule: the NPC rule would have refused this order.
            Assert.Contains(log, l => l.StartsWith("A PLAYER_RAID_COMMIT kind=Raid targetNode=MARK targetTag=B ")
                                      && l.EndsWith(" gate=survives npc_gate=refuse"));

            WorldModel npcWorld = Raid(out st, out owner, out origin, out target, alsvidr: 4, nagamaki: 16);
            Squadron(origin, corvettes: 16, drones: 12, scouts: 4);
            var npcLog = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, npcWorld, npcWorld.Tuning, npcLog);
            Assert.Empty(st.PendingFleets);
            Assert.Contains(npcLog, l => l.StartsWith("A RAID_REFUSED") && l.Contains("expected=destroyed"));
            Assert.DoesNotContain(npcLog, l => l.Contains("PLAYER_RAID_COMMIT"));
        }

        /// <summary>15D4B6: 7 corvettes, 26 rail drones and 2 scouts against five Alsvidr and sixteen
        /// Nagamaki.</summary>
        [Fact]
        public void TheRaidOnN042_IsRefused_AsAnExpectedLoss()
        {
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = Raid(out st, out owner, out origin, out target, alsvidr: 5, nagamaki: 16);
            Squadron(origin, corvettes: 7, drones: 26, scouts: 2);

            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);

            Assert.Empty(st.PendingFleets);
            Assert.Contains(log, l => l.StartsWith("A RAID_REFUSED") && l.Contains("haveDps=74487") && l.Contains("expected=destroyed") && !l.Contains("bad_roll"));
        }

        /// <summary>The control the two refusals need: the same squadron against a defence it beats
        /// still flies. Without it the tests above pass on a gate that refuses every raid.</summary>
        [Fact]
        public void AWinnableRaid_StillLaunches()
        {
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = Raid(out st, out owner, out origin, out target, alsvidr: 0, nagamaki: 1);
            Squadron(origin, corvettes: 16, drones: 12, scouts: 4);

            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);

            Assert.Single(st.PendingFleets);
            Assert.DoesNotContain(log, l => l.Contains("RAID_REFUSED"));
        }

        /// <summary>It gathers enough or does not go: with a pool deep enough, the raid on the N353
        /// defence flies, sized past the refused 61k to a squadron the gate's own duel says wins.</summary>
        [Fact]
        public void WithADeepEnoughPool_TheRaidIsSizedToWin()
        {
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = Raid(out st, out owner, out origin, out target, alsvidr: 4, nagamaki: 16);
            Squadron(origin, corvettes: 16, drones: 600, scouts: 4);

            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);

            PendingFleetAction raid = Assert.Single(st.PendingFleets);
            List<string> response = FleetManager.ProjectedGuardResponse(world, world.Tuning, target, null);
            List<WeaponBand> defence = CombatStrength.NodeDefenceBands(target, world.PrefabCatalogue, world.Tuning, null);
            foreach (string h in response) defence.AddRange(world.PrefabCatalogue.WeaponBands(h));
            DuelMatchup m = FleetManager.RaidMatchup(world, new List<FactionState> { st, owner }, target, raid, st, world.Tuning, response);
            double have = ShipPool.TotalDps(raid.WeaponBands);
            Assert.True(have > 60984);
            Assert.True(CombatStrength.Prevails(defence, target, world.Tuning, have, m));
        }

        /// <summary>A probe is unchanged: a target with nothing standing and nothing to send is not
        /// sized against at all, and one hull goes.</summary>
        [Fact]
        public void AProbeOfAnUndefendedNode_StillFlies()
        {
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = Raid(out st, out owner, out origin, out target, alsvidr: 0, nagamaki: 0);
            Squadron(origin, corvettes: 0, drones: 3, scouts: 0);

            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);

            Assert.Single(st.PendingFleets);
            Assert.DoesNotContain(log, l => l.Contains("RAID_REFUSED"));
        }

        /// <summary>The rule itself, at the gate: the 42C0AA duel survives a bad roll (the old rule)
        /// and does not prevail on the mean one (the narrowing).</summary>
        [Fact]
        public void TheN353Duel_SurvivesButDoesNotPrevail()
        {
            FactionTuning t = TestSupport.World().Tuning;
            var cat = new LiveBands();
            List<WeaponBand> attack = Bands(cat, "DS_FactorumCorvette", 16, "DS_Factorum_RailDrone", 12, "FactorumScout", 4);
            List<WeaponBand> defence = Bands(cat, "Alsvidr", 4, "Nagamaki", 16);
            var m = new DuelMatchup
            {
                AttackerBands = attack,
                Attacker = TacticChoice.For(new FactionState { PersonalityId = "factorum" }, 2.9),
                Defender = TacticChoice.For(new FactionState { PersonalityId = "mercantile" }, 6.5),
            };
            var node = new SpatialNode();
            double have = ShipPool.TotalDps(attack);

            Assert.True(CombatStrength.Survives(defence, node, t, have, t.RaidSurvivalMargin, m));
            Assert.False(CombatStrength.Prevails(defence, node, t, have, m));
            Assert.False(CombatStrength.RaidCommits(defence, node, t, have, t.RaidSurvivalMargin, m));
            // At the mean roll it keeps 22 per cent after the 2,000 m turn, above factorum's 20, closes to
            // point blank and is destroyed; the bad roll the old rule reads drops it below 20 first.
            Assert.Equal("destroyed", CombatStrength.ExpectedOutcome(
                CombatStrength.ExpectedDuel(defence, node, t, have, m).Value, defence, node, t));

            double need = CombatStrength.CommitDps(defence, node, t, have, t.RaidSurvivalMargin, m);
            Assert.True(CombatStrength.RaidCommits(defence, node, t, need, t.RaidSurvivalMargin, m));
            Assert.False(CombatStrength.RaidCommits(defence, node, t, need * 0.99, t.RaidSurvivalMargin, m));
        }

        internal static List<WeaponBand> Bands(IPrefabCatalogue cat, params object[] pairs)
        {
            var bands = new List<WeaponBand>();
            for (int i = 0; i < pairs.Length; i += 2)
                for (int k = 0; k < (int)pairs[i + 1]; k++) bands.AddRange(cat.WeaponBands((string)pairs[i]));
            return bands;
        }

        internal static void Squadron(SpatialNode origin, int corvettes, int drones, int scouts)
        {
            if (corvettes > 0) origin.ShipStock["DS_FactorumCorvette"] = corvettes;
            if (drones > 0) origin.ShipStock["DS_Factorum_RailDrone"] = drones;
            if (scouts > 0) origin.ShipStock["FactorumScout"] = scouts;
        }

        /// <summary>FCTM-like "A" (factorum) with a standing raid campaign on IGSL-like "B"'s MARK
        /// (mercantile, no turrets), whose depot a kilometre away holds the Guards the marshal would
        /// sail.</summary>
        internal static WorldModel Raid(out FactionState st, out FactionState owner, out SpatialNode origin,
                                       out SpatialNode target, int alsvidr, int nagamaki, bool player = false, bool met = true)
        {
            WorldModel world = TestSupport.World();
            world.Tuning.NpcAttackStrengthShare = 0;   // the attack reserve is ActiveWarTests'
            world.UtcNow = T0;
            world.PrefabCatalogue = new LiveBands();
            world.SetTreasury("A", 10_000_000);
            world.SetTreasury("B", 1_000_000_000);

            origin = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "HOME");
            origin.OwnerFactionTag = "A"; origin.HoldStrength = 1.0; origin.StableStationId = 1; origin.Radius = 40;
            target = world.Graph.Add(new Vec3(4000, 0, 0), 0.6, "MARK");
            target.OwnerFactionTag = "B"; target.HoldStrength = 1.0; target.Radius = 40;
            SpatialNode depot = world.Graph.Add(new Vec3(4000, 1, 0), 0.6, "DEPOT");
            depot.OwnerFactionTag = "B"; depot.HoldStrength = 1.0; depot.Radius = 40;
            if (alsvidr > 0) depot.ShipStock["Alsvidr"] = alsvidr;
            if (nagamaki > 0) depot.ShipStock["Nagamaki"] = nagamaki;

            st = new FactionState { Tag = "A", RngSeed = 1, PersonalityId = "factorum", IsPlayerFaction = player };
            owner = new FactionState { Tag = "B", RngSeed = 2, PersonalityId = "mercantile" };
            var focus = new CampaignFocus
            {
                Id = "raid:MARK", CenterNodeId = "HOME",
                SetAtUtc = T0, ExpiresAtUtc = T0.AddHours(2), PlayerIssued = player,
            };
            focus.RegionMembers.Add("HOME");
            var objective = new CampaignObjective
            {
                Kind = CampaignObjectiveKind.Terrorise,
                Cause = CampaignCause.Grudge,
                TargetNodeId = "MARK",
            };
            objective.Candidates.Add("MARK");
            focus.Objectives.Add(objective);
            st.CampaignFoci.Add(focus);
            // An NPC prices the owner's response from what it has met (FAC-696): here, the depot's whole
            // stock answering an earlier raid an hour ago, as IGSL's Guards had answered FCTM's.
            if (!player && met)
            {
                var hulls = new List<string>();
                for (int i = 0; i < alsvidr; i++) hulls.Add("Alsvidr");
                for (int i = 0; i < nagamaki; i++) hulls.Add("Nagamaki");
                double dps = 0;
                foreach (string h in hulls) dps += ShipPool.TotalDps(world.PrefabCatalogue.WeaponBands(h));
                PartnerGuardMemory.Note(st, "EARLIER", "B", "B", hulls, dps, T0.AddHours(-1), world.Tuning);
            }
            return world;
        }
    }
}
