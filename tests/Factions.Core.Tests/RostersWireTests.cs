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
        public void ASlotsFitWarnings_RoundTrip_AndTheNextRosterStillReads()
        {
            var s = new WireRosters
            {
                Ok = true, Reason = "", RosterCap = 512,
                Rosters = new[]
                {
                    new WireRoster
                    {
                        Id = "R-001", Duty = "Mine", Slots = new[]
                        {
                            new WireRosterSlot { PrefabId = "Weak", Count = 1, Fit = "partial_load", FitText = "lifts home about 40% of its hold" },
                            new WireRosterSlot { PrefabId = "Lifter", Count = 2 },
                        },
                    },
                    new WireRoster { Id = "R-002", Duty = "Guard", Slots = new WireRosterSlot[0] },
                },
            };

            WireRosters back;
            Assert.True(FactionsWire.TryReadRosters(FactionsWire.WriteRosters(s), out back));

            Assert.Equal(2, back.Rosters.Length);
            Assert.Equal("partial_load", back.Rosters[0].Slots[0].Fit);
            Assert.Equal("lifts home about 40% of its hold", back.Rosters[0].Slots[0].FitText);
            Assert.Equal("", back.Rosters[0].Slots[1].Fit);
            Assert.Equal(2, back.Rosters[0].Slots[1].Count);
            Assert.Equal("R-002", back.Rosters[1].Id);
        }

        [Fact]
        public void AFitRequest_AndItsResult_RoundTrip()
        {
            string home;
            string[] designs;
            Assert.True(FactionsWire.TryReadRosterFitRequest(
                FactionsWire.WriteRosterFitRequest("N12", new[] { "Weak", "Lifter" }), out home, out designs));
            Assert.Equal("N12", home);
            Assert.Equal(new[] { "Weak", "Lifter" }, designs);

            var fits = new[]
            {
                new WireRosterFit { PrefabId = "Weak", Deposits = 5, Reachable = 5, MedianLoadPercent = 40,
                                    Fit = "partial_load", FitText = "lifts home about 40% of its hold" },
                new WireRosterFit { PrefabId = "Lifter", Deposits = 5, Reachable = 5, MedianLoadPercent = 100, Fit = "", FitText = "" },
            };
            WireRosterFit[] back;
            Assert.True(FactionsWire.TryReadRosterFitResult(FactionsWire.WriteRosterFitResult("N12", fits), out home, out back));
            Assert.Equal("N12", home);
            Assert.Equal(2, back.Length);
            Assert.Equal("Weak|5|5|40|partial_load|lifts home about 40% of its hold",
                back[0].PrefabId + "|" + back[0].Deposits + "|" + back[0].Reachable + "|" + back[0].MedianLoadPercent
                + "|" + back[0].Fit + "|" + back[0].FitText);
            Assert.Equal(100, back[1].MedianLoadPercent);
            Assert.Equal("", back[1].Fit);
        }

        [Fact]
        public void AFitRequest_OverTheDesignBound_IsCut_AndAnEmptyResultReads()
        {
            var many = new string[FactionsWire.MaxRosterFitDesigns + 5];
            for (int i = 0; i < many.Length; i++) many[i] = "D" + i;
            string home;
            string[] designs;
            Assert.True(FactionsWire.TryReadRosterFitRequest(FactionsWire.WriteRosterFitRequest("N1", many), out home, out designs));
            Assert.Equal(FactionsWire.MaxRosterFitDesigns, designs.Length);

            WireRosterFit[] back;
            Assert.True(FactionsWire.TryReadRosterFitResult(FactionsWire.WriteRosterFitResult("N1", new WireRosterFit[0]), out home, out back));
            Assert.Empty(back);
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
