using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-746: a player's rounds that miss a pirate and meet a friendly station's shield are not
    /// an attack on the station. Each excuse is paired with the case one fact away that still counts.</summary>
    public class SelfDefenceFireTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 29, 3, 0, 0, DateTimeKind.Utc);
        private const long Pilot = 77, Hull = 7001;
        private const string Node = "N367", Owner = "IMPR", Pirate = "SPRT", Partner = "METC";

        private static bool Allied(string attacker, string owner) { return attacker == Partner && owner == Owner; }

        private static ZoneFireVerdict Fire(SelfDefenceFire rule, DateTime at, string hunter = null, long hull = Hull, string node = Node)
        {
            string by;
            return rule.Judge(Pilot, hull, node, Owner, hunter, Allied, at, out by);
        }

        /// <summary>A rule in which the pilot has already had this station's warning, so what follows is
        /// judged on the fight alone.</summary>
        private static SelfDefenceFire Warned()
        {
            var rule = new SelfDefenceFire();
            Assert.Equal(ZoneFireVerdict.WarnedFirst, Fire(rule, T0.AddMinutes(-1)));
            return rule;
        }

        /// <summary>A volley is one mistake however many rounds it holds: a hundred missiles landing inside
        /// the grace cost what one does, a warning.</summary>
        [Fact]
        public void AStrayVolleyWithNoFight_IsWarnedOnce_AndNotCounted()
        {
            var rule = new SelfDefenceFire();
            Assert.Equal(ZoneFireVerdict.WarnedFirst, Fire(rule, T0));
            for (int i = 1; i <= 100; i++)
                Assert.Equal(ZoneFireVerdict.Warned, Fire(rule, T0.AddSeconds(i * 0.1)));
        }

        [Fact]
        public void FireThatContinuesAfterTheGrace_IsAnAttack_WithNoSecondGrace()
        {
            var rule = new SelfDefenceFire();
            Fire(rule, T0);
            Assert.Equal(ZoneFireVerdict.Warned, Fire(rule, T0 + SelfDefenceFire.WarningGrace));
            Assert.Equal(ZoneFireVerdict.Attack, Fire(rule, T0.AddSeconds(11)));
            Assert.Equal(ZoneFireVerdict.Attack, Fire(rule, T0.AddMinutes(9)));
            Assert.Equal(ZoneFireVerdict.Attack, Fire(rule, T0.AddMinutes(18)));
            Assert.Equal(ZoneFireVerdict.WarnedFirst, Fire(rule, T0.AddMinutes(28).AddSeconds(1)));
        }

        [Fact]
        public void TheWarning_IsPerStation()
        {
            SelfDefenceFire rule = Warned();
            Assert.Equal(ZoneFireVerdict.WarnedFirst, Fire(rule, T0, node: "N1"));
            Assert.Equal(ZoneFireVerdict.Attack, Fire(rule, T0));
        }

        /// <summary>The volley that opens the fight: its strays are warned about, and once the pirates
        /// answer, the rest of the fight is excused.</summary>
        [Fact]
        public void AStrayBeforeTheFight_DoesNotCostTheShooterTheExcuseInIt()
        {
            var rule = new SelfDefenceFire();
            Assert.Equal(ZoneFireVerdict.WarnedFirst, Fire(rule, T0));
            rule.Fight(Hull, Pirate, T0.AddSeconds(15));
            Assert.Equal(ZoneFireVerdict.ExcusedFirst, Fire(rule, T0.AddSeconds(20)));
        }

        [Fact]
        public void FireWhilePiratesAreHittingTheHull_IsExcused_AndAnnouncedOnce()
        {
            var rule = new SelfDefenceFire();
            rule.Fight(Hull, Pirate, T0);
            string by;
            Assert.Equal(ZoneFireVerdict.ExcusedFirst, rule.Judge(Pilot, Hull, Node, Owner, null, Allied, T0.AddSeconds(5), out by));
            Assert.Equal(Pirate, by);
            Assert.Equal(ZoneFireVerdict.Excused, Fire(rule, T0.AddSeconds(6)));
        }

        [Theory]
        [InlineData(60, false)]
        [InlineData(61, true)]
        public void OnceTheFightIsOver_FireCountsAgain(int secondsAfterTheLastHit, bool counts)
        {
            SelfDefenceFire rule = Warned();
            rule.Fight(Hull, Pirate, T0);
            Assert.Equal(counts, Fire(rule, T0.AddSeconds(secondsAfterTheLastHit)) == ZoneFireVerdict.Attack);
        }

        [Theory]
        [InlineData(Owner)]
        [InlineData(Partner)]
        public void TheStationsOwnersAndItsPactPartnersFire_ExcusesNothing(string attacker)
        {
            SelfDefenceFire rule = Warned();
            rule.Fight(Hull, attacker, T0);
            Assert.Equal(ZoneFireVerdict.Attack, Fire(rule, T0.AddSeconds(1)));
            Assert.Equal(ZoneFireVerdict.Attack, Fire(Warned(), T0, hunter: attacker));
        }

        [Fact]
        public void AHitOnAnotherShip_ExcusesNothing()
        {
            SelfDefenceFire rule = Warned();
            rule.Fight(Hull + 1, Pirate, T0);
            Assert.Equal(ZoneFireVerdict.Attack, Fire(rule, T0.AddSeconds(1)));
        }

        [Fact]
        public void AHuntThatHasHailedTheShooter_ExcusesFireBeforeItsFirstHit()
        {
            Assert.Equal(ZoneFireVerdict.ExcusedFirst, Fire(new SelfDefenceFire(), T0, hunter: Pirate));
        }

        /// <summary>A siege under way is not paused, or made free, by pirates joining in.</summary>
        [Fact]
        public void AShooterAlreadyAttackingTheStation_KeepsBeingCountedThere()
        {
            SelfDefenceFire rule = Warned();
            Assert.Equal(ZoneFireVerdict.Attack, Fire(rule, T0));
            rule.Fight(Hull, Pirate, T0.AddSeconds(30));
            Assert.Equal(ZoneFireVerdict.Attack, Fire(rule, T0.AddSeconds(31)));
            Assert.Equal(ZoneFireVerdict.ExcusedFirst, Fire(rule, T0.AddSeconds(31), node: "N1"));

            DateTime later = T0.AddSeconds(31) + SelfDefenceFire.AttackMemory + TimeSpan.FromSeconds(1);
            rule.Fight(Hull, Pirate, later);
            Assert.Equal(ZoneFireVerdict.ExcusedFirst, Fire(rule, later));
        }

        [Fact]
        public void Prune_DropsWhatNoLongerDecidesAnything_AndNothingElse()
        {
            var rule = new SelfDefenceFire();
            rule.Fight(Hull, Pirate, T0);
            Fire(rule, T0);
            Fire(rule, T0, hull: 0, node: "N1");
            Fire(rule, T0.AddSeconds(11), hull: 0, node: "N1");
            Assert.Equal(4, rule.Count);
            rule.Prune(T0.AddSeconds(60));
            Assert.Equal(4, rule.Count);
            rule.Prune(T0.AddSeconds(61));
            Assert.Equal(2, rule.Count);
            rule.Prune(T0.AddSeconds(12) + SelfDefenceFire.AttackMemory);
            Assert.Equal(0, rule.Count);
        }

        /// <summary>A bystander's ship in the line of fire: a warning and ten seconds, and a pirate fight
        /// buys no more than that.</summary>
        [Fact]
        public void AHitOnABystander_HasOneGrace_EvenInAPirateFight()
        {
            var rule = new SelfDefenceFire();
            rule.Fight(Hull, Pirate, T0);
            Assert.Equal(ZoneFireVerdict.WarnedFirst, rule.JudgeHit(Pilot, Owner, T0));
            Assert.Equal(ZoneFireVerdict.Warned, rule.JudgeHit(Pilot, Owner, T0.AddSeconds(10)));
            Assert.False(rule.IsAttacking(Pilot, Owner, T0.AddSeconds(10)));
            rule.Fight(Hull, Pirate, T0.AddSeconds(11));
            Assert.Equal(ZoneFireVerdict.Attack, rule.JudgeHit(Pilot, Owner, T0.AddSeconds(11)));
            Assert.True(rule.IsAttacking(Pilot, Owner, T0.AddSeconds(11)));
            Assert.Equal(ZoneFireVerdict.WarnedFirst, rule.JudgeHit(Pilot, Partner, T0.AddSeconds(11)));
        }

        /// <summary>Whoever besieges a station gets no second grace for hitting its blocks or its ships.</summary>
        [Fact]
        public void AfterACountedAttackOnAStation_HitsCountAtOnce()
        {
            var rule = new SelfDefenceFire();
            rule.Attacked(Pilot, Owner, T0);
            Assert.Equal(ZoneFireVerdict.Attack, rule.JudgeHit(Pilot, Owner, T0.AddMinutes(1)));
            Assert.Equal(ZoneFireVerdict.WarnedFirst, rule.JudgeHit(Pilot + 1, Owner, T0.AddMinutes(1)));
        }

        [Fact]
        public void TheNotices_NameTheStation_AndWhenFireCounts()
        {
            Assert.Equal("Your fire is hitting a ship of IMPR. Cease fire. If you are still hitting it in 10 s, it counts as an attack on IMPR.",
                         PlayerSiegeNotice.HitWarned(Owner, "ship"));
            var n = new SpatialNode { Id = Node, DisplayName = "Longmeadow Circle", OwnerFactionTag = Owner };
            Assert.Equal("Your fire is hitting the shield of IMPR's station at Longmeadow Circle. It is not counted as an attack "
                         + "while you are fighting SPRT. Once that fight is over, it is.", PlayerSiegeNotice.FireExcused(n, Pirate));
            Assert.Equal("Your fire is hitting the shield of IMPR's station at Longmeadow Circle. Cease fire. If you are still hitting it "
                         + "in 10 s, it counts as an attack on IMPR.", PlayerSiegeNotice.FireWarned(n));
        }

        [Fact]
        public void Engaged_ListsAHailedAndAFoughtPilot_NotOneAHuntIsStillFlyingTo()
        {
            var st = new FactionState { Tag = Pirate };
            st.PendingFleets.Add(Hunt(1, offered: false, fighting: false));
            st.PendingFleets.Add(Hunt(2, offered: true, fighting: false));
            st.PendingFleets.Add(Hunt(3, offered: true, fighting: true));
            List<KeyValuePair<long, string>> engaged = PlayerHunts.Engaged(new List<FactionState> { st });
            Assert.Equal(new long[] { 2, 3 }, engaged.Select(e => e.Key).ToArray());
            Assert.All(engaged, e => Assert.Equal(Pirate, e.Value));
            Assert.Null(PlayerHunts.Engaged(new List<FactionState> { new FactionState { Tag = Owner } }));
        }

        private static PendingFleetAction Hunt(long pilot, bool offered, bool fighting)
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = Pirate, HuntPreyIdentityId = pilot, HuntPreyFleetId = PlayerHunts.PreyId(pilot),
                HuntOfferUtc = offered ? T0 : default(DateTime), HuntFighting = fighting,
            };
        }

        [Fact]
        public void AnAgentsSnapshot_CarriesPacts_AndItsReplyTheHuntedPilots()
        {
            var owner = new FactionState { Tag = Owner };
            owner.PactWith.Add(Partner);
            NexusNodeSnapshot sent = NexusNodeSnapshot.Build(null, new[] { owner, new FactionState { Tag = Pirate } }, 1);
            NexusNodeSnapshot got;
            Assert.True(NexusNodeSnapshot.TryDecode(sent.Encode(), out got));
            List<FactionState> factions = got.ToFactions();
            Assert.True(Diplomacy.InPactWith(factions.Single(f => f.Tag == Owner), Partner));
            Assert.Empty(factions.Single(f => f.Tag == Pirate).PactWith);

            var reply = new NexusStationReply { Hunted = new List<NexusHunted> { new NexusHunted { Steam = 76561198000000001UL, By = Pirate } } };
            Assert.False(reply.IsEmpty);
            NexusStationReply read;
            Assert.True(NexusStationReply.TryDecode(reply.Encode(), out read));
            Assert.Equal(76561198000000001UL, Assert.Single(read.Hunted).Steam);
        }
    }
}
