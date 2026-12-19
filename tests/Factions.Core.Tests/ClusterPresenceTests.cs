using System;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-689: a Nexus agent judges offline raids from the authority's players.json.</summary>
    public class ClusterPresenceTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan Slack = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan Grace = TimeSpan.FromMinutes(15);

        /// <summary>The shape PlayerIndexWriter writes: Newtonsoft defaults, UTC times, SteamIDs as strings,
        /// identity ids the authority's.</summary>
        private static string File(DateTime at)
        {
            return "{\"At\":\"" + at.ToString("o") + "\","
                   + "\"Online\":[{\"SteamId\":\"76561198000000001\",\"IdentityId\":111,\"Name\":\"Here\",\"HasPosition\":true,"
                   + "\"X\":1.0,\"Y\":2.0,\"Z\":3.0,\"Server\":2}],"
                   + "\"Known\":{"
                   + "\"76561198000000001\":{\"Name\":\"Here\",\"IdentityId\":111,\"LastSeenUtc\":\"" + at.ToString("o") + "\",\"PromoteLevel\":\"None\",\"FirstSeenUtc\":\"2026-01-01T00:00:00Z\"},"
                   + "\"76561198000000002\":{\"Name\":\"Gone\",\"IdentityId\":222,\"LastSeenUtc\":\"" + at.AddHours(-20).ToString("o") + "\",\"PromoteLevel\":\"None\",\"FirstSeenUtc\":\"2026-01-01T00:00:00Z\"}"
                   + "}}";
        }

        private const ulong Here = 76561198000000001UL, Gone = 76561198000000002UL, Stranger = 76561198000000003UL;

        [Fact]
        public void Parse_ReadsTheWritersShape()
        {
            SharedPlayerIndex index;
            Assert.True(SharedPlayerIndex.TryParse(File(T0), out index));
            Assert.Equal(T0, index.AtUtc);
            Assert.Equal(DateTimeKind.Utc, index.AtUtc.Kind);
            Assert.Equal(2, index.KnownCount);
            Assert.Equal(1, index.OnlineCount);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{\"Known\":{}}")]
        public void Parse_RefusesTextWithNoWriteTime(string text)
        {
            SharedPlayerIndex index;
            Assert.False(SharedPlayerIndex.TryParse(text, out index));
            Assert.Null(index);
        }

        [Fact]
        public void FreshFile_OnlineIsNow_KnownIsTheirLastSeen_StrangerNeverSeen()
        {
            SharedPlayerIndex index;
            SharedPlayerIndex.TryParse(File(T0), out index);
            DateTime now = T0.AddSeconds(40);
            DateTime seen;
            // Online on the latest write reads as online now, not as aged by the file's 40 s.
            Assert.Equal(PresenceAnswer.Seen, index.LastSeen(Here, now, MaxAge, out seen));
            Assert.Equal(now, seen);
            Assert.Equal(PresenceAnswer.Seen, index.LastSeen(Gone, now, MaxAge, out seen));
            Assert.Equal(T0.AddHours(-20), seen);
            Assert.Equal(PresenceAnswer.NeverSeen, index.LastSeen(Stranger, now, MaxAge, out seen));
            Assert.Equal(PresenceAnswer.NeverSeen, index.LastSeen(0, now, MaxAge, out seen));
        }

        [Fact]
        public void StaleFile_AnswersUnknownForEveryone()
        {
            SharedPlayerIndex index;
            SharedPlayerIndex.TryParse(File(T0), out index);
            DateTime now = T0.AddSeconds(46);
            DateTime seen;
            Assert.False(index.IsFresh(now, MaxAge));
            Assert.Equal(PresenceAnswer.Unknown, index.LastSeen(Here, now, MaxAge, out seen));
            Assert.Equal(PresenceAnswer.Unknown, index.LastSeen(Gone, now, MaxAge, out seen));
            Assert.Equal(PresenceAnswer.Unknown, index.LastSeen(Stranger, now, MaxAge, out seen));
        }

        [Fact]
        public void Presence_OneOnlineMemberMakesTheVictimOnline()
        {
            VictimPresence p = VictimPresence.Empty();
            p.Observe(1, PresenceAnswer.Seen, T0.AddHours(-3), T0, Slack);
            p.Observe(2, PresenceAnswer.Seen, T0.AddSeconds(-10), T0, Slack);
            Assert.True(p.Online);
            Assert.True(p.Judgeable);
            Assert.Null(p.OfflineSince);
            Assert.Equal(OfflineState.Online, OfflineRaidLedger.Classify(p.OfflineSince, T0, Grace));
        }

        [Fact]
        public void Presence_AllOffline_IsOfflineSinceTheLatestMember()
        {
            VictimPresence p = VictimPresence.Empty();
            p.Observe(1, PresenceAnswer.Seen, T0.AddHours(-3), T0, Slack);
            p.Observe(2, PresenceAnswer.Seen, T0.AddMinutes(-20), T0, Slack);
            p.Observe(3, PresenceAnswer.NeverSeen, default(DateTime), T0, Slack);
            Assert.False(p.Online);
            Assert.True(p.Judgeable);
            Assert.Equal(T0.AddMinutes(-20), p.OfflineSinceUtc);
            Assert.Equal(2, p.LastMember);
            Assert.Equal(OfflineState.Offline, OfflineRaidLedger.Classify(p.OfflineSince, T0, Grace));
        }

        [Fact]
        public void Presence_NobodyKnown_ReadsLongOffline_AsOnTheAuthority()
        {
            VictimPresence p = VictimPresence.Empty();
            p.Observe(1, PresenceAnswer.NeverSeen, default(DateTime), T0, Slack);
            Assert.True(p.Judgeable);
            Assert.False(p.LastSeenKnown);
            Assert.Equal(OfflineState.Offline, OfflineRaidLedger.Classify(p.OfflineSince, T0, Grace));
        }

        /// <summary>The characteristic failure of a stale shared file: every remote member ages into
        /// offline and a defended faction reads raidable. An unreadable member blocks the verdict.</summary>
        [Fact]
        public void Presence_AnUnreadableMember_MakesAnOfflineReadingUnjudgeable()
        {
            VictimPresence p = VictimPresence.Empty();
            p.Observe(1, PresenceAnswer.Seen, T0.AddHours(-3), T0, Slack);
            p.Observe(2, PresenceAnswer.Unknown, default(DateTime), T0, Slack);
            Assert.False(p.Online);
            Assert.False(p.Judgeable);
        }

        [Fact]
        public void Presence_AnOnlineMember_IsJudgeableWhateverElseIsUnknown()
        {
            VictimPresence p = VictimPresence.Empty();
            p.Observe(1, PresenceAnswer.Unknown, default(DateTime), T0, Slack);
            p.Observe(2, PresenceAnswer.Seen, T0, T0, Slack);
            Assert.True(p.Online);
            Assert.True(p.Judgeable);
        }

        /// <summary>End to end on an agent: a stale file reads as unknown, so nothing is judged; once the
        /// authority writes again, the long-gone faction is offline and the first hit begins a raid.</summary>
        [Fact]
        public void Agent_StaleFileJudgesNothing_FreshFileJudgesTheRaid()
        {
            FactionTuning t = TestSupport.Tuning();
            SharedPlayerIndex stale;
            SharedPlayerIndex.TryParse(File(T0.AddMinutes(-5)), out stale);
            VictimPresence p = VictimPresence.Empty();
            DateTime seen;
            p.Observe(222, stale.LastSeen(Gone, T0, MaxAge, out seen), seen, T0, Slack);
            Assert.False(p.Judgeable);

            SharedPlayerIndex fresh;
            SharedPlayerIndex.TryParse(File(T0.AddSeconds(-8)), out fresh);
            p = VictimPresence.Empty();
            p.Observe(222, fresh.LastSeen(Gone, T0, MaxAge, out seen), seen, T0, Slack);
            Assert.True(p.Judgeable);
            OfflineState state = OfflineRaidLedger.Classify(p.OfflineSince, T0,
                                                            TimeSpan.FromMinutes(t.OfflineRaidGraceMinutes));
            Assert.Equal(OfflineState.Offline, state);
            var ledger = new OfflineRaidLedger();
            Assert.True(ledger.Hit(101, 222, "VIC", 1, 100, 0, state, T0, t).Began);
        }
    }
}
