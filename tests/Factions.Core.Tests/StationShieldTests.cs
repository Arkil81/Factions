using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// FAC-563: a player faction's station has a shield against NPC raid fire. While it stands the
    /// zone stays up and a raid's resolutions take nothing; once raid fire empties it the zone drops
    /// and the raid lands as before. An NPC faction's station is unchanged.
    /// </summary>
    public class StationShieldTests
    {
        private sealed class FixedRandom : IRandom
        {
            private readonly double _v;
            public FixedRandom(double v) { _v = v; }
            public double NextDouble() { return _v; }
        }

        private static IRandom NoJitter() => new FixedRandom(0.5);

        private static SpatialNode AddNode(WorldModel w, string id, string owner, Vec3 pos, double hold)
        {
            SpatialNode n = w.Graph.Add(pos, 0.6, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = hold;
            n.Radius = 40;
            return n;
        }

        /// <summary>RVN raids MERC1, which carries a station. <paramref name="raidDps"/> is the raid's
        /// nominal fire, which an unwatched station's shield is charged from.</summary>
        private static FactionState DispatchRaid(WorldModel w, bool victimIsPlayer, double raidDps,
                                                 out List<FactionState> states, out SpatialNode target,
                                                 ActionKind kind = ActionKind.Raid)
        {
            w.Tuning.ContestedHoldGainSuppressedSeconds = 0;
            AddNode(w, "RVN1", "RVN", new Vec3(0, 0, 0), 0.8);
            target = AddNode(w, "MERC1", "MERC", new Vec3(100, 0, 0), 1.0);
            target.StableStationId = 4242;
            var raider = new FactionState { Tag = "RVN", RngSeed = 1 };
            var victim = new FactionState { Tag = "MERC", RngSeed = 1, IsPlayerFaction = victimIsPlayer };
            states = new List<FactionState> { raider, victim };
            raider.PendingFleets.Add(PendingFleetResolver.CreatePending(
                kind, "RVN", new FactionIntent { Kind = kind, TargetNodeId = "MERC1", Cost = 0 },
                w, w.Tuning, immediate: false));
            PendingFleetAction f = raider.PendingFleets[0];
            f.WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = (float)raidDps, RangeM = 800 } };
            raider.PendingFleets[0] = f;
            return raider;
        }

        /// <summary>Arrives, then runs every dwell. Returns the hold after each resolution.</summary>
        private static List<double> RunSiege(WorldModel w, List<FactionState> states, FactionState raider,
                                             SpatialNode target, List<string> log)
        {
            w.UtcNow = raider.PendingFleets[0].EstimatedArrivalUtc;
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, NoJitter(), log, null);
            var holds = new List<double>();
            int guard = 0;
            while (raider.PendingFleets.Count > 0 && raider.PendingFleets[0].CurrentStopKind == FleetStopKind.Engage
                   && guard++ < 16)
            {
                w.UtcNow = raider.PendingFleets[0].EstimatedArrivalUtc;
                PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, NoJitter(), log, null);
                holds.Add(target.HoldStrength);
            }
            return holds;
        }

        // ---- the gate ---------------------------------------------------------------------------

        [Fact]
        public void AShieldThatHolds_TakesEveryDwell_AndTheNodeKeepsItsHold()
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            // 10k DPS: 0.81M a dwell into the shield against 1.25M of regeneration. It never breaks.
            FactionState raider = DispatchRaid(w, true, 10000, out states, out target);
            var log = new List<string>();

            List<double> holds = RunSiege(w, states, raider, target, log);

            Assert.Equal(w.Tuning.RaidSiegeCycles, holds.Count);
            Assert.All(holds, h => Assert.Equal(1.0, h));
            string all = string.Join("\n", log);
            Assert.Equal(w.Tuning.RaidSiegeCycles, log.Count(l => l.StartsWith("RAID_RESOLVED") && l.Contains("shield_holds")));
            Assert.DoesNotContain("loot=", all);
            Assert.Equal(default(DateTime), target.SafeZoneDownUntilUtc);
            Assert.True(PlayerSiege.ZoneShouldBeEnabled(target, w.UtcNow));
            Assert.Empty(w.Incidents.Where(i => i.Victim == "MERC"));
        }

        [Fact]
        public void AShieldThatBreaks_LetsTheRaidLand()
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            // 200k DPS: 16.2M into the shield in one dwell, more than the 15M pool.
            FactionState raider = DispatchRaid(w, true, 200000, out states, out target);
            var log = new List<string>();

            List<double> holds = RunSiege(w, states, raider, target, log);

            Assert.True(holds[0] < 1.0, "the dwell that broke the shield must land, hold read " + holds[0]);
            Assert.Contains(log, l => l.StartsWith("SHIELD_BROKEN") && l.Contains("MERC1"));
            Assert.DoesNotContain(log, l => l.Contains("shield_holds"));
            Assert.False(PlayerSiege.ZoneShouldBeEnabled(target, w.UtcNow));
        }

        [Fact]
        public void AMidSizedRaid_BreaksTheShieldOnALaterDwell_AndLandsFromThen()
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            // 114k DPS, FAC-563's Srr raid: 9.2M a dwell. Holds the first, breaks on the second.
            FactionState raider = DispatchRaid(w, true, 113684, out states, out target);
            var log = new List<string>();

            List<double> holds = RunSiege(w, states, raider, target, log);

            Assert.Equal(1.0, holds[0]);
            Assert.True(holds[1] < 1.0, "the second dwell must land once the shield is down, hold read " + holds[1]);
            Assert.Single(log.Where(l => l.Contains("shield_holds")));
        }

        [Fact]
        public void AnNpcStation_HasNoShield_AndItsFirstDwellLandsAsBefore()
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            FactionState raider = DispatchRaid(w, false, 10000, out states, out target);
            var log = new List<string>();

            List<double> holds = RunSiege(w, states, raider, target, log);

            Assert.True(holds[0] < 1.0);
            Assert.DoesNotContain(log, l => l.Contains("shield_holds"));
            Assert.Equal(0.0, target.ZoneShieldPool);
            // Core cannot tell an NPC owner at engage time and queues one engaged notice, which the
            // host drops; nothing else is said about a shield that does not exist.
            Assert.True(w.PendingShieldNotices.Count(x => x.Kind == ShieldNoticeKind.Engaged) <= 1);
            Assert.DoesNotContain(w.PendingShieldNotices, x => x.Kind != ShieldNoticeKind.Engaged);
        }

        [Fact]
        public void ShieldTunedOff_PutsAPlayerStationBackOnTheOldRule()
        {
            WorldModel w = TestSupport.World();
            w.Tuning.RaidZonePlayerShieldPool = 0;
            List<FactionState> states; SpatialNode target;
            FactionState raider = DispatchRaid(w, true, 10000, out states, out target);
            var log = new List<string>();

            List<double> holds = RunSiege(w, states, raider, target, log);

            Assert.True(holds[0] < 1.0);
            Assert.True(target.SafeZoneDownUntilUtc > default(DateTime), "the landing knocks the zone down as before");
        }

        [Fact]
        public void AConquest_IsHeldByTheShieldToo()
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            FactionState raider = DispatchRaid(w, true, 10000, out states, out target, ActionKind.Conquer);
            var log = new List<string>();

            RunSiege(w, states, raider, target, log);

            Assert.Equal("MERC", target.OwnerFactionTag);
            Assert.Equal(1.0, target.HoldStrength);
            Assert.Contains(log, l => l.StartsWith("CONQUER_RESOLVED") && l.Contains("shield_holds"));
        }

        // ---- the owner gap (FAC-591) ------------------------------------------------------------

        [Theory]
        [InlineData(ActionKind.Raid)]
        [InlineData(ActionKind.Conquer)]
        public void ADwellTheShieldHeld_StartsTheOwnerGap(ActionKind kind)
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            FactionState raider = DispatchRaid(w, true, 10000, out states, out target, kind);
            var log = new List<string>();

            RunSiege(w, states, raider, target, log);

            Assert.Contains(log, l => l.Contains("shield_holds"));
            Assert.DoesNotContain(log, l => l.StartsWith("SHIELD_BROKEN"));
            FactionState victim = states.Single(s => s.Tag == "MERC");
            Assert.Equal(w.UtcNow, victim.LastNodeAttackLandedUtc);
            Assert.Equal("owner_gap", NodeRaidGuard.Refusal(raider, target, ActionKind.Raid, states, w.UtcNow, w.Tuning));
            Assert.Equal("owner_gap", NodeRaidGuard.Refusal(raider, target, ActionKind.Raid, states,
                w.UtcNow.AddMinutes(w.Tuning.NodeRaidOwnerGapMinutes - 1), w.Tuning));
            Assert.Null(NodeRaidGuard.Refusal(raider, target, ActionKind.Raid, states,
                w.UtcNow.AddMinutes(w.Tuning.NodeRaidOwnerGapMinutes + 1), w.Tuning));
        }

        [Fact]
        public void ARetaliationTheShieldHeld_StartsNoOwnerGap()
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            FactionState raider = DispatchRaid(w, true, 10000, out states, out target, ActionKind.Retaliate);
            var log = new List<string>();

            RunSiege(w, states, raider, target, log);

            Assert.Contains(log, l => l.Contains("shield_holds"));
            Assert.Equal(default(DateTime), states.Single(s => s.Tag == "MERC").LastNodeAttackLandedUtc);
        }

        [Fact]
        public void AWatchedStation_IsNotChargedAtResolution_TheHostChargesItsZone()
        {
            WorldModel w = TestSupport.World();
            w.StationWeaponReading = id => 0.0;          // the station grid is in the world
            List<FactionState> states; SpatialNode target;
            FactionState raider = DispatchRaid(w, true, 200000, out states, out target);
            var log = new List<string>();

            // First dwell: no fire measured, nothing charged, the shield holds.
            w.UtcNow = raider.PendingFleets[0].EstimatedArrivalUtc;
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, NoJitter(), log, null);
            w.UtcNow = raider.PendingFleets[0].EstimatedArrivalUtc;
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, NoJitter(), log, null);
            Assert.Equal(1.0, target.HoldStrength);
            Assert.Equal(1.0, PlayerSiege.IntegrityFraction(target, w.Tuning, w.UtcNow));

            // The host's zone fire empties it over the next dwell, as FlushRaidZoneDamage does.
            DateTime dwellEnd = raider.PendingFleets[0].EstimatedArrivalUtc;
            Assert.True(StationShield.Arm(target, w.Tuning));
            PlayerSiege.AbsorbZoneDamage(target, w.Tuning, w.UtcNow, 1000, "RVN");
            PlayerSiege.SiegeStep step = PlayerSiege.AbsorbZoneDamage(target, w.Tuning, dwellEnd, 2e7, "RVN");
            Assert.True(step.Breached);

            w.UtcNow = dwellEnd;
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, NoJitter(), log, null);
            Assert.True(target.HoldStrength < 1.0, "the dwell after the breach must land");
        }

        // ---- the pool ---------------------------------------------------------------------------

        [Fact]
        public void AnArmedNode_RunsOnTheShieldsPoolAndClock_AndResetReturnsItToTheZones()
        {
            FactionTuning t = TestSupport.Tuning();
            var n = new SpatialNode { StableStationId = 1 };
            var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            Assert.Equal(t.RaidZoneIntegrityPool, PlayerSiege.MaxIntegrity(n, t));

            Assert.True(StationShield.Arm(n, t));
            Assert.Equal(t.RaidZonePlayerShieldPool, PlayerSiege.MaxIntegrity(n, t));
            Assert.Equal(t.RaidZonePlayerShieldRegenSeconds, PlayerSiege.RegenSeconds(n, t));

            PlayerSiege.AbsorbZoneDamage(n, t, now, t.RaidZonePlayerShieldPool);   // emptied
            // A tenth of the regeneration time later, a tenth of the pool is back -- not all of it,
            // which is what the zone's 30 s clock would have done.
            double back = PlayerSiege.IntegrityOf(n, t, now.AddSeconds(t.RaidZonePlayerShieldRegenSeconds / 10));
            Assert.Equal(t.RaidZonePlayerShieldPool / 10, back, 0);

            PlayerSiege.Reset(n);
            Assert.Equal(0.0, n.ZoneShieldPool);
            Assert.Equal(t.RaidZoneIntegrityPool, PlayerSiege.MaxIntegrity(n, t));
        }

        [Fact]
        public void ASiegeAlreadyRunning_KeepsThePoolItBeganOn()
        {
            FactionTuning t = TestSupport.Tuning();
            var n = new SpatialNode { StableStationId = 1 };
            PlayerSiege.AbsorbZoneDamage(n, t, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 10);
            Assert.False(StationShield.Arm(n, t));
            Assert.Equal(t.RaidZoneIntegrityPool, PlayerSiege.MaxIntegrity(n, t));
        }

        [Fact]
        public void TheShieldPool_SurvivesARestart()
        {
            FactionTuning t = TestSupport.Tuning();
            var n = new SpatialNode { StableStationId = 1 };
            StationShield.Arm(n, t);
            PlayerSiege.AbsorbZoneDamage(n, t, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), 5e6);

            var back = new SpatialNode();
            SiegeDoc.From(n).ApplyTo(back);

            Assert.Equal(t.RaidZonePlayerShieldPool, back.ZoneShieldPool);
            Assert.Equal(n.ZoneIntegrity, back.ZoneIntegrity);
        }

        // ---- telling the owner ------------------------------------------------------------------

        [Fact]
        public void TheOwnerIsToldWhenTheRaidEngagesAndWhenItLeaves()
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            FactionState raider = DispatchRaid(w, true, 10000, out states, out target);

            RunSiege(w, states, raider, target, new List<string>());

            Assert.Single(w.PendingShieldNotices.Where(x => x.Kind == ShieldNoticeKind.Engaged));
            ShieldNotice ended = Assert.Single(w.PendingShieldNotices.Where(x => x.Kind == ShieldNoticeKind.Ended));
            Assert.False(ended.WasBroken);
            Assert.Equal("MERC", ended.OwnerTag);
            Assert.Contains("held", StationShield.NoticeText(ended));
            string engaged = StationShield.NoticeText(w.PendingShieldNotices.First(x => x.Kind == ShieldNoticeKind.Engaged));
            Assert.Contains("RVN", engaged);
            Assert.Contains("MERC1", engaged);
        }

        [Fact]
        public void TheOwnerIsToldWhenTheShieldBreaks()
        {
            WorldModel w = TestSupport.World();
            List<FactionState> states; SpatialNode target;
            FactionState raider = DispatchRaid(w, true, 200000, out states, out target);

            RunSiege(w, states, raider, target, new List<string>());

            Assert.Single(w.PendingShieldNotices.Where(x => x.Kind == ShieldNoticeKind.Broken));
        }
    }
}
