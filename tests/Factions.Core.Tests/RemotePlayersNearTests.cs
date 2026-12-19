using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The authority's player-near checks for players on agents: a reported position is in metres
    /// and a check is in km, only a player their server reported an identity for can be whispered,
    /// and a station-traffic notice keeps its flag across the relay.
    /// </summary>
    public class RemotePlayersNearTests
    {
        private static RemotePlayer P(ulong steam, long identity, double xKm, double yKm = 0, double zKm = 0)
        {
            return new RemotePlayer
            {
                SteamId = steam, IdentityId = identity, HomeServerId = 2,
                PositionM = new Vec3(xKm * 1000.0, yKm * 1000.0, zKm * 1000.0),
            };
        }

        [Fact]
        public void Any_ReadsReportedMetresAgainstAKmRadius()
        {
            var remote = new List<RemotePlayer> { P(1, 11, 1002.5) };
            Assert.True(RemotePlayersNear.Any(remote, new Vec3(1000, 0, 0), 3.0));
            Assert.False(RemotePlayersNear.Any(remote, new Vec3(1000, 0, 0), 2.0));
            Assert.False(RemotePlayersNear.Any(remote, new Vec3(-1000, 0, 0), 3.0));
        }

        [Fact]
        public void Any_IsFalseForNoReport()
        {
            Assert.False(RemotePlayersNear.Any(null, new Vec3(0, 0, 0), 10));
            Assert.False(RemotePlayersNear.Any(new List<RemotePlayer>(), new Vec3(0, 0, 0), 10));
        }

        [Fact]
        public void SteamIds_AreThePlayersInRange_Once()
        {
            var remote = new List<RemotePlayer>
            {
                P(1, 11, 0.5), P(2, 12, 0, 2.9), P(3, 13, 3.1), P(1, 11, 0.6),
            };
            IList<ulong> ids = RemotePlayersNear.SteamIds(remote, new Vec3(0, 0, 0), 3.0);
            Assert.Equal(new List<ulong> { 1, 2 }, new List<ulong>(ids));
        }

        [Fact]
        public void SteamIds_SkipAPlayerWithNoReportedIdentity()
        {
            // A notice to an agent's player names them by the identity that agent reported; without
            // one it could not be shown, so they are not counted as whisperable.
            var remote = new List<RemotePlayer> { P(1, 0, 0.1), P(0, 12, 0.1), P(3, 13, 0.1) };
            IList<ulong> ids = RemotePlayersNear.SteamIds(remote, new Vec3(0, 0, 0), 3.0);
            Assert.Equal(new List<ulong> { 3 }, new List<ulong>(ids));
            Assert.True(RemotePlayersNear.Any(remote, new Vec3(0, 0, 0), 3.0));
        }

        [Fact]
        public void SteamIds_NoneInRange_IsEmpty()
        {
            var remote = new List<RemotePlayer> { P(1, 11, 50) };
            Assert.Empty(RemotePlayersNear.SteamIds(remote, new Vec3(0, 0, 0), 3.0));
            Assert.Empty(RemotePlayersNear.SteamIds(null, new Vec3(0, 0, 0), 3.0));
        }

        [Fact]
        public void TrafficNotice_KeepsItsFlagAcrossTheReply()
        {
            var reply = new NexusStationReply
            {
                Notices = new List<NexusNotice>
                {
                    new NexusNotice { Identity = 9, Text = "A [ABC] patrol has taken up position.", Chat = true, Author = "Fleet Traffic", Traffic = true },
                    new NexusNotice { Identity = 9, Text = "plain", Chat = true },
                },
            };
            NexusStationReply back;
            Assert.True(NexusStationReply.TryDecode(reply.Encode(), out back));
            Assert.Equal(2, back.Notices.Count);
            Assert.True(back.Notices[0].Traffic);
            Assert.Equal("Fleet Traffic", back.Notices[0].Author);
            Assert.False(back.Notices[1].Traffic);
        }
    }
}
