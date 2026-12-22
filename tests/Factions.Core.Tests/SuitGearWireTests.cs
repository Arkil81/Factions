using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The suit gear messages: additive kinds behind their own bit, so a round trip is what shows
    /// that both sides agree on their shape.</summary>
    public class SuitGearWireTests
    {
        [Fact]
        public void TheRequestRoundTrips()
        {
            long terminal, max;
            string id;
            Assert.True(FactionsWire.TryReadSuitGearRequest(FactionsWire.WriteSuitGearRequest(11, "buy heavy", 65130), out terminal, out id, out max));
            Assert.Equal(11L, terminal);
            Assert.Equal("buy heavy", id);
            Assert.Equal(65130L, max);
        }

        [Fact]
        public void TheReplyRoundTripsAndATruncatedOneIsRefused()
        {
            byte[] data = FactionsWire.WriteSuitGearReply(new WireSuitGearReply
            {
                TerminalEntityId = 7, Ok = true, Worn = "You wear no gear.", Station = "Hub", Balance = 10000,
                Rows = new[]
                {
                    new WireSuitGearRow { Id = "buy light", Name = "Light plating", Effect = "e", Credits = 7250 },
                    new WireSuitGearRow { Id = "train", Name = "Training", Note = "full" },
                },
            });
            WireSuitGearReply r;
            Assert.True(FactionsWire.TryReadSuitGearReply(data, out r));
            Assert.Equal(7L, r.TerminalEntityId);
            Assert.True(r.Ok);
            Assert.Equal(10000L, r.Balance);
            Assert.Equal(2, r.Rows.Length);
            Assert.Equal(7250L, r.Rows[0].Credits);
            Assert.Equal("full", r.Rows[1].Note);
            System.Array.Resize(ref data, data.Length - 3);
            Assert.False(FactionsWire.TryReadSuitGearReply(data, out r));
        }

        [Fact]
        public void AnAgentServesItToItsOwnPlayers()
        {
            Assert.NotEqual(WireFeatures.None, UplinkFeatureSets.AgentServed & WireFeatures.SuitGear);
            Assert.NotEqual(WireFeatures.None, UplinkFeatureSets.RemoteWithheld & WireFeatures.SuitGear);
        }
    }
}
