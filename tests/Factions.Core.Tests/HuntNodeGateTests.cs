using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>Slice 4-0 of FAC-617 (docs/fleet-doctrine-plan.md): a faction that hunts fleets prices
    /// the defender's guard response into nomination, scales its node-raid score down, and raids nodes
    /// at most once per cooldown. Every claim is paired with the plain faction, or the switch off, in
    /// the same world.</summary>
    [Collection(FeatureSwitchCollection.Name)]
    public class HuntNodeGateTests : IDisposable
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

        public HuntNodeGateTests() { FeatureSwitch.Set(FeatureSwitch.FleetHunts, true); }
        public void Dispose() { FeatureSwitch.Set(FeatureSwitch.FleetHunts, true); }

        // ---- who hunts ------------------------------------------------------------------------------

        [Fact]
        public void TheRaiderAndFactorumProfilesHunt_AndNoOtherDoes()
        {
            Assert.True(Personalities.HuntsFleets("raider"));
            Assert.True(Personalities.HuntsFleets("factorum"));
            Assert.False(Personalities.HuntsFleets("mercantile"));
            Assert.False(Personalities.HuntsFleets("settler"));
            Assert.False(Personalities.HuntsFleets("default"));
            Assert.False(Personalities.HuntsFleets(null));
        }

        [Fact]
        public void AHunter_IsAnNpcRaider_WhileTheSwitchIsOn()
        {
            var raider = new FactionState { Tag = "SPRT", PersonalityId = "raider" };
            var merchant = new FactionState { Tag = "ISBT", PersonalityId = "mercantile" };
            var playerRaider = new FactionState { Tag = "PLR", PersonalityId = "raider", IsPlayerFaction = true };

            Assert.True(HuntPolicy.IsHunter(raider));
            Assert.False(HuntPolicy.IsHunter(merchant));
            Assert.False(HuntPolicy.IsHunter(playerRaider));

            FeatureSwitch.Set(FeatureSwitch.FleetHunts, false);
            Assert.False(HuntPolicy.IsHunter(raider));
        }

        // ---- the guard response in nomination -------------------------------------------------------

        // Production 2026-12-06: SPRT's squadron beat the node's own defence in 65 of 72 refusals; the
        // response from the owner's depot is what refused it. The plain filter admits the node, the
        // hunter's refuses it, and the same depot out of response range admits it again.
        [Fact]
        public void AHuntersNomination_PricesTheOwnersGuardResponse()
        {
            SpatialNode target;
            WorldModel world = World(out target);
            Depot(world, target, offsetKm: 1, hulls: 30);
            var s = new FactionState { Tag = "A", PersonalityId = "raider" };
            double ceiling = 5 * 1000;

            Assert.True(RaidReach.IsTarget(s, target, ceiling, world.PrefabCatalogue, T0, world.Tuning));
            var response = new HuntPolicy.GuardResponseCache(world, world.Tuning);
            Assert.False(RaidReach.IsTarget(s, target, ceiling, world.PrefabCatalogue, T0, world.Tuning, response));
        }

        [Fact]
        public void AResponseThatCannotArriveInTime_IsNotPriced()
        {
            SpatialNode target;
            WorldModel world = World(out target);
            double farKm = 1;
            while (world.Tuning.TransitTimeMins(farKm) <= world.Tuning.GuardResponseMaxTransitMinutes) farKm *= 2;
            Depot(world, target, offsetKm: farKm, hulls: 30);
            var s = new FactionState { Tag = "A", PersonalityId = "raider" };

            var response = new HuntPolicy.GuardResponseCache(world, world.Tuning);
            Assert.Empty(response.BandsFor(target));
            Assert.True(RaidReach.IsTarget(s, target, 5 * 1000, world.PrefabCatalogue, T0, world.Tuning, response));
        }

        // ---- the cooldown ---------------------------------------------------------------------------

        [Fact]
        public void TheCooldown_CountsANodeRaidInFlight_ButNotASiteRaid()
        {
            var t = new FactionTuning { HunterNodeRaidCooldownHours = 6 };
            var s = new FactionState { Tag = "SPRT", PersonalityId = "raider" };
            Assert.False(HuntPolicy.InNodeRaidCooldown(s, T0, t));

            s.PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Raid, ActorTag = "SPRT", TargetSiteId = "i77:1001" });
            Assert.False(HuntPolicy.InNodeRaidCooldown(s, T0, t));

            s.PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Raid, ActorTag = "SPRT", TargetNodeId = "N602" });
            Assert.True(HuntPolicy.InNodeRaidCooldown(s, T0, t));
        }

        [Fact]
        public void TheCooldown_CountsANodeRaidFoughtInsideTheWindow_AndLapsesAfterIt()
        {
            var t = new FactionTuning { HunterNodeRaidCooldownHours = 6 };
            var s = new FactionState { Tag = "SPRT", PersonalityId = "raider" };
            s.Fights.Add(new FightRecord { Utc = T0.AddHours(-1), Kind = ActionKind.Raid, Attacking = false, NodeId = "N1" });
            Assert.False(HuntPolicy.InNodeRaidCooldown(s, T0, t));   // defending is not raiding

            s.Fights.Add(new FightRecord { Utc = T0.AddHours(-5), Kind = ActionKind.Raid, Attacking = true, NodeId = "N602" });
            Assert.True(HuntPolicy.InNodeRaidCooldown(s, T0, t));
            Assert.False(HuntPolicy.InNodeRaidCooldown(s, T0.AddHours(1.5), t));

            t.HunterNodeRaidCooldownHours = 0;
            Assert.False(HuntPolicy.InNodeRaidCooldown(s, T0, t));
        }

        // A hunter inside its cooldown holds a grudge campaign; the same campaign dispatches with the
        // switch off, and a retaliation dispatches inside the cooldown.
        [Fact]
        public void ACampaignWaitsOutTheCooldown_UnlessItAnswersAnAttack()
        {
            Assert.Equal(0, DispatchesInCooldown(CampaignCause.Grudge, switchOn: true));
            Assert.Equal(1, DispatchesInCooldown(CampaignCause.Grudge, switchOn: false));
            Assert.Equal(1, DispatchesInCooldown(CampaignCause.Retaliation, switchOn: true));
        }

        private static int DispatchesInCooldown(CampaignCause cause, bool switchOn)
        {
            FeatureSwitch.Set(FeatureSwitch.FleetHunts, switchOn);
            SpatialNode target;
            WorldModel world = World(out target);
            SpatialNode home = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "HOME");
            home.OwnerFactionTag = "A"; home.HoldStrength = 1.0; home.StableStationId = 1; home.Radius = 40;
            home.ShipStock["Fighter"] = 5;
            world.SetTreasury("A", 10_000_000);

            var st = new FactionState { Tag = "A", RngSeed = 1, PersonalityId = "raider" };
            st.Fights.Add(new FightRecord { Utc = T0.AddHours(-1), Kind = ActionKind.Raid, Attacking = true, NodeId = "ELSEWHERE" });
            var focus = new CampaignFocus { Id = "raid:MARK", CenterNodeId = "HOME", SetAtUtc = T0, ExpiresAtUtc = T0.AddHours(2) };
            focus.RegionMembers.Add("HOME");
            var objective = new CampaignObjective { Kind = CampaignObjectiveKind.Terrorise, Cause = cause, TargetNodeId = "MARK" };
            objective.Candidates.Add("MARK");
            focus.Objectives.Add(objective);
            st.CampaignFoci.Add(focus);

            new FleetManager().Tick(new List<FactionState> { st }, world, world.Tuning, new List<string>());
            if (switchOn && cause == CampaignCause.Grudge) Assert.Equal(CampaignHold.NoTarget, objective.Hold);
            return st.PendingFleets.Count;
        }

        // ---- the brain ------------------------------------------------------------------------------

        // The same predatory raid scores lower for a hunter, and is not nominated at all inside the
        // cooldown.
        [Fact]
        public void AHuntersPredatoryRaid_ScoresLower_AndRestsInsideTheCooldown()
        {
            FactionTuning t = PredationTuning();

            FeatureSwitch.Set(FeatureSwitch.FleetHunts, false);
            Candidate plain = Nominate(t, recentNodeRaid: false);
            FeatureSwitch.Set(FeatureSwitch.FleetHunts, true);
            Candidate hunter = Nominate(t, recentNodeRaid: false);
            Candidate resting = Nominate(t, recentNodeRaid: true);

            Assert.NotNull(plain);
            Assert.NotNull(hunter);
            Assert.True(hunter.Utility < plain.Utility, "hunter " + hunter.Utility + " vs plain " + plain.Utility);
            Assert.Null(resting);
        }

        private static Candidate Nominate(FactionTuning t, bool recentNodeRaid)
        {
            var w = new FakeWorld { Treasury = 500_000 };
            var field = (ZeroField)w.Influence;
            field.OverrideSample = 1.0;
            field.OverridePressure = 1.0;
            field.OverrideRivals.Add("G");
            var home = w.Graph.Add(new Vec3(0, 0, 0), 0.8, "H");
            home.OwnerFactionTag = "F"; home.HoldStrength = 0.8; home.ShipStock["Raid"] = 1;
            var prey = w.Graph.Add(new Vec3(1000, 0, 0), 0.9, "T0");
            prey.OwnerFactionTag = "G"; prey.HoldStrength = 0.2;

            var s = new FactionState { Tag = "F", RngSeed = 1, PersonalityId = "raider" };
            if (recentNodeRaid)
                s.Fights.Add(new FightRecord { Utc = w.UtcNow.AddHours(-1), Kind = ActionKind.Raid, Attacking = true, NodeId = "X" });
            Decision d = new FactionBrain().Think(TestSupport.KnowingAll(s, w), Personalities.Get("raider"), w, new SeededRandom(1), t);
            return CampaignNomination.Raid(d, w, "T0");
        }

        private static FactionTuning PredationTuning()
        {
            return new FactionTuning
            {
                RaidReachThreshold = 0.01,
                HostileRelationThreshold = -0.25,
                AllyRelationThreshold = 0.4,
                RaidPredationAggressionFloor = 0.5,
                RaidWarmTargetQualityPenalty = 0.35,
                RaidCost = 12_000,
                IdleUtility = 0.01,
                BorderPressureParityFloor = 0.3,
                BorderPressureWeaknessCeiling = 1.7,
            };
        }

        // ---- fixtures -------------------------------------------------------------------------------

        private static WorldModel World(out SpatialNode target)
        {
            var cat = new ArmedCatalogue().Add("Fighter", 1000, "Small");
            WorldModel world = TestSupport.World();
            world.Tuning.NpcAttackStrengthShare = 0;   // the attack reserve is ActiveWarTests'
            world.UtcNow = T0;
            world.PrefabCatalogue = cat;
            target = world.Graph.Add(new Vec3(4000, 0, 0), 0.6, "MARK");
            target.OwnerFactionTag = "B"; target.HoldStrength = 1.0; target.Radius = 40;
            target.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = 100, RangeM = 800 } };
            world.SetTreasury("B", 10_000_000);
            return world;
        }

        private static SpatialNode Depot(WorldModel world, SpatialNode target, double offsetKm, int hulls)
        {
            SpatialNode depot = world.Graph.Add(
                new Vec3(target.Position.X, target.Position.Y + offsetKm, target.Position.Z), 0.6, "DEPOT");
            depot.OwnerFactionTag = target.OwnerFactionTag; depot.HoldStrength = 1.0; depot.Radius = 40;
            depot.ShipStock["Fighter"] = hulls;
            return depot;
        }
    }
}
