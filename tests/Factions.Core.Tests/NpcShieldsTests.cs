using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class NpcShieldsTests
    {
        private const string Gunship = "Gunship";
        private const string Skiff = "Skiff";   // 20 blocks: under the mod's minimum

        private sealed class FixedRandom : IRandom
        {
            private readonly double _v;
            public FixedRandom(double v) { _v = v; }
            public double NextDouble() { return _v; }
        }

        /// <summary>A gunship: 100 DPS at 2000 m, one small grid of 100 blocks and 100,000 integrity, so
        /// its shield has 5000 HP and soaks sqrt(2 x 10000 x 5000) = 10000, a tenth of its integrity.</summary>
        private sealed class ShieldCatalogue : IPrefabCatalogue, IHullIntegrityCatalogue
        {
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public double DrillYieldScore(string prefabId) { return 0; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 100000; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                if (prefabId == Gunship || prefabId == Skiff) return new[] { new WeaponBand { Dps = 100, RangeM = 2000 } };
                return new WeaponBand[0];
            }
            public bool TryHullIntegrity(string prefabId, out HullIntegrity integrity)
            {
                integrity = default(HullIntegrity);
                if (prefabId == Gunship)
                    integrity = new HullIntegrity { Total = 100000, LargestGrid = 100000, LargestGridBlocks = 100, LargestGridSmall = true };
                else if (prefabId == Skiff)
                    integrity = new HullIntegrity { Total = 100000, LargestGrid = 100000, LargestGridBlocks = 20, LargestGridSmall = true };
                else return false;
                return true;
            }
        }

        private static NeShieldsConfig On()
        {
            return new NeShieldsConfig { NpcShieldsEnabled = true, NpcShieldChance = 1, NpcShieldHpMultiplier = 1 };
        }

        // ---- the mod's arithmetic ---------------------------------------------------------------

        [Fact]
        public void MaxHp_IsIntegrityOverAHundredLargeAndOverTwentySmall()
        {
            Assert.Equal(10000, NpcShields.MaxHp(1000000, false, 1), 6);
            Assert.Equal(5000, NpcShields.MaxHp(100000, true, 1), 6);
            Assert.Equal(2500, NpcShields.MaxHp(100000, true, 0.5), 6);
        }

        [Theory]
        [InlineData(1000, 4472.136)]    // under base/2: sqrt(2 x 10000 x 1000)
        [InlineData(5000, 10000)]       // at base/2: the shield breaks just as overheat reaches capacity
        [InlineData(8000, 13000)]       // above: HP + base/2
        public void Soak_AtTheBaseCapacity(double hp, double expected)
        {
            Assert.Equal(expected, NpcShields.Soak(hp, 10000, 10000), 3);
        }

        [Fact]
        public void Soak_WithAScaledCapacity_IsContinuousAtEachPhase()
        {
            // Capacity 15000 (10000 blocks at the defaults): phase edges at 10000^2/30000 and that plus
            // (15000^3 - 10000^3) / (3 x 15000 x 10000).
            double l1 = 10000.0 * 10000 / 30000;
            double l2 = (15000.0 * 15000 * 15000 - 10000.0 * 10000 * 10000) / (3.0 * 15000 * 10000);
            Assert.Equal(10000, NpcShields.Soak(l1, 10000, 15000), 3);
            Assert.Equal(15000, NpcShields.Soak(l1 + l2, 10000, 15000), 3);
            Assert.True(NpcShields.Soak(l1 + l2 + 1000, 10000, 15000) > 15000);
        }

        [Fact]
        public void OverheatCapacity_ScalesLinearlyBetweenTheBlockCounts()
        {
            var c = new NeShieldsConfig();
            Assert.Equal(10000, c.OverheatCapacityFor(5000), 6);
            Assert.Equal(15000, c.OverheatCapacityFor(10000), 6);
            Assert.Equal(20000, c.OverheatCapacityFor(20000), 6);
        }

        [Fact]
        public void HullFraction_IsTheSoakOverTheWholeHull_AndZeroUnderTheMinimumBlocks()
        {
            var cat = new ShieldCatalogue();
            Assert.Equal(0.1, NpcShields.PrefabFraction(On(), cat, Gunship), 6);
            Assert.Equal(0, NpcShields.PrefabFraction(On(), cat, Skiff));
            Assert.Equal(0, NpcShields.PrefabFraction(On(), cat, "Unknown"));
        }

        [Fact]
        public void Shields_OnlyAnNpcFactionNotExcluded()
        {
            NeShieldsConfig c = On();
            Assert.True(NpcShields.Shields(c, new FactionState { Tag = "RVN" }));
            Assert.False(NpcShields.Shields(c, new FactionState { Tag = "RVN", IsPlayerFaction = true }));
            c.NpcShieldExcludeFactions = "MERC, RVN";
            Assert.False(NpcShields.Shields(c, new FactionState { Tag = "RVN" }));
            Assert.False(NpcShields.Shields(new NeShieldsConfig(), new FactionState { Tag = "SPRT" }));   // NPC shields off
        }

        [Fact]
        public void Pool_ScalesByTheChance()
        {
            NeShieldsConfig c = On();
            c.NpcShieldChance = 0.5;
            Assert.Equal(5, NpcShields.Pool(c, 100, 0.1), 6);
        }

        // ---- the duel ---------------------------------------------------------------------------

        private static List<WeaponBand> Bands(double dps)
        {
            return new List<WeaponBand> { new WeaponBand { Dps = (float)dps, RangeM = 2000 } };
        }

        [Fact]
        public void Duel_ShieldIsSpentBeforeCapacity_AndLeavesFirepowerWhole()
        {
            FactionTuning tuning = TestSupport.World().Tuning;
            ShipDuel.Result bare = ShipDuel.Fight(Bands(100), Bands(100), 0, tuning, new FixedRandom(0.5),
                null, null, false, default(DuelStance), default(DuelStance));
            var shields = new DuelShields { Defender = 1e9 };
            ShipDuel.Result shielded = ShipDuel.Fight(Bands(100), Bands(100), 0, tuning, new FixedRandom(0.5),
                null, null, false, default(DuelStance), default(DuelStance), shields);

            Assert.Equal(1.0, shielded.DefenderRatio, 6);                     // nothing reached its capacity
            Assert.Equal(bare.AttackerRatio, shielded.AttackerRatio, 6);      // it fired back as hard as before
            Assert.True(shields.Defender < 1e9);                              // the shield paid
            Assert.Contains("shields atk=0->0 def=1000000000->", shielded.TurnSummary);
        }

        [Fact]
        public void Duel_ShieldLeftCarriesIntoTheNextSegment()
        {
            FactionTuning tuning = TestSupport.World().Tuning;
            var shields = new DuelShields { Defender = 30 };
            ShipDuel.Fight(Bands(100), Bands(100), 0, tuning, new FixedRandom(0.5), null, null, false,
                default(DuelStance), default(DuelStance), 0, 1, 100, 100, 100, 100, shields);
            double afterOne = shields.Defender;
            Assert.True(afterOne < 30);
            ShipDuel.Fight(Bands(100), Bands(100), 0, tuning, new FixedRandom(0.5), null, null, false,
                default(DuelStance), default(DuelStance), 1, 2, 100, 100, 100, 100, shields);
            Assert.True(shields.Defender < afterOne || shields.Defender == 0);
        }

        // ---- a raid's duel in the world ---------------------------------------------------------

        private static List<string> RaidOnGuard(NeShieldsConfig shields, bool raiderIsPlayer)
        {
            WorldModel w = TestSupport.World();
            w.PrefabCatalogue = new ShieldCatalogue();
            w.NpcShields = shields;
            w.Tuning.CombatTurnFireSeconds = 30.0;
            foreach (string id in new[] { "MERC1", "RVN1" })
            {
                SpatialNode n = w.Graph.Add(new Vec3(0, 0, 0), 0.6, id);
                n.OwnerFactionTag = id.Substring(0, id.Length - 1);
                n.HoldStrength = 0.8;
                n.Radius = 40;
            }
            DateTime now = w.UtcNow;
            var stDefender = new FactionState { Tag = "MERC" };
            var stRaider = new FactionState { Tag = "RVN", IsPlayerFaction = raiderIsPlayer };
            stDefender.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "MERC", TargetNodeId = "MERC1",
                DepartedUtc = now.AddMinutes(-5), EstimatedArrivalUtc = now.AddMinutes(-5),
                Resolved = true, WeaponBands = Bands(1),
            });
            stRaider.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", TargetTag = "MERC", TargetNodeId = "MERC1",
                OriginNodeId = "RVN1", ReturnNodeId = "RVN1",
                OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(0, 0, 0),
                DepartedUtc = now, EstimatedArrivalUtc = now,
                ShipPrefabId = Gunship, ConvoySize = 1, FleetId = "RAID01",
                WeaponBands = Bands(100),
            });
            var log = new List<string>();
            PendingFleetResolver.ResolveArrivals(new List<FactionState> { stDefender, stRaider }, w, w.Tuning,
                new FixedRandom(0.5), log, null);
            return log;
        }

        [Fact]
        public void RaidDuel_AnNpcRaidersHullsBringTheirShield()
        {
            string log = string.Join("\n", RaidOnGuard(On(), false));
            Assert.Contains("shields atk=10->", log);   // 100 DPS x a tenth of the hull
        }

        [Fact]
        public void RaidDuel_NoShield_ForAPlayerFaction_OrWithNpcShieldsOff_OrWithoutTheMod()
        {
            Assert.DoesNotContain("shields atk=", string.Join("\n", RaidOnGuard(On(), true)));
            Assert.DoesNotContain("shields atk=", string.Join("\n", RaidOnGuard(new NeShieldsConfig(), false)));
            Assert.DoesNotContain("shields atk=", string.Join("\n", RaidOnGuard(null, false)));
        }

        // ---- persistence and the bench ------------------------------------------------------------

        [Fact]
        public void FightProgress_RoundTripsTheShieldLeft_AndOmitsNone()
        {
            var p = new FightProgress { AttackerBase = 10, DefenderBase = 10, Shields = new DuelShields { Attacker = 3, Defender = 0.5 } };
            FightProgress back = FightProgressDoc.To(FightProgressDoc.From(p));
            Assert.Equal(3, back.Shields.Attacker);
            Assert.Equal(0.5, back.Shields.Defender);
            Assert.Null(FightProgressDoc.To(FightProgressDoc.From(new FightProgress())).Shields);
        }

        [Fact]
        public void BenchDuel_ReportsBothSidesShields()
        {
            BenchDuelReport r = BenchScenario.Duel(new ShieldCatalogue(), new[] { Gunship }, new[] { Gunship, Skiff },
                0, TestSupport.World().Tuning, 3, 1, On());
            Assert.Equal(10, r.AttackerShield, 6);
            Assert.Equal(10, r.DefenderShield, 6);      // 200 DPS x 0.05: the skiff's half carries no shield
            Assert.Contains("atk_shield=10 def_shield=10", r.Format());
            Assert.Equal(0, BenchScenario.Duel(new ShieldCatalogue(), new[] { Gunship }, new[] { Gunship },
                0, TestSupport.World().Tuning, 3, 1).AttackerShield);
        }
    }
}
