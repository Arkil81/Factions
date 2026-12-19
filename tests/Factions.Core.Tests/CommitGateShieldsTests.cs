using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>FAC-678 slice 5: the commit gates price NE Shields' NPC shields the way the duel spends them,
    /// before capacity and without costing firepower.</summary>
    public class CommitGateShieldsTests
    {
        private static NeShieldsConfig On()
        {
            return new NeShieldsConfig { NpcShieldsEnabled = true, NpcShieldChance = 1, NpcShieldHpMultiplier = 1 };
        }

        /// <summary>A small grid of 100 blocks and 100,000 integrity: shield 5,000 HP, soak 10,000, a tenth of the hull.</summary>
        private static readonly HullIntegrity Tenth = new HullIntegrity
        {
            Total = 100000, LargestGrid = 100000, LargestGridBlocks = 100, LargestGridSmall = true,
        };

        /// <summary>A small grid of 100 integrity: shield 5 HP, but the cold overheat buffer soaks
        /// sqrt(2 x 10000 x 5) = 316, about 3.16 times the hull.</summary>
        private static readonly HullIntegrity Tiny = new HullIntegrity
        {
            Total = 100, LargestGrid = 100, LargestGridBlocks = 30, LargestGridSmall = true,
        };

        private static List<WeaponBand> Bands(double dps)
        {
            return new List<WeaponBand> { new WeaponBand { Dps = (float)dps, RangeM = 800 } };
        }

        // ---- the share ---------------------------------------------------------------------------

        [Fact]
        public void SideFraction_IsTheDpsWeightedPoolOverCapacity_AndZeroForAPlayerOrWithoutTheMod()
        {
            var cat = new ArmedCatalogue().Add("Gunship", 1000, "Small").Add("Hauler", 0, "Small").Add("Skiff", 1000, "Small");
            cat.Integrity["Gunship"] = Tenth;
            var npc = new FactionState { Tag = "RVN" };
            var hulls = new List<string> { "Gunship", "Skiff", "Hauler" };

            Assert.Equal(0.05, NpcShields.SideFraction(On(), cat, hulls, npc, null, 0, null), 6);
            Assert.Equal(0, NpcShields.SideFraction(On(), cat, hulls, new FactionState { Tag = "P", IsPlayerFaction = true }, null, 0, null));
            Assert.Equal(0, NpcShields.SideFraction(new NeShieldsConfig(), cat, hulls, npc, null, 0, null));
            Assert.Equal(0, NpcShields.SideFraction(null, cat, hulls, npc, null, 0, null));
        }

        [Fact]
        public void SideFraction_CountsTheStationWhenItsOwnerIsShielded()
        {
            var cat = new ArmedCatalogue().Add("Gunship", 1000, "Small").Add("Fortress", 0, "Large");
            cat.Integrity["Gunship"] = Tenth;
            cat.Integrity["Fortress"] = Tenth;
            var npc = new FactionState { Tag = "RVN" };
            var node = new SpatialNode { Id = "N1", StationPrefabId = "Fortress", StationWeapons = Bands(500) };
            var hulls = new List<string> { "Gunship" };

            // (1000 x 0.1 + (500 + 500) x 0.1) / (1000 + 500 + 500)
            Assert.Equal(0.1, NpcShields.SideFraction(On(), cat, hulls, npc, node, 500, npc), 6);
            // Station not shielded: its capacity still counts, its pool does not.
            Assert.Equal(0.05, NpcShields.SideFraction(On(), cat, hulls, npc, node, 500, null), 6);
        }

        // ---- the gates ---------------------------------------------------------------------------

        private static FactionTuning Tuning()
        {
            return TestSupport.World().Tuning;
        }

        private static DuelMatchup Matchup(double attackerShield, double defenderShield, double attackDps)
        {
            return new DuelMatchup
            {
                AttackerBands = Bands(attackDps),
                AttackerShieldFraction = attackerShield,
                DefenderShieldFraction = defenderShield,
            };
        }

        [Fact]
        public void Destroys_NeedsTheShieldOnTopOfTheHp()
        {
            FactionTuning t = Tuning();
            List<WeaponBand> defence = Bands(1000);
            double dealt = CombatStrength.DuelDamage(defence, null, t, Matchup(0, 0, 1000));
            double attackDps = dealt * 0.95;   // the defence deals a little more than the attacker's HP

            Assert.True(CombatStrength.Destroys(defence, null, t, attackDps, 1.0, Matchup(0, 0, attackDps)));
            Assert.False(CombatStrength.Destroys(defence, null, t, attackDps, 1.0, Matchup(0.1, 0, attackDps)));
            // The defender's own shield adds nothing to what it deals.
            Assert.True(CombatStrength.Destroys(defence, null, t, attackDps, 1.0, Matchup(0, 0.5, attackDps)));
        }

        [Fact]
        public void Survives_SpendsTheShieldBeforeTheHp()
        {
            FactionTuning t = Tuning();
            List<WeaponBand> defence = Bands(1000);
            double dealt = CombatStrength.DuelDamage(defence, null, t, Matchup(0, 0, 1000));
            double attackDps = dealt * 0.95;

            Assert.False(CombatStrength.Survives(defence, null, t, attackDps, 1.0, Matchup(0, 0, attackDps)));
            Assert.True(CombatStrength.Survives(defence, null, t, attackDps, 1.0, Matchup(0.1, 0, attackDps)));
            Assert.Equal(attackDps * 0.1 * 0.8, CombatStrength.ShieldDamage(attackDps, 0.8, Matchup(0.1, 0, attackDps)), 6);
            Assert.Equal(0, CombatStrength.ShieldDamage(attackDps, 0.8, null));
        }

        [Fact]
        public void ExpectedDuel_CarriesBothPools()
        {
            FactionTuning t = Tuning();
            List<WeaponBand> defence = Bands(1000);
            ShipDuel.Result bare = CombatStrength.ExpectedDuel(defence, null, t, 1000, Matchup(0, 0, 1000)).Value;
            ShipDuel.Result shielded = CombatStrength.ExpectedDuel(defence, null, t, 1000, Matchup(10, 10, 1000)).Value;

            Assert.True(shielded.AttackerRatio > bare.AttackerRatio);
            Assert.True(shielded.DefenderRatio > bare.DefenderRatio);
            Assert.Contains("shields atk=10000->", shielded.TurnSummary);
            Assert.DoesNotContain("shields", bare.TurnSummary);
        }

        // ---- through the fleet manager ------------------------------------------------------------

        private static List<string> RaidAt(double defenceDps, HullIntegrity? fighter, out FactionState st)
        {
            SpatialNode origin, target;
            WorldModel world = RaidCommitGateTests.Campaign(out origin, out target, out st, defenceDps: defenceDps);
            var cat = (ArmedCatalogue)world.PrefabCatalogue;
            if (fighter.HasValue) cat.Integrity["Fighter"] = fighter.Value;
            world.NpcShields = On();
            origin.ShipStock["Fighter"] = 1;
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st }, world, world.Tuning, log);
            return log;
        }

        /// <summary>RaidCommitGateTests' 2,400 station deals 840 in the first turn against the 800 that
        /// destroys a 1,000-DPS fighter, so the raid is refused. A shield that outlasts all three turns
        /// (3.16 x 1,000 x 0.8 = 2,530 against 2,520) sends it; the same world without one refuses.</summary>
        [Fact]
        public void ARaidItsShieldCarries_IsSent_AndWithoutItRefused()
        {
            FactionState st;
            List<string> bare = RaidAt(2400, null, out st);
            Assert.Contains(bare, l => l.Contains("RAID_REFUSED") && l.Contains("surviveDmg=800"));
            Assert.Empty(st.PendingFleets);

            List<string> shielded = RaidAt(2400, Tiny, out st);
            Assert.DoesNotContain(shielded, l => l.Contains("RAID_REFUSED"));
            Assert.NotEmpty(st.PendingFleets);
        }

        [Fact]
        public void ARefusalNamesTheShieldItPriced()
        {
            FactionState st;
            List<string> log = RaidAt(60000, Tenth, out st);
            string refused = log.Single(l => l.Contains("RAID_REFUSED"));
            Assert.Contains("surviveDmg=880", refused);          // 800 HP + 1,000 x 0.1 x 0.8
            Assert.Contains(" atkShield=0.100 defShield=0.000", refused);

            List<string> bare = RaidAt(60000, null, out st);
            Assert.DoesNotContain(bare, l => l.Contains("atkShield="));
        }

        /// <summary>A Guard that cannot win against a shielded raider says so with the shield in its bar.</summary>
        [Fact]
        public void AnOutgunnedGuard_PricesTheRaidersShield()
        {
            WorldModel w = TestSupport.World();
            w.SetTreasury("DEF", 500000);
            w.Tuning.GuardCost = 1000;
            w.Tuning.FleetSpeedKmPerMin = 1200.0;
            w.Tuning.GuardMaxIncomeFractionPerWindow = 0; w.Tuning.GuardBudgetFloor = 0;
            w.Tuning.StationDefensePower = 0;
            w.Tuning.GuardCommitRatio = 1.2;
            w.Tuning.GuardOverwhelmMargin = 1.2;
            w.Tuning.GuardMaxConvoysPerThreat = 1;
            var cat = new ArmedCatalogue().Add("Gunship", 100, "Small").Add("Raider", 5000, "Small");
            cat.Integrity["Raider"] = Tenth;
            w.PrefabCatalogue = cat;
            w.NpcShields = On();
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "HOME");
            home.OwnerFactionTag = "DEF"; home.HoldStrength = 0.9; home.Radius = 40;
            SpatialNode n2 = w.Graph.Add(new Vec3(10, 0, 0), 0.6, "N002");
            n2.OwnerFactionTag = "DEF"; n2.HoldStrength = 0.9; n2.Radius = 40;
            w.Graph.Connect("HOME", "N002");
            home.ShipStock["Gunship"] = 1;
            var defender = new FactionState { Tag = "DEF", RngSeed = 1 };
            var raider = new FactionState { Tag = "RVN", RngSeed = 1 };
            raider.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", TargetNodeId = "N002",
                OriginPosKm = new Vec3(500, 0, 0), TargetPosKm = new Vec3(10, 0, 0),
                DepartedUtc = w.UtcNow, EstimatedArrivalUtc = w.UtcNow.AddMinutes(30),
                FleetId = "RAIDN002", ShipPrefabId = "Raider", ConvoySize = 1,
                WeaponBands = Bands(5000), LastResolvedSegment = -1,
            });
            var log = new List<string>();
            new FleetManager().Tick(new[] { defender, raider }, w, w.Tuning, log);

            string outgunned = log.Single(l => l.Contains("GUARD_OUTGUNNED"));
            Assert.Contains(" atkShield=0.100", outgunned);
        }
    }
}
