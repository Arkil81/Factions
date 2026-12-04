using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    public class RostersWireTests
    {
        [Fact]
        public void ASnapshot_RoundTrips()
        {
            var s = new WireRosters
            {
                Ok = true, Reason = "", RosterCap = 512,
                Rosters = new[]
                {
                    new WireRoster
                    {
                        Id = "R-001", Name = "Home", Duty = "Defend", Squadrons = 3, HomeNodeId = "", HomeLabel = "", TargetNodeId = "N1", TargetLabel = "Kestrel",
                        Priority = 2, Slots = new[] { new WireRosterSlot { PrefabId = "Warship", Count = 1, Have = 2 } },
                    },
                },
                Hulls = new[] { new WireHull { Id = "H1", Name = "Iron Vigil", PrefabId = "Warship", State = "Parked", Where = "N1", WhereLabel = "Kestrel", RosterId = "R-001", Manual = true } },
                Designs = new[] { "Warship", "Gunship" },
            };

            WireRosters back;
            Assert.True(FactionsWire.TryReadRosters(FactionsWire.WriteRosters(s), out back));

            Assert.Equal(512, back.RosterCap);
            WireRoster r = Assert.Single(back.Rosters);
            Assert.Equal("R-001|Home|Defend|3|N1|2", r.Id + "|" + r.Name + "|" + r.Duty + "|" + r.Squadrons + "|" + r.TargetNodeId + "|" + r.Priority);
            Assert.Equal(2, Assert.Single(r.Slots).Have);
            WireHull h = Assert.Single(back.Hulls);
            Assert.Equal("H1|Iron Vigil|Warship|Parked|N1|R-001", h.Id + "|" + h.Name + "|" + h.PrefabId + "|" + h.State + "|" + h.Where + "|" + h.RosterId);
            Assert.True(h.Manual);
            Assert.Equal(new[] { "Warship", "Gunship" }, back.Designs);
            Assert.Equal("Kestrel", r.TargetLabel);
            Assert.Equal("Kestrel", h.WhereLabel);
        }

        [Fact]
        public void ACommand_AndItsResult_RoundTrip()
        {
            string[] tokens;
            Assert.True(FactionsWire.TryReadRosterCommandRequest(
                FactionsWire.WriteRosterCommandRequest(new[] { "assign", "R-001", "H1,H2" }), out tokens));
            Assert.Equal(new[] { "assign", "R-001", "H1,H2" }, tokens);

            WireRosterCommandResult res;
            Assert.True(FactionsWire.TryReadRosterCommandResult(FactionsWire.WriteRosterCommandResult(
                new WireRosterCommandResult { Ok = true, Text = "done", RosterId = "R-001" }), out res));
            Assert.Equal("done", res.Text);
            Assert.Equal("R-001", res.RosterId);
        }

        [Fact]
        public void AWrongKind_IsRefused()
        {
            WireRosters s;
            Assert.False(FactionsWire.TryReadRosters(FactionsWire.WriteRostersRequest(true), out s));
        }
    }
}
