using System;
using System.Collections.Generic;
using Factions;
using Xunit;

namespace Factions.Core.Tests
{
    public class RadarClientPingsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData("SONAR_PING_REQUEST", RadarClientPings.Ore)]
        [InlineData("SPACE_SONAR_PING_REQUEST", RadarClientPings.Space)]
        [InlineData("CONTAINER_PING_REQUEST", RadarClientPings.Container)]
        [InlineData("GRID_PING_REQUEST", RadarClientPings.Grid)]
        [InlineData("ORE_HEARTBEAT", -1)]
        [InlineData("SONAR_TELEMETRY", -1)]
        [InlineData(null, -1)]
        public void KindOf_NamesOnlyTheFourPingRequests(string header, int kind)
        {
            Assert.Equal(kind, RadarClientPings.KindOf(header));
        }

        [Fact]
        public void APingIsKeptUntilItsExpiry_ThenTakenOnce()
        {
            var p = new RadarClientPings();
            p.Sent(RadarClientPings.Ore, 42, T0);
            var got = new List<KeyValuePair<int, long>>();

            p.TakeExpired(T0 + RadarClientPings.Expiry - TimeSpan.FromSeconds(1), got);
            Assert.Empty(got);
            Assert.Equal(1, p.Count);

            p.TakeExpired(T0 + RadarClientPings.Expiry, got);
            Assert.Equal(new[] { new KeyValuePair<int, long>(RadarClientPings.Ore, 42) }, got);
            Assert.Equal(0, p.Count);

            got.Clear();
            p.TakeExpired(T0 + TimeSpan.FromHours(1), got);
            Assert.Empty(got);
        }

        [Fact]
        public void ASecondRequestRestartsTheClock()
        {
            var p = new RadarClientPings();
            p.Sent(RadarClientPings.Space, 7, T0);
            p.Sent(RadarClientPings.Space, 7, T0 + TimeSpan.FromSeconds(20));
            var got = new List<KeyValuePair<int, long>>();

            p.TakeExpired(T0 + RadarClientPings.Expiry, got);
            Assert.Empty(got);
            p.TakeExpired(T0 + TimeSpan.FromSeconds(20) + RadarClientPings.Expiry, got);
            Assert.Single(got);
        }

        [Fact]
        public void KindsAreSeparate_AndBadInputIsIgnored()
        {
            var p = new RadarClientPings();
            p.Sent(RadarClientPings.Ore, 5, T0);
            p.Sent(RadarClientPings.Grid, 5, T0 + TimeSpan.FromSeconds(10));
            p.Sent(-1, 9, T0);
            p.Sent(RadarClientPings.Kinds, 9, T0);
            p.Sent(RadarClientPings.Ore, 0, T0);
            Assert.Equal(2, p.Count);

            var got = new List<KeyValuePair<int, long>>();
            p.TakeExpired(T0 + RadarClientPings.Expiry, got);
            Assert.Equal(new[] { new KeyValuePair<int, long>(RadarClientPings.Ore, 5) }, got);
            Assert.Equal(1, p.Count);
        }
    }
}
