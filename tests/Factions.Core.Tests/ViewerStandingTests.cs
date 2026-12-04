using System.Collections.Generic;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// FAC-575 part 1: who the player is to the server (<see cref="WireViewerStanding"/>), the role
    /// rule the host computes it with, the sentences the client shows, and HUD-8's owner tag on node
    /// and fleet contacts.
    /// </summary>
    public class ViewerStandingTests
    {
        [Theory]
        [InlineData(WireViewerRole.NoFaction, "", false)]
        [InlineData(WireViewerRole.Unregistered, "NEWB", true)]
        [InlineData(WireViewerRole.NpcFaction, "SPRT", false)]
        [InlineData(WireViewerRole.Member, "ACME", false)]
        [InlineData(WireViewerRole.Leader, "ACME", true)]
        public void Standing_RoundTrips(WireViewerRole role, string tag, bool leads)
        {
            byte[] data = FactionsWire.WriteViewerStanding(new WireViewerStanding { Role = role, FactionTag = tag, Leads = leads });

            WireViewerStanding read;
            Assert.True(FactionsWire.TryReadViewerStanding(data, out read));
            Assert.Equal(role, read.Role);
            Assert.Equal(tag, read.FactionTag);
            Assert.Equal(leads, read.Leads);
        }

        [Fact]
        public void Standing_RejectsARoleThisClientDoesNotKnow()
        {
            byte[] data = FactionsWire.WriteViewerStanding(new WireViewerStanding { Role = WireViewerRole.Leader, FactionTag = "ACME" });
            // Header is ushort kind + int version; the role byte follows it.
            data[6] = 5;
            WireViewerStanding read;
            Assert.False(FactionsWire.TryReadViewerStanding(data, out read));
        }

        [Fact]
        public void Standing_RejectsAnotherKind()
        {
            byte[] data = FactionsWire.WriteTrafficVoicePreference(WireTrafficVoicePreference.Voice);
            WireViewerStanding read;
            Assert.False(FactionsWire.TryReadViewerStanding(data, out read));
        }

        [Fact]
        public void Role_FollowsWhatTheServerReads()
        {
            Assert.Equal(WireViewerRole.NoFaction, ViewerText.Role(null, false, false, false, false));
            Assert.Equal(WireViewerRole.NoFaction, ViewerText.Role("", false, false, true, true));
            // A player-made tag Factions has never registered: no node yet.
            Assert.Equal(WireViewerRole.Unregistered, ViewerText.Role("NEWB", false, false, true, true));
            // An SE NPC faction Factions does not run, and one it runs: both NPC to the player.
            Assert.Equal(WireViewerRole.NpcFaction, ViewerText.Role("SPRT", false, false, false, false));
            Assert.Equal(WireViewerRole.NpcFaction, ViewerText.Role("MINE", true, false, false, true));
            Assert.Equal(WireViewerRole.Member, ViewerText.Role("ACME", true, true, true, false));
            Assert.Equal(WireViewerRole.Leader, ViewerText.Role("ACME", true, true, true, true));
        }

        [Fact]
        public void CommandBlocked_IsNullOnlyForALeader()
        {
            Assert.Null(ViewerText.CommandBlocked(WireViewerRole.Leader, "ACME"));
            Assert.Equal(ViewerText.LeaderOnly("ACME"), ViewerText.CommandBlocked(WireViewerRole.Member, "ACME"));
            Assert.Contains("not in a faction", ViewerText.CommandBlocked(WireViewerRole.NoFaction, ""));
            Assert.Contains("[NEWB] holds no node", ViewerText.CommandBlocked(WireViewerRole.Unregistered, "NEWB"));
            Assert.Contains("[SPRT] is an NPC faction", ViewerText.CommandBlocked(WireViewerRole.NpcFaction, "SPRT"));
        }

        [Fact]
        public void FactionBlocked_LetsAMemberRead()
        {
            Assert.Null(ViewerText.FactionBlocked(WireViewerRole.Member, "ACME"));
            Assert.Null(ViewerText.FactionBlocked(WireViewerRole.Leader, "ACME"));
        }

        [Fact]
        public void LeaderOnly_IsTheServersRefusalSentence()
        {
            // PlayerAuthority.SpendRefusal returns this text; the client's greyed buttons show it.
            Assert.Equal("Only a leader of [ACME] can spend its treasury or components, or change what it is set to spend.",
                         ViewerText.LeaderOnly("ACME"));
        }

        [Fact]
        public void ExpandBlocked_OpensToTheLeaderOfAnUnregisteredFaction()
        {
            // Expand is the purchase that registers a faction, so the role alone cannot gate it.
            Assert.Null(ViewerText.ExpandBlocked(WireViewerRole.Unregistered, "NEWB", true));
            Assert.Contains("Only a leader of [NEWB]", ViewerText.ExpandBlocked(WireViewerRole.Unregistered, "NEWB", false));
            Assert.Null(ViewerText.ExpandBlocked(WireViewerRole.Leader, "ACME", true));
            Assert.NotNull(ViewerText.ExpandBlocked(WireViewerRole.Member, "ACME", false));
            Assert.NotNull(ViewerText.ExpandBlocked(WireViewerRole.NpcFaction, "SPRT", true));
            Assert.NotNull(ViewerText.ExpandBlocked(WireViewerRole.NoFaction, "", true));
        }

        [Fact]
        public void ViewerTexts_AreAscii()
        {
            var texts = new List<string>
            {
                ViewerText.LeaderOnly("ACME"),
                ViewerText.ExpandBlocked(WireViewerRole.Member, "ACME", false),
                ViewerText.ActingAs(WireViewerRole.Member, "ACME"),
                ViewerText.ActingAs(WireViewerRole.Leader, "ACME"),
            };
            foreach (WireViewerRole role in new[] { WireViewerRole.NoFaction, WireViewerRole.Unregistered, WireViewerRole.NpcFaction })
                texts.Add(ViewerText.FactionBlocked(role, "TAG"));
            foreach (string text in texts)
                foreach (char ch in text)
                    Assert.True(ch < 128, "non-ASCII in: " + text);
        }

        [Fact]
        public void ContactOwnerTag_RidesOnNodeAndFleetButNotOnGrid()
        {
            var present = new List<WireContact>
            {
                new WireContact { Key = "node:a", Kind = 3, Label = "a", OwnerTag = "ACME", DisplayName = "Alpha" },
                new WireContact { Key = "fleet:f", Kind = FactionsWire.ContactKindFleet, Label = "f", OwnerTag = "SPRT", FleetKind = 2, ConvoySize = 3 },
                // A grid's owner is the relation/identity the grid fields already carry: no tag.
                new WireContact { Key = "grid:1", Kind = FactionsWire.ContactKindGrid, Label = "g", OwnerTag = "IGNORED", DisplayName = "Hauler" },
                // Below Identity the host withholds it; null writes as empty.
                new WireContact { Key = "node:b", Kind = 3, Label = "b", OwnerTag = null, DisplayName = "" },
            };
            byte[] data = FactionsWire.WriteScannerContacts(present, new List<string> { "node:gone" }, false);

            List<WireContact> read;
            List<string> removed;
            bool reset;
            Assert.True(FactionsWire.TryReadScannerContacts(data, out read, out removed, out reset));
            Assert.Equal(4, read.Count);
            Assert.Equal("ACME", read[0].OwnerTag);
            Assert.Equal("Alpha", read[0].DisplayName);
            Assert.Equal("SPRT", read[1].OwnerTag);
            Assert.Equal(3, read[1].ConvoySize);
            Assert.Equal("", read[2].OwnerTag);
            Assert.Equal("Hauler", read[2].DisplayName);
            Assert.Equal("", read[3].OwnerTag);
            Assert.Equal("node:b", read[3].Key);
            // The removal list behind the contacts proves the framing held.
            Assert.Equal(new[] { "node:gone" }, removed);
        }
    }
}
