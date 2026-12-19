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
        public void TheLaunchableLoadout_RoundTrips_AndARosterWithoutOneStillReads()
        {
            var s = new WireRosters
            {
                Ok = true, Reason = "", RosterCap = 512,
                Rosters = new[]
                {
                    new WireRoster
                    {
                        Id = "R-001", Duty = "Raid", Slots = new[] { new WireRosterSlot { PrefabId = "F16x", Count = 700 } },
                        HasArmament = true, ArmShips = 700, Armable = 434, ArmShortKey = "NATO_25x184mm", ArmNeeded = 22400, ArmHeld = 13900,
                    },
                    new WireRoster { Id = "R-002", Duty = "Guard", Slots = new WireRosterSlot[0] },
                },
            };

            WireRosters back;
            Assert.True(FactionsWire.TryReadRosters(FactionsWire.WriteRosters(s), out back));

            WireRoster r = back.Rosters[0];
            Assert.True(r.HasArmament);
            Assert.Equal("700|434|NATO_25x184mm|22400|13900", r.ArmShips + "|" + r.Armable + "|" + r.ArmShortKey + "|" + r.ArmNeeded + "|" + r.ArmHeld);
            Assert.Equal(700, Assert.Single(r.Slots).Count);
            Assert.False(back.Rosters[1].HasArmament);
            Assert.Equal("R-002|Guard", back.Rosters[1].Id + "|" + back.Rosters[1].Duty);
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
        public void DesignStats_RoundTrip()
        {
            var s = new WireRosters
            {
                Ok = true, Reason = "", Rosters = new WireRoster[0], Hulls = new WireHull[0], Designs = new[] { "Hauler" },
                Stations = new WireRosterStation[0],
                DesignInfo = new[]
                {
                    new WireRosterDesign
                    {
                        PrefabId = "Hauler", Label = "Mule", Own = false, HasStats = true,
                        Stats = new WireBuildPrefab
                        {
                            Roles = new[] { "Trade", "Mine" }, GridSize = "Large", Propulsion = "atmo+hydro",
                            CargoLiters = 120000, Dps = 12.5, DrillYieldScore = 3.25, BomUnits = 3400, CanFlyFromHere = true,
                        },
                    },
                    new WireRosterDesign { PrefabId = "Bare", Label = "Bare", HasStats = false },
                },
            };
            WireRosters back;
            Assert.True(FactionsWire.TryReadRosters(FactionsWire.WriteRosters(s), out back));
            Assert.Equal(2, back.DesignInfo.Length);
            WireRosterDesign d = back.DesignInfo[0];
            Assert.True(d.HasStats);
            Assert.Equal("Hauler", d.Stats.PrefabId);
            Assert.Equal("Mule", d.Stats.Label);
            Assert.Equal(new[] { "Trade", "Mine" }, d.Stats.Roles);
            Assert.Equal("Large", d.Stats.GridSize);
            Assert.Equal("atmo+hydro", d.Stats.Propulsion);
            Assert.Equal(120000, d.Stats.CargoLiters);
            Assert.Equal(12.5, d.Stats.Dps);
            Assert.Equal(3.25, d.Stats.DrillYieldScore);
            Assert.Equal(3400, d.Stats.BomUnits);
            Assert.True(d.Stats.CanFlyFromHere);
            Assert.False(back.DesignInfo[1].HasStats);
            Assert.Equal("Bare", back.DesignInfo[1].Label);
        }

        /// <summary>A design record as a server before the stats wrote it — PrefabId, Label, Own and
        /// nothing after — reads with no stats rather than failing.</summary>
        [Fact]
        public void ADesignRecordWithoutStats_ReadsAsNoStats()
        {
            var s = new WireRosters
            {
                Ok = true, Reason = "", Rosters = new WireRoster[0], Hulls = new WireHull[0], Designs = new[] { "Drill" },
                Stations = new WireRosterStation[0],
                DesignInfo = new[] { new WireRosterDesign { PrefabId = "Drill", Label = "Rock Biter", Own = true, HasStats = false } },
            };
            byte[] full = FactionsWire.WriteRosters(s);
            // The design record is the payload's last: "Drill" (6) + "Rock Biter" (11) + Own (1) + HasStats (1).
            const int body = 19;
            int lengthAt = full.Length - body - 1;
            Assert.Equal(body, full[lengthAt]);
            byte[] old = new byte[full.Length - 1];
            System.Array.Copy(full, old, old.Length);
            old[lengthAt] = body - 1;

            WireRosters back;
            Assert.True(FactionsWire.TryReadRosters(old, out back));
            WireRosterDesign d = Assert.Single(back.DesignInfo);
            Assert.Equal("Rock Biter", d.Label);
            Assert.True(d.Own);
            Assert.False(d.HasStats);
        }

        [Fact]
        public void AWrongKind_IsRefused()
        {
            WireRosters s;
            Assert.False(FactionsWire.TryReadRosters(FactionsWire.WriteRostersRequest(true), out s));
        }
    }
}
