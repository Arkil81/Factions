using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Slice 2 of docs/player-base-raids.md: a player act is kept against the player's owner key on
    /// the faction it was done to, folds repeats, is bounded and persisted, and is read back by owner
    /// key inside a window. The shooter is named by the identity resolved when the hit landed.
    /// </summary>
    public sealed class PlayerActTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        private const string Alice = "f144115188075855900";
        private const string Bob = "i144115188075856002";

        private static PlayerAct Act(FactionState st, string owner, PlayerActKind kind, string place, DateTime at, int cap = 32)
        {
            return FightLedger.RecordPlayerAct(st, owner, 77, kind, place, at, cap);
        }

        [Fact]
        public void AnAct_IsRecordedAgainstTheOwnerKey()
        {
            var st = new FactionState { Tag = "ISBT" };
            PlayerAct a = Act(st, Alice, PlayerActKind.HullDestroyed, "N007", T0);

            Assert.Equal(1, a.Count);
            PlayerAct kept = Assert.Single(st.PlayerActs);
            Assert.Equal(Alice, kept.OwnerKey);
            Assert.Equal(PlayerActKind.HullDestroyed, kept.Kind);
            Assert.Equal("N007", kept.Place);
            Assert.Equal(77, kept.IdentityId);
            Assert.Equal(T0, kept.FirstUtc);
        }

        [Fact]
        public void ARepeat_FoldsIntoOneRecord_AnotherPlaceOrKindDoesNot()
        {
            var st = new FactionState { Tag = "ISBT" };
            Act(st, Alice, PlayerActKind.HullDestroyed, "N007", T0);
            PlayerAct again = Act(st, Alice, PlayerActKind.HullDestroyed, "N007", T0.AddMinutes(3));
            Act(st, Alice, PlayerActKind.HullDestroyed, "N070", T0.AddMinutes(4));
            Act(st, Alice, PlayerActKind.HullGround, "N007", T0.AddMinutes(5));

            Assert.Equal(2, again.Count);
            Assert.Equal(T0.AddMinutes(3), again.Utc);
            Assert.Equal(T0, again.FirstUtc);
            Assert.Equal(3, st.PlayerActs.Count);
        }

        [Fact]
        public void PastTheCap_TheLeastRecentActGoes()
        {
            var st = new FactionState { Tag = "ISBT" };
            Act(st, Alice, PlayerActKind.HullDestroyed, "N1", T0, cap: 2);
            Act(st, Bob, PlayerActKind.HullDestroyed, "N2", T0.AddMinutes(1), cap: 2);
            Act(st, Alice, PlayerActKind.HullDestroyed, "N1", T0.AddMinutes(2), cap: 2);   // refreshes N1
            Act(st, Bob, PlayerActKind.Occupation, "N3", T0.AddMinutes(3), cap: 2);

            Assert.Equal(2, st.PlayerActs.Count);
            Assert.DoesNotContain(st.PlayerActs, a => a.Place == "N2");
        }

        [Fact]
        public void NoVictimOrNoOwner_RecordsNothing()
        {
            Assert.Equal(0, FightLedger.RecordPlayerAct(null, Alice, 1, PlayerActKind.HullDestroyed, null, T0, 32).Count);
            var st = new FactionState { Tag = "ISBT" };
            Assert.Equal(0, FightLedger.RecordPlayerAct(st, null, 1, PlayerActKind.HullDestroyed, null, T0, 32).Count);
            Assert.Empty(st.PlayerActs);
        }

        [Fact]
        public void RecentPlayerAttackers_AreTheOwnerKeysInsideTheWindow_AndLeaveRecentAttackersAlone()
        {
            var st = new FactionState { Tag = "ISBT" };
            Act(st, Alice, PlayerActKind.HullDestroyed, "N1", T0);
            Act(st, Bob, PlayerActKind.HullGround, null, T0.AddHours(5));
            DateTime now = T0.AddHours(6);

            HashSet<string> recent = FightLedger.RecentPlayerAttackers(st, now.AddHours(-4));
            Assert.Equal(new[] { Bob }, recent);
            Assert.Equal(2, FightLedger.RecentPlayerAttackers(st, T0).Count);
            Assert.Empty(FightLedger.RecentAttackers(st, T0));
        }

        [Fact]
        public void ActsSurviveTheBrainFile_AndAnEmptyLedgerWritesNothing()
        {
            var st = new FactionState { Tag = "ISBT" };
            Assert.Null(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10).PlayerActs);

            Act(st, Alice, PlayerActKind.HullDestroyed, "N007", T0);
            Act(st, Alice, PlayerActKind.HullDestroyed, "N007", T0.AddMinutes(2));
            Act(st, Bob, PlayerActKind.Occupation, null, T0.AddMinutes(5));

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            Assert.Contains("\"Kind\":\"HullDestroyed\"", json);
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());

            Assert.Equal(2, back.PlayerActs.Count);
            PlayerAct a = back.PlayerActs.Find(x => x.OwnerKey == Alice);
            Assert.Equal(2, a.Count);
            Assert.Equal("N007", a.Place);
            Assert.Equal(77, a.IdentityId);
            Assert.Equal(T0, a.FirstUtc);
            Assert.Equal(T0.AddMinutes(2), a.Utc);
            Assert.Null(back.PlayerActs.Find(x => x.OwnerKey == Bob).Place);
        }

        [Fact]
        public void AnActOfAKindThisBuildDoesNotKnow_IsSkippedOnLoad()
        {
            var doc = new BrainDoc
            {
                Tag = "ISBT",
                PlayerActs = new List<PlayerActDoc>
                {
                    new PlayerActDoc { Owner = Alice, Kind = "Bribery", N = 1, First = T0, T = T0 },
                    new PlayerActDoc { Owner = Alice, Kind = "9", N = 1, First = T0, T = T0 },
                    new PlayerActDoc { Owner = Bob, Kind = "HullGround", N = 0, First = T0, T = T0 },
                },
            };
            FactionState back = FactionStore.ApplyBrainDoc(doc, new SpatialGraph());

            PlayerAct a = Assert.Single(back.PlayerActs);
            Assert.Equal(PlayerActKind.HullGround, a.Kind);
            Assert.Equal(1, a.Count);
        }

        [Fact]
        public void Describe_ListsActsAndMarksTheRecentOnes()
        {
            var isbt = new FactionState { Tag = "ISBT" };
            Act(isbt, Alice, PlayerActKind.HullDestroyed, "N007", T0);
            Act(isbt, Bob, PlayerActKind.HullGround, null, T0.AddHours(-10));
            var states = new List<FactionState> { isbt, new FactionState { Tag = "UNGD" } };

            string all = FightLedger.DescribePlayerActs(states, null, T0.AddMinutes(30), 14400);
            Assert.StartsWith("acts: factions=1 acts=2 recent=1 windowH=4", all);
            Assert.Contains("ISBT owner=" + Alice + " kind=HullDestroyed place=N007 count=1 identity=77 agoMin=30", all);
            Assert.Contains("owner=" + Bob + " kind=HullGround place=- ", all);
            Assert.StartsWith("acts: factions=0 acts=0 recent=0 windowH=4 tag=UNGD", FightLedger.DescribePlayerActs(states, "UNGD", T0, 14400));
        }

        [Fact]
        public void IncomingFire_NamesTheIdentityThatFired_AndKeepsItThroughAnUnresolvedHit()
        {
            var fire = new IncomingFire();
            fire.Record(1, 500, 900, 10, T0);
            fire.Record(1, 500, 0, 10, T0.AddSeconds(1));         // a hit that resolved nobody
            fire.Record(1, 600, 10, T0.AddSeconds(2));             // the old overload: no identity

            Assert.Equal(900, fire.AttackerIdentityOf(1, 500));
            Assert.Equal(0, fire.AttackerIdentityOf(1, 600));
            Assert.Equal(0, fire.AttackerIdentityOf(2, 500));

            long grid, identity;
            DateTime at;
            Assert.True(fire.TryLastHit(1, g => g == 600, out grid, out identity, out at));
            Assert.Equal(500, grid);
            Assert.Equal(900, identity);
            Assert.Equal(T0.AddSeconds(1), at);
        }

        [Fact]
        public void TheAgentReportCarriesItsActs()
        {
            var report = new NexusAgentReport
            {
                Version = NexusAgentReport.CurrentVersion,
                Acts = new List<NexusPlayerAct>
                {
                    new NexusPlayerAct { Identity = 77, Faction = 144115188075855900, Victim = "ISBT", Kind = "HullGround", Hull = 42 },
                },
            };
            Assert.False(report.IsEmpty);

            NexusAgentReport back;
            Assert.True(NexusAgentReport.TryDecode(report.Encode(), out back));
            NexusPlayerAct a = Assert.Single(back.Acts);
            Assert.Equal(77, a.Identity);
            Assert.Equal("ISBT", a.Victim);
            Assert.Equal("HullGround", a.Kind);
            Assert.Equal(42, a.Hull);
            Assert.Null(a.Place);
        }
    }
}
