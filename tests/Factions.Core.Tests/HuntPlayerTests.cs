using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>Slice 4b of FAC-617 (docs/fleet-doctrine-plan.md "4b Player ships"): the hunters take
    /// player ships, under seven guardrails and with a pay-for-passage hail. Every guardrail is paired
    /// with the case one fact away that must pass.</summary>
    [Collection(FeatureSwitchCollection.Name)]
    public class HuntPlayerTests : IDisposable
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        private const string Hunter = "SPRT";
        private const string Other = "FCTM";
        private const long Pilot = 77;
        private const long Grid = 7001;

        public HuntPlayerTests()
        {
            FeatureSwitch.Set(FeatureSwitch.FleetHunts, true);
            FeatureSwitch.Set(FeatureSwitch.PlayerHunts, true);
        }

        public void Dispose()
        {
            FeatureSwitch.Set(FeatureSwitch.FleetHunts, true);
            FeatureSwitch.Set(FeatureSwitch.PlayerHunts, true);
        }

        // ---- selection -----------------------------------------------------------------------------

        [Fact]
        public void AHunter_SendsAHuntAfterAShipThatPassesEveryGuardrail()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            PendingFleetAction hunt = Assert.Single(st.PendingFleets, f => f.IsHunting);
            Assert.True(PlayerHunts.IsPlayerHunt(hunt));
            Assert.Equal(Pilot, hunt.HuntPreyIdentityId);
            Assert.Equal(Grid, hunt.HuntPreyGridId);
            Assert.Equal(PlayerHunts.PreyId(Pilot), hunt.HuntPreyFleetId);
            Assert.Equal(ActionKind.Raid, hunt.Kind);
            Assert.Null(hunt.TargetNodeId);
            FleetStop hold = Assert.Single(hunt.RemainingStops, s => s.Kind == FleetStopKind.Intercept);
            Assert.Equal(PreyPos.X, hold.PositionKm.X, 3);
            Assert.True(PlayerHunts.HoldsFire(hunt));
            Assert.Contains(log, l => l.StartsWith("HUNT_COMMITTED SPRT prey=player:77 owner=i77 kind=ship value=1000000")
                                      && l.Contains("meet=track") && l.Contains("grid=7001"));
            // The cooldown is stamped at the hail, not at the commit.
            Assert.Empty(st.HuntPilotStamps);
            Assert.Equal(10_000_000 - world.Tuning.RaidCost, world.GetTreasury(Hunter));
        }

        [Theory]
        [InlineData("respawn")]
        [InlineData("safezone")]
        [InlineData("standing")]
        [InlineData("grace")]
        [InlineData("cargo")]
        [InlineData("cooldown")]
        public void AShipFailingOneGuardrail_IsNotHunted_AndTheRefusalNamesIt(string guardrail)
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            Break(guardrail, world, states, st);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
            Assert.Contains(log, l => l.StartsWith("HUNT_REFUSED SPRT reason=" + guardrail + " prey=player:77 grid=7001 stage=select"));
        }

        [Fact]
        public void AParkedShip_WhosePilotIsAway_IsNotHunted_AndWritesNoLine()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            Break("absent", world, states, st);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
            Assert.DoesNotContain(log, l => l.Contains("HUNT_"));
        }

        [Fact]
        public void ASelectionRefusal_IsLoggedOncePerShipAndReason()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            Break("standing", world, states, st);
            var fm = new FleetManager();
            var log = new List<string>();
            fm.Tick(states, world, world.Tuning, log);
            world.UtcNow = world.UtcNow + world.Tuning.OffensiveTempo + TimeSpan.FromSeconds(1);
            fm.Tick(states, world, world.Tuning, log);
            Assert.Single(log, l => l.StartsWith("HUNT_REFUSED SPRT reason=standing"));
        }

        /// <summary>FAC-702: outgunned with everything it could field, a hunter with a Raid roster template
        /// remembers the ship as a shortfall at the least strength the hunt policy commits with; a guardrail
        /// refusal is not one.</summary>
        [Fact]
        public void AnOutgunnedRefusal_IsAShortfallAtTheCommitNeed_AndAGuardrailRefusalIsNot()
        {
            WorldModel world = World();
            world.Tuning.PersonalityRosters["raider"] = new List<FleetRoster>
            {
                new FleetRoster
                {
                    Id = "raid", Duty = RosterDuty.Raid, Squadrons = 1,
                    Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Fighter", Count = 5 } },
                },
            };
            FactionState st;
            List<FactionState> states = States(world, out st);
            st.SensedPlayers.Add(Contact(7002, new Vec3(PreyPos.X + 10, PreyPos.Y, 0), dps: 1_000_000));
            var log = new List<string>();
            new FleetManager().Tick(states, world, world.Tuning, log);

            RaidShortfallRecord r = Assert.Single(st.RaidShortfalls);
            Assert.Equal(PlayerHunts.PreyId(Pilot), r.Target);
            Assert.Equal(HuntPolicy.CommitDps(1_000_000, false, world.Tuning), r.NeedDps, 0);
            Assert.Contains(log, l => l.StartsWith("HUNT_REFUSED SPRT reason=outgunned prey=player:77") && l.Contains(" short=weak"));

            world = World();
            world.Tuning.PersonalityRosters["raider"] = new List<FleetRoster>
            {
                new FleetRoster
                {
                    Id = "raid", Duty = RosterDuty.Raid, Squadrons = 1,
                    Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Fighter", Count = 5 } },
                },
            };
            states = States(world, out st);
            Break("standing", world, states, st);
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            Assert.Empty(st.RaidShortfalls);
        }

        /// <summary>FAC-702: a hunt draws the raid roster's hulls with the free ones, since the roster is grown for
        /// hunts as well: here every hull is the roster's, and the hunt still flies, sized to its prey.</summary>
        [Fact]
        public void AHunt_DrawsTheRaidRostersHulls()
        {
            WorldModel world = World();
            world.Tuning.PersonalityRosters["raider"] = new List<FleetRoster>
            {
                new FleetRoster
                {
                    Id = "raid", Duty = RosterDuty.Raid, Squadrons = 2,
                    Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Fighter", Count = 5 } },
                },
            };
            FactionState st;
            List<FactionState> states = States(world, out st);
            HullRegistry.Refresh(st, world, world.Tuning, null);
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "raid"));
            Assert.Equal(0, ShipPool.Drawable(world.Graph.Nodes["YARD"], "Fighter"));

            var log = new List<string>();
            new FleetManager().Tick(states, world, world.Tuning, log);

            PendingFleetAction hunt = Assert.Single(st.PendingFleets, f => f.IsHunting);
            Assert.Equal("raid", hunt.RosterId);
            Assert.Single(hunt.Squadron);   // sized to the unarmed prey, not one squadron as composed
        }

        [Fact]
        public void AStaticGrid_IsNeverPrey()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            PlayerContact c = st.SensedPlayers[0];
            c.IsStatic = true;
            st.SensedPlayers[0] = c;

            new FleetManager().Tick(states, world, world.Tuning, new List<string>());

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
        }

        // Sizing reads the owner's armed ships near the prey, not the prey's own guns.
        [Fact]
        public void AnUnarmedBait_WithArmedFriendsNearby_IsNotHunted_WithThemFarAwayItIs()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            st.SensedPlayers.Add(Contact(7002, new Vec3(PreyPos.X + 10, PreyPos.Y, 0), dps: 1_000_000));
            var log = new List<string>();
            new FleetManager().Tick(states, world, world.Tuning, log);
            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
            Assert.Contains(log, l => l.StartsWith("HUNT_REFUSED SPRT reason=outgunned prey=player:77"));

            world = World();
            states = States(world, out st);
            st.SensedPlayers.Add(Contact(7002, new Vec3(PreyPos.X + world.Tuning.HuntPlayerForceKm + 5, PreyPos.Y, 0), dps: 1_000_000));
            // The armed friend is a candidate of its own; its pilot is the same, so keep it out of reach.
            PlayerContact friend = st.SensedPlayers[1];
            friend.CargoValue = 0;
            st.SensedPlayers[1] = friend;
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            Assert.Single(st.PendingFleets, f => f.HuntPreyGridId == Grid);
        }

        [Fact]
        public void APilotAlreadyHunted_IsNotHuntedByASecondFaction()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            FactionState other = SecondHunter(world, states);
            other.PendingFleets.Add(Tracking(Other, "O1", new Vec3(0, 0, 0)));

            new FleetManager().Tick(states, world, world.Tuning, new List<string>());

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
        }

        [Fact]
        public void WithTheSwitchOff_NoPlayerHuntIsChosen()
        {
            FeatureSwitch.Set(FeatureSwitch.FleetHunts, false);
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
            Assert.DoesNotContain(log, l => l.Contains("HUNT_"));
            Assert.Equal(10_000_000, world.GetTreasury(Hunter));
        }

        // Fleet hunts on, player hunts off: the same world chooses no player ship.
        [Fact]
        public void WithPlayerHuntsOff_NoPlayerShipIsChosen_EvenWithFleetHuntsOn()
        {
            FeatureSwitch.Set(FeatureSwitch.PlayerHunts, false);
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = States(world, out st);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
            Assert.Equal(10_000_000, world.GetTreasury(Hunter));
        }

        // ---- the guardrails, at their boundaries ---------------------------------------------------

        [Fact]
        public void TheGrace_EndsExactlyAtTwentyFourHoursFromFirstSeen()
        {
            FactionTuning t = new FactionTuning();
            PlayerPreyFacts f = Passing();
            f.FirstSeenUtc = T0.AddHours(-24).AddSeconds(1);
            Assert.Equal(PlayerHuntGuard.Grace, PlayerHuntGuard.Refusal(f, new List<FactionState>(), Pilot, T0, t, true));
            f.FirstSeenUtc = T0.AddHours(-24);
            Assert.Null(PlayerHuntGuard.Refusal(f, new List<FactionState>(), Pilot, T0, t, true));
            // Never seen reads as new.
            f.FirstSeenKnown = false;
            Assert.Equal(PlayerHuntGuard.Grace, PlayerHuntGuard.Refusal(f, new List<FactionState>(), Pilot, T0, t, true));
        }

        [Fact]
        public void TheCargoFloor_RefusesOneCreditBelowIt()
        {
            FactionTuning t = new FactionTuning();
            PlayerPreyFacts f = Passing();
            f.CargoValue = t.HuntPlayerMinCargo - 1;
            Assert.Equal(PlayerHuntGuard.Cargo, PlayerHuntGuard.Refusal(f, new List<FactionState>(), Pilot, T0, t, true));
            f.CargoValue = t.HuntPlayerMinCargo;
            Assert.Null(PlayerHuntGuard.Refusal(f, new List<FactionState>(), Pilot, T0, t, true));
        }

        [Fact]
        public void TheCooldown_IsPerPilotAcrossFactions_AndEndsAtFourHours()
        {
            FactionTuning t = new FactionTuning();
            var a = new FactionState { Tag = Hunter };
            var b = new FactionState { Tag = Other };
            var states = new List<FactionState> { a, b };
            PlayerHuntGuard.StampHail(b, Pilot, T0.AddHours(-4).AddMinutes(1), t);
            Assert.Equal(PlayerHuntGuard.Cooldown, PlayerHuntGuard.Refusal(Passing(), states, Pilot, T0, t, true));
            // Another pilot is not cooled down by it, and the check before firing skips it.
            Assert.Null(PlayerHuntGuard.Refusal(Passing(), states, Pilot + 1, T0, t, true));
            Assert.Null(PlayerHuntGuard.Refusal(Passing(), states, Pilot, T0, t, false));

            b.HuntPilotStamps[Pilot] = T0.AddHours(-4);
            Assert.Null(PlayerHuntGuard.Refusal(Passing(), states, Pilot, T0, t, true));
        }

        [Fact]
        public void TheGuardrails_AreCheckedInTheDesignsOrder()
        {
            FactionTuning t = new FactionTuning();
            var f = new PlayerPreyFacts { Respawn = true, PilotNear = false, InSafeZone = true };
            Assert.Equal(PlayerHuntGuard.Respawn, PlayerHuntGuard.Refusal(f, null, Pilot, T0, t, true));
            f.Respawn = false;
            Assert.Equal(PlayerHuntGuard.Absent, PlayerHuntGuard.Refusal(f, null, Pilot, T0, t, true));
            f.PilotNear = true;
            Assert.Equal(PlayerHuntGuard.SafeZone, PlayerHuntGuard.Refusal(f, null, Pilot, T0, t, true));
            f.InSafeZone = false;
            Assert.Equal(PlayerHuntGuard.Standing, PlayerHuntGuard.Refusal(f, null, Pilot, T0, t, true));
        }

        [Fact]
        public void FirstSeen_IsSeededToTheBootForAnEntryWrittenWithoutIt_AndKeptOtherwise()
        {
            DateTime boot = T0;
            Assert.Equal(boot, PlayerHuntGuard.SeedFirstSeen(default(DateTime), boot));
            Assert.Equal(T0.AddDays(-30), PlayerHuntGuard.SeedFirstSeen(T0.AddDays(-30), boot));
        }

        [Fact]
        public void CargoValue_LeavesOutAmmoFuelToolsAndBottles()
        {
            var prices = new FixedPrices { { "Ingot:Iron", 10 }, { "Ingot:Uranium", 1000 }, { "NATO_25x184mm", 50 },
                                           { "Welder", 500 }, { "HydrogenBottle", 300 }, { "Comp:SteelPlate", 20 } };
            var stacks = new List<CargoStack>
            {
                new CargoStack { TypeId = "MyObjectBuilder_Ingot", SubtypeId = "Iron", Units = 1000 },
                new CargoStack { TypeId = "MyObjectBuilder_Component", SubtypeId = "SteelPlate", Units = 10 },
                new CargoStack { TypeId = "MyObjectBuilder_Ingot", SubtypeId = "Uranium", Units = 100 },
                new CargoStack { TypeId = "MyObjectBuilder_AmmoMagazine", SubtypeId = "NATO_25x184mm", Units = 100 },
                new CargoStack { TypeId = "MyObjectBuilder_PhysicalGunObject", SubtypeId = "Welder", Units = 1 },
                new CargoStack { TypeId = "MyObjectBuilder_GasContainerObject", SubtypeId = "HydrogenBottle", Units = 2 },
            };
            Assert.Equal(1000 * 10 + 10 * 20, PlayerCargo.Value(stacks, prices));
        }

        // ---- tracking ------------------------------------------------------------------------------

        [Fact]
        public void AnUnmaterialisedHunter_IsReAimed_OnlyWhenTheShipHasMovedFarEnough()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = HuntInFlight(world, out st);
            var log = new List<string>();
            Vec3 aim = st.PendingFleets[0].TargetPosKm;

            Vec3 near = new Vec3(aim.X + world.Tuning.HuntPlayerRetargetKm - 1, aim.Y, aim.Z);
            Assert.Equal(PlayerHuntOutcome.None, PlayerHunts.Step(states, 0, 0, Seen(near, new Vec3(0, 0, 0)), world, world.Tuning, log));
            Assert.Equal(aim.X, st.PendingFleets[0].TargetPosKm.X, 3);

            Vec3 far = new Vec3(aim.X + world.Tuning.HuntPlayerRetargetKm + 1, aim.Y, aim.Z);
            Assert.Equal(PlayerHuntOutcome.Retargeted, PlayerHunts.Step(states, 0, 0, Seen(far, new Vec3(0, 0, 0)), world, world.Tuning, log));
            PendingFleetAction h = st.PendingFleets[0];
            Assert.Equal(far.X, h.TargetPosKm.X, 3);
            Assert.Equal(far.X, Assert.Single(h.RemainingStops, s => s.Kind == FleetStopKind.Intercept).PositionKm.X, 3);
            Assert.True(HuntPolicy.IsLiveHunt(h));
        }

        [Fact]
        public void AShipThatKeepsOpeningTheGap_OutrunsTheHunt_OneThatIsClosedOnDoesNot()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = HuntInFlight(world, out st);
            var log = new List<string>();
            var hunterAt = new Vec3(0, 0, 0);
            PlayerHunts.Step(states, 0, 0, Seen(new Vec3(100, 0, 0), hunterAt), world, world.Tuning, log);
            world.UtcNow = T0.AddSeconds(world.Tuning.HuntPlayerOutrunSeconds);
            PlayerHunts.Step(states, 0, 0, Seen(new Vec3(103, 0, 0), hunterAt), world, world.Tuning, log);
            Assert.True(HuntPolicy.IsLiveHunt(st.PendingFleets[0]));
            world.UtcNow = T0.AddSeconds(world.Tuning.HuntPlayerOutrunSeconds + 1);
            Assert.Equal(PlayerHuntOutcome.Lost,
                PlayerHunts.Step(states, 0, 0, Seen(new Vec3(104, 0, 0), hunterAt), world, world.Tuning, log));
            Assert.Contains(log, l => l.StartsWith("HUNT_LOST SPRT prey=player:77") && l.Contains("reason=outran"));

            world = World();
            states = HuntInFlight(world, out st);
            log.Clear();
            PlayerHunts.Step(states, 0, 0, Seen(new Vec3(100, 0, 0), new Vec3(0, 0, 0)), world, world.Tuning, log);
            world.UtcNow = T0.AddSeconds(world.Tuning.HuntPlayerOutrunSeconds + 1);
            PlayerHunts.Step(states, 0, 0, Seen(new Vec3(100, 0, 0), new Vec3(50, 0, 0)), world, world.Tuning, log);
            Assert.True(HuntPolicy.IsLiveHunt(st.PendingFleets[0]));
            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_LOST"));
        }

        [Fact]
        public void AShipThatIsGone_EndsTheHunt()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = HuntInFlight(world, out st);
            var log = new List<string>();
            Assert.Equal(PlayerHuntOutcome.Lost, PlayerHunts.Step(states, 0, 0, new PlayerPreySighting(), world, world.Tuning, log));
            Assert.Contains(log, l => l.StartsWith("HUNT_LOST SPRT prey=player:77") && l.Contains("reason=gone"));
            Assert.False(HuntPolicy.IsLiveHunt(st.PendingFleets[0]));
        }

        [Fact]
        public void APilotWhoLeavesTheShip_EndsTheHunt_AndTheShipIsNotShot()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            PlayerPreySighting s = Seen(PreyPos, PreyPos);
            s.Facts.PilotNear = false;
            var log = new List<string>();
            Assert.Equal(PlayerHuntOutcome.Lost, PlayerHunts.Step(states, 0, 0, s, world, world.Tuning, log));
            Assert.Contains(log, l => l.StartsWith("HUNT_REFUSED SPRT reason=absent prey=player:77") && l.Contains("stage=track"));
            Assert.False(st.PendingFleets[0].HuntFighting);
        }

        // ---- the hail ------------------------------------------------------------------------------

        [Fact]
        public void TheLeadHails_InsideTheHailRange_NotOutsideIt()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = HuntInFlight(world, out st);
            var log = new List<string>();
            double hailKm = world.Tuning.HuntPlayerHailKm;

            PlayerPreySighting outside = Seen(PreyPos, new Vec3(PreyPos.X - hailKm - 0.1, PreyPos.Y, 0));
            outside.HunterMaterialised = true;
            Assert.Equal(PlayerHuntOutcome.None, PlayerHunts.Step(states, 0, 0, outside, world, world.Tuning, log));
            Assert.False(PlayerHunts.OfferOpen(st.PendingFleets[0]));

            PlayerPreySighting inside = Seen(PreyPos, new Vec3(PreyPos.X - hailKm, PreyPos.Y, 0));
            inside.HunterMaterialised = true;
            Assert.Equal(PlayerHuntOutcome.Hailed, PlayerHunts.Step(states, 0, 0, inside, world, world.Tuning, log));
            PendingFleetAction h = st.PendingFleets[0];
            Assert.True(PlayerHunts.OfferOpen(h));
            Assert.Equal(200_000, h.HuntTollAsked);   // 20 % of 1,000,000
            Assert.Equal(T0.AddSeconds(world.Tuning.HuntTollWindowSeconds), h.HuntOfferUntilUtc);
            Assert.Equal(T0, st.HuntPilotStamps[Pilot]);
            Assert.True(PlayerHunts.HoldsFire(h));
            Assert.Contains(log, l => l.StartsWith("HUNT_TOLL_OFFERED SPRT prey=player:77 grid=7001 amount=200000 value=1000000 windowS=60"));
            Assert.Contains("200,000", PlayerHunts.HailText(h.HuntTollAsked, world.Tuning));
        }

        [Fact]
        public void AGuardrailFailingAtTheHail_EndsTheHuntUnhailed()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = HuntInFlight(world, out st);
            PlayerPreySighting s = Seen(PreyPos, PreyPos);
            s.Facts.CargoValue = world.Tuning.HuntPlayerMinCargo - 1;
            var log = new List<string>();
            Assert.Equal(PlayerHuntOutcome.Lost, PlayerHunts.Step(states, 0, 0, s, world, world.Tuning, log));
            Assert.Contains(log, l => l.StartsWith("HUNT_REFUSED SPRT reason=cargo prey=player:77") && l.Contains("stage=hail"));
            Assert.Empty(st.HuntPilotStamps);
        }

        [Fact]
        public void APilotIsHailedByOneHunterAtATime_WhicheverFaction()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = HuntInFlight(world, out st);
            FactionState other = SecondHunter(world, states);
            PendingFleetAction theirs = Tracking(Other, "O1", PreyPos);
            theirs.HuntOfferUtc = T0.AddSeconds(-10);
            theirs.HuntOfferUntilUtc = T0.AddSeconds(50);
            other.PendingFleets.Add(theirs);
            var log = new List<string>();

            Assert.Equal(PlayerHuntOutcome.None, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos), world, world.Tuning, log));
            Assert.False(PlayerHunts.OfferOpen(st.PendingFleets[0]));
            Assert.True(HuntPolicy.IsLiveHunt(st.PendingFleets[0]));

            // Their offer to someone else does not stop ours.
            theirs.HuntPreyIdentityId = Pilot + 1;
            other.PendingFleets[0] = theirs;
            Assert.Equal(PlayerHuntOutcome.Hailed, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos), world, world.Tuning, log));
        }

        [Fact]
        public void ASecondFactionsHunter_IsRefusedByTheCooldownTheFirstHailStamped()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = HuntInFlight(world, out st);
            FactionState other = SecondHunter(world, states);
            PlayerHuntGuard.StampHail(other, Pilot, T0.AddHours(-1), world.Tuning);
            var log = new List<string>();
            Assert.Equal(PlayerHuntOutcome.Lost, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos), world, world.Tuning, log));
            Assert.Contains(log, l => l.StartsWith("HUNT_REFUSED SPRT reason=cooldown") && l.Contains("stage=hail"));

            world = World();
            states = HuntInFlight(world, out st);
            other = SecondHunter(world, states);
            PlayerHuntGuard.StampHail(other, Pilot, T0.AddHours(-world.Tuning.HuntPlayerCooldownHours), world.Tuning);
            Assert.Equal(PlayerHuntOutcome.Hailed, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos), world, world.Tuning, new List<string>()));
        }

        // ---- the answer ----------------------------------------------------------------------------

        [Fact]
        public void Yes_BooksTheTollToTheTreasury_AndTheHuntersBreakOffHavingDealtNothing()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            long before = world.GetTreasury(Hunter);
            var log = new List<string>();
            int si, fi;
            Assert.True(PlayerHunts.FindOpenOffer(states, Pilot, out si, out fi));

            Assert.True(PlayerHunts.Pay(states, si, fi, world, world.Tuning, log));

            Assert.Equal(before + 200_000, world.GetTreasury(Hunter));
            Assert.Contains(world.PendingMoney, p => p.Tag == Hunter && p.Entry.Cause == MoneyCause.Toll && p.Entry.Amount == 200_000);
            Assert.True(world.PendingTreasuryMirrorCount > 0);
            Assert.Contains(log, l => l.StartsWith("HUNT_TOLL_PAID SPRT prey=player:77 payer=77 amount=200000 dealt=0"));
            PendingFleetAction h = st.PendingFleets[0];
            Assert.Equal(PendingFleetResolver.HuntTollRetreat, h.RetreatReason);
            Assert.False(HuntPolicy.IsLiveHunt(h));
            // Going home past the ship that paid, the turrets stay held.
            Assert.True(PlayerHunts.HoldsFire(h));
            Assert.False(PlayerHunts.FindOpenOffer(states, Pilot, out si, out fi));
            FightRecord fight = Assert.Single(st.Fights);
            Assert.Equal("hunt:player:77", fight.RegionKey);
            Assert.True(fight.AttackerWon);
            // A second yes finds nothing to pay.
            Assert.False(PlayerHunts.Pay(states, 0, 0, world, world.Tuning, log));
        }

        [Theory]
        [InlineData("no")]
        [InlineData("nomoney")]
        public void ARefusal_StartsTheFightOnTheNextStep(string why)
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            Assert.True(PlayerHunts.Refuse(states, 0, 0, why));
            Assert.True(PlayerHunts.HoldsFire(st.PendingFleets[0]));
            var log = new List<string>();

            Assert.Equal(PlayerHuntOutcome.Refused, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos), world, world.Tuning, log));

            PendingFleetAction h = st.PendingFleets[0];
            Assert.True(h.HuntFighting);
            Assert.False(PlayerHunts.HoldsFire(h));
            Assert.True(HuntPolicy.IsLiveHunt(h));
            Assert.Contains(log, l => l.StartsWith("HUNT_TOLL_REFUSED SPRT prey=player:77 grid=7001 amount=200000 reason=" + why));
            Assert.Equal(why, h.HuntFireReason);
        }

        [Fact]
        public void Silence_StartsTheFightWhenTheWindowEnds_NotBefore()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            DateTime until = st.PendingFleets[0].HuntOfferUntilUtc;
            var log = new List<string>();
            world.UtcNow = until.AddSeconds(-1);
            Assert.Equal(PlayerHuntOutcome.None, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos), world, world.Tuning, log));
            Assert.True(PlayerHunts.HoldsFire(st.PendingFleets[0]));
            world.UtcNow = until;
            Assert.Equal(PlayerHuntOutcome.Refused, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos), world, world.Tuning, log));
            Assert.Contains(log, l => l.StartsWith("HUNT_TOLL_REFUSED") && l.Contains("reason=timeout"));
        }

        [Fact]
        public void ThePilotFiringFirst_VoidsTheOffer_AtOnce()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            PlayerPreySighting s = Seen(PreyPos, PreyPos);
            s.PilotFired = true;
            var log = new List<string>();
            Assert.Equal(PlayerHuntOutcome.Refused, PlayerHunts.Step(states, 0, 0, s, world, world.Tuning, log));
            Assert.Contains(log, l => l.StartsWith("HUNT_TOLL_REFUSED") && l.Contains("reason=fired"));
            int si, fi;
            Assert.False(PlayerHunts.FindOpenOffer(states, Pilot, out si, out fi));
        }

        [Fact]
        public void AGuardrailFailingBeforeFiring_EndsTheHuntUnfired()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            PlayerHunts.Refuse(states, 0, 0, PlayerHunts.RefusedNo);
            PlayerPreySighting s = Seen(PreyPos, PreyPos);
            s.Facts.Enemies = false;
            var log = new List<string>();

            Assert.Equal(PlayerHuntOutcome.Lost, PlayerHunts.Step(states, 0, 0, s, world, world.Tuning, log));

            Assert.False(st.PendingFleets[0].HuntFighting);
            Assert.Contains(log, l => l.StartsWith("HUNT_REFUSED SPRT reason=standing") && l.Contains("stage=fire"));
            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_TOLL_REFUSED"));
        }

        [Fact]
        public void TheFight_EndsAfterTheWindow_AndRecordsWhatTheHuntersDealt()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            PlayerHunts.Refuse(states, 0, 0, PlayerHunts.RefusedNo);
            PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos), world, world.Tuning, new List<string>());
            PendingFleetAction h = st.PendingFleets[0];
            h.FightDamageDealt = 1234;
            st.PendingFleets[0] = h;
            var log = new List<string>();

            world.UtcNow = h.HuntFightUntilUtc.AddSeconds(-1);
            Assert.Equal(PlayerHuntOutcome.None, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos, true), world, world.Tuning, log));
            world.UtcNow = h.HuntFightUntilUtc;
            Assert.Equal(PlayerHuntOutcome.Ended, PlayerHunts.Step(states, 0, 0, Seen(PreyPos, PreyPos, true), world, world.Tuning, log));

            Assert.Contains(log, l => l.StartsWith("HUNT_ENDED SPRT prey=player:77 grid=7001 dealt=1234"));
            FightRecord fight = Assert.Single(st.Fights);
            Assert.True(fight.AttackerWon);
            Assert.False(HuntPolicy.IsLiveHunt(st.PendingFleets[0]));
            Assert.True(PlayerHunts.HoldsFire(st.PendingFleets[0]));
        }

        [Fact]
        public void TheAgentRelay_CarriesTheShipsGuardrailFactsAndItsPilot()
        {
            var c = new PlayerContact
            {
                IdentityId = 5, GridEntityId = 9, Respawn = true, PilotNear = true, InSafeZone = true,
                CargoValue = 123456, PilotIdentityId = 6,
            };
            string json = JsonConvert.SerializeObject(NexusPlayerContact.From(c));
            PlayerContact back = JsonConvert.DeserializeObject<NexusPlayerContact>(json).ToContact();
            Assert.True(back.Respawn);
            Assert.True(back.PilotNear);
            Assert.True(back.InSafeZone);
            Assert.Equal(123456, back.CargoValue);
            Assert.Equal(6, back.Pilot);
            // A contact without them writes none of them.
            string bare = JsonConvert.SerializeObject(NexusPlayerContact.From(new PlayerContact { IdentityId = 5, GridEntityId = 9 }));
            Assert.DoesNotContain("Respawn", bare);
            Assert.DoesNotContain("Cargo", bare);
            Assert.DoesNotContain("Pilot", bare);
            Assert.Equal(5, JsonConvert.DeserializeObject<NexusPlayerContact>(bare).ToContact().Pilot);
        }

        // ---- restart and persistence ---------------------------------------------------------------

        [Fact]
        public void ARestartMidOffer_BreaksTheHuntOff_ATrackingHuntCarriesOn()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            st.PendingFleets.Add(Tracking(Hunter, "H2", new Vec3(0, 0, 0)));
            PendingFleetAction tracking = st.PendingFleets[1];
            tracking.HuntPreyIdentityId = Pilot + 1;
            st.PendingFleets[1] = tracking;

            FactionState loaded = RoundTrip(st);
            var reloaded = new List<FactionState> { loaded };
            var log = new List<string>();

            Assert.Equal(1, PlayerHunts.AfterRestart(reloaded, world, world.Tuning, log));

            Assert.Contains(log, l => l.StartsWith("HUNT_LOST SPRT prey=player:77") && l.Contains("reason=restart"));
            Assert.False(HuntPolicy.IsLiveHunt(loaded.PendingFleets.Single(f => f.FleetId == "H1")));
            Assert.True(HuntPolicy.IsLiveHunt(loaded.PendingFleets.Single(f => f.FleetId == "H2")));
        }

        [Fact]
        public void APlayerHunt_AndThePilotStamps_RoundTripThroughTheBrainFile_AndStayLeanOtherwise()
        {
            WorldModel world = World();
            FactionState st;
            Offered(world, out st);
            FactionState loaded = RoundTrip(st);

            PendingFleetAction h = loaded.PendingFleets.Single(f => f.FleetId == "H1");
            Assert.Equal(Pilot, h.HuntPreyIdentityId);
            Assert.Equal(Grid, h.HuntPreyGridId);
            Assert.Equal(st.PendingFleets[0].HuntOfferUtc, h.HuntOfferUtc);
            Assert.Equal(st.PendingFleets[0].HuntOfferUntilUtc, h.HuntOfferUntilUtc);
            Assert.Equal(200_000, h.HuntTollAsked);
            Assert.True(PlayerHunts.OfferOpen(h));
            Assert.Equal(T0, loaded.HuntPilotStamps[Pilot]);

            var plain = new FactionState { Tag = "B" };
            plain.PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Raid, ActorTag = "B", FleetId = "R", HuntPreyFleetId = "P1", HuntPreyTag = "X" });
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(plain, new SpatialGraph().OwnedBy("B"), FactionStore.DefaultLogCap));
            Assert.DoesNotContain("PlayerHunt", json);
            Assert.DoesNotContain("HuntPilotStamps", json);
        }

        // ---- the resolver --------------------------------------------------------------------------

        [Fact]
        public void TheFleetHuntResolver_LeavesAPlayerHuntToTheTracker_UntilItsHoldRunsOut()
        {
            WorldModel world = World();
            FactionState st;
            List<FactionState> states = Offered(world, out st);
            var log = new List<string>();

            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);
            Assert.True(HuntPolicy.IsLiveHunt(st.PendingFleets[0]));
            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_"));

            world.UtcNow = st.PendingFleets[0].EstimatedArrivalUtc.AddSeconds(1);
            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);
            Assert.Contains(log, l => l.StartsWith("HUNT_LOST SPRT prey=player:77") && l.Contains("reason=missed"));
            Assert.False(HuntPolicy.IsLiveHunt(st.PendingFleets[0]));
        }

        // ---- fixtures ------------------------------------------------------------------------------

        private static readonly Vec3 PreyPos = new Vec3(500, 10, 0);

        private static PlayerPreyFacts Passing()
        {
            return new PlayerPreyFacts
            {
                PilotNear = true, Enemies = true, FirstSeenKnown = true, FirstSeenUtc = T0.AddDays(-10),
                CargoValue = 1_000_000,
            };
        }

        // SENSOR and YARD belong to the hunter; YARD holds the fighters. The prey flies near SENSOR.
        private static WorldModel World()
        {
            var cat = new ArmedCatalogue().Add("Fighter", 1000, "Small");
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            world.PrefabCatalogue = cat;
            SpatialNode sensor = world.Graph.Add(new Vec3(0, 0, 0), 0.6, "SENSOR");
            sensor.OwnerFactionTag = Hunter; sensor.HoldStrength = 1.0; sensor.Radius = 40;
            SpatialNode yard = world.Graph.Add(new Vec3(1000, 50, 0), 0.6, "YARD");
            yard.OwnerFactionTag = Hunter; yard.HoldStrength = 1.0; yard.Radius = 40;
            yard.ShipStock["Fighter"] = 10;
            world.SetTreasury(Hunter, 10_000_000);
            world.PlayerFirstSeen = id => T0.AddDays(-10);
            return world;
        }

        private static PlayerContact Contact(long grid, Vec3 pos, double dps = 0)
        {
            return new PlayerContact
            {
                IdentityId = Pilot, GridEntityId = grid, PositionKm = pos, Signature = 1.0, Dps = dps,
                PilotNear = true, Hostile = true, CargoValue = 1_000_000,
            };
        }

        private static List<FactionState> States(WorldModel world, out FactionState hunter)
        {
            hunter = new FactionState { Tag = Hunter, RngSeed = 1, PersonalityId = "raider" };
            hunter.SensedPlayers.Add(Contact(Grid, PreyPos));
            return new List<FactionState> { hunter };
        }

        private static FactionState SecondHunter(WorldModel world, List<FactionState> states)
        {
            var other = new FactionState { Tag = Other, RngSeed = 2, PersonalityId = "raider" };
            world.SetTreasury(Other, 10_000_000);
            states.Add(other);
            return other;
        }

        private static void Break(string guardrail, WorldModel world, List<FactionState> states, FactionState st)
        {
            PlayerContact c = st.SensedPlayers[0];
            switch (guardrail)
            {
                case "respawn": c.Respawn = true; break;
                case "absent": c.PilotNear = false; break;
                case "safezone": c.InSafeZone = true; break;
                case "standing": c.Hostile = false; break;
                case "grace": world.PlayerFirstSeen = id => T0.AddHours(-world.Tuning.HuntPlayerGraceHours).AddMinutes(1); break;
                case "cargo": c.CargoValue = world.Tuning.HuntPlayerMinCargo - 1; break;
                case "cooldown":
                    FactionState other = SecondHunter(world, states);
                    PlayerHuntGuard.StampHail(other, Pilot, T0.AddHours(-1), world.Tuning);
                    break;
            }
            st.SensedPlayers[0] = c;
        }

        /// <summary>A player hunter of <paramref name="tag"/> flying toward <paramref name="aim"/>,
        /// unmaterialised, with its hold queued there.</summary>
        private static PendingFleetAction Tracking(string tag, string id, Vec3 aim)
        {
            var f = new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = tag, FleetId = id,
                HuntPreyFleetId = PlayerHunts.PreyId(Pilot), HuntPreyIdentityId = Pilot, HuntPreyGridId = Grid,
                CurrentStopKind = FleetStopKind.Service,
                OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = aim,
                OriginNodeId = "YARD", ReturnNodeId = "YARD",
                DepartedUtc = T0.AddSeconds(-30), EstimatedArrivalUtc = T0.AddMinutes(10),
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 5000, RangeM = 800 } },
                ShipPrefabId = "Fighter", ConvoySize = 5,
                RemainingStops = new List<FleetStop>
                {
                    new FleetStop { Kind = FleetStopKind.Intercept, HasPosition = true, PositionKm = aim, DurationSeconds = 30 },
                    new FleetStop { NodeId = "YARD", Kind = FleetStopKind.Return, PositionKm = new Vec3(1000, 50, 0) },
                },
            };
            return f;
        }

        private static List<FactionState> HuntInFlight(WorldModel world, out FactionState hunter)
        {
            hunter = new FactionState { Tag = Hunter, RngSeed = 1, PersonalityId = "raider" };
            hunter.PendingFleets.Add(Tracking(Hunter, "H1", PreyPos));
            return new List<FactionState> { hunter };
        }

        /// <summary>The hunter on its hold beside the ship, the offer just made.</summary>
        private static List<FactionState> Offered(WorldModel world, out FactionState hunter)
        {
            List<FactionState> states = HuntInFlight(world, out hunter);
            PendingFleetAction h = hunter.PendingFleets[0];
            h.CurrentStopKind = FleetStopKind.Intercept;
            h.TargetPosKm = PreyPos;
            h.RemainingStops.RemoveAll(s => s.Kind == FleetStopKind.Intercept);
            h.EstimatedArrivalUtc = T0.AddSeconds(30);
            hunter.PendingFleets[0] = h;
            PlayerPreySighting s = Seen(PreyPos, PreyPos, true);
            Assert.Equal(PlayerHuntOutcome.Hailed, PlayerHunts.Step(states, 0, 0, s, world, world.Tuning, new List<string>()));
            return states;
        }

        private static PlayerPreySighting Seen(Vec3 prey, Vec3 hunter, bool materialised = false)
        {
            return new PlayerPreySighting
            {
                Found = true, PosKm = prey, Facts = Passing(), HunterPosKm = hunter, HunterMaterialised = materialised,
            };
        }

        private static FactionState RoundTrip(FactionState st)
        {
            BrainDoc doc = FactionStore.ToBrainDoc(st, new SpatialGraph().OwnedBy(st.Tag), FactionStore.DefaultLogCap);
            string json = JsonConvert.SerializeObject(doc);
            return FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());
        }

        private sealed class FixedPrices : Dictionary<string, long>, IItemPriceCatalogue
        {
            public long BasePrice(string subTypeId) { long v; return TryGetValue(subTypeId, out v) ? v : 0; }
        }
    }
}
