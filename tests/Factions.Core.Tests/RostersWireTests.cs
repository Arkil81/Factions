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

        private static WireRosters WithSwap()
        {
            return new WireRosters
            {
                Ok = true, Reason = "", RosterCap = 512,
                Rosters = new[]
                {
                    new WireRoster
                    {
                        Id = "R-005", Duty = "Guard", Slots = new[] { new WireRosterSlot { PrefabId = "Old", Count = 200, Have = 188 } },
                        Swaps = new[]
                        {
                            new WireRosterSwap
                            {
                                From = "Old", To = "New", Cap = 5, Wanted = 200, Converted = 12, WaitingParts = 2, Working = 3, InTransit = 1,
                                Waiting = 170, WaitingAtYard = 40, Busy = 11, Vacant = 1, HoldCode = "shipyard_paused",
                                HoldText = "The shipyard at Kestrel is paused.", ShortKey = "Comp:SteelPlate", ShortNeeded = 900, ShortHeld = 100,
                                NextDoneMinutes = 14,
                            },
                        },
                    },
                    new WireRoster { Id = "R-006", Duty = "Raid", Slots = new WireRosterSlot[0] },
                },
                DesignInfo = new[]
                {
                    new WireRosterDesign { PrefabId = "New", Label = "New" },
                    new WireRosterDesign { PrefabId = "Old", Label = "Old", ReferenceOnly = true, HasStats = true, Stats = new WireBuildPrefab { Dps = 5100 } },
                },
            };
        }

        [Fact]
        public void ARunningSwap_RoundTrips_AndTheNextRosterStillReads()
        {
            WireRosters back;
            Assert.True(FactionsWire.TryReadRosters(FactionsWire.WriteRosters(WithSwap()), out back));

            WireRosterSwap x = Assert.Single(back.Rosters[0].Swaps);
            Assert.Equal("Old|New|5|200|12|2|3|1|170|40|11|1|14", x.From + "|" + x.To + "|" + x.Cap + "|" + x.Wanted + "|" + x.Converted + "|"
                + x.WaitingParts + "|" + x.Working + "|" + x.InTransit + "|" + x.Waiting + "|" + x.WaitingAtYard + "|" + x.Busy + "|" + x.Vacant + "|" + x.NextDoneMinutes);
            Assert.Equal("shipyard_paused|The shipyard at Kestrel is paused.|Comp:SteelPlate|900|100",
                x.HoldCode + "|" + x.HoldText + "|" + x.ShortKey + "|" + x.ShortNeeded + "|" + x.ShortHeld);
            Assert.Equal("R-006", back.Rosters[1].Id);
            Assert.Empty(back.Rosters[1].Swaps);
            Assert.Equal(2, back.DesignInfo.Length);
            Assert.False(back.DesignInfo[0].ReferenceOnly);
            Assert.True(back.DesignInfo[1].ReferenceOnly);
            Assert.Equal(5100, back.DesignInfo[1].Stats.Dps);
        }

        [Fact]
        public void ASnapshotFromAServerWithoutSwaps_ReadsNone()
        {
            var s = new WireRosters
            {
                Ok = true, Reason = "", RosterCap = 512,
                Rosters = new[] { new WireRoster { Id = "R-001", Duty = "Raid", Slots = new[] { new WireRosterSlot { PrefabId = "Old", Count = 2 } } } },
                DesignInfo = new[] { new WireRosterDesign { PrefabId = "Old", Label = "Old" } },
            };
            var bytes = new System.Collections.Generic.List<byte>(FactionsWire.WriteRosters(s));
            // Header, Ok, the empty reason, the cap and the roster count; then the record's own length.
            int length = FactionsWire.WriteRostersRequest(true).Length - 1 + 1 + 1 + 4 + 4;
            Assert.True(bytes[length] < 0x80);
            int end = length + 1 + bytes[length];
            bytes.RemoveRange(bytes.Count - 4, 4);   // the reference-only designs, at the message end
            bytes.RemoveRange(end - 4, 4);           // the swap count, at the record's end
            bytes[length] -= 4;

            WireRosters back;
            Assert.True(FactionsWire.TryReadRosters(bytes.ToArray(), out back));
            WireRoster r = Assert.Single(back.Rosters);
            Assert.Equal("R-001", r.Id);
            Assert.Equal(2, Assert.Single(r.Slots).Count);
            Assert.Empty(r.Swaps);
            Assert.Equal("Old", Assert.Single(back.DesignInfo).PrefabId);
        }

        [Fact]
        public void ASwapQuote_AndItsRequest_RoundTrip()
        {
            string roster, from, to;
            Assert.True(FactionsWire.TryReadRosterSwapQuoteRequest(
                FactionsWire.WriteRosterSwapQuoteRequest("R-005", "Old", "New"), out roster, out from, out to));
            Assert.Equal("R-005|Old|New", roster + "|" + from + "|" + to);

            var q = new WireRosterSwapQuote
            {
                RosterId = "R-005", From = "Old", To = "New", Ok = true, ToLatest = "New@2", CurrentTo = "Other", CurrentCap = 4,
                Ships = 200, Parked = 190, AtYard = 40, Busy = 10, Vacant = 3, HoursPerShip = 1.5,
                Needed = new[] { new WireRosterSwapLine { Key = "Comp:SteelPlate", PerShip = 30, Total = 6000, Held = 70 } },
                Returned = new[] { new WireRosterSwapLine { Key = "Comp:Motor", PerShip = 2, Total = 400 } },
                OldHasRecipe = true, HoldCode = "no_shipyard", HoldText = "None of your stations has a shipyard.",
                YardNodeId = "N7", YardLabel = "Kestrel", Ferried = true,
            };
            WireRosterSwapQuote back;
            Assert.True(FactionsWire.TryReadRosterSwapQuote(FactionsWire.WriteRosterSwapQuote(q), out back));
            Assert.Equal("R-005|Old|New|True||New@2|Other|4", back.RosterId + "|" + back.From + "|" + back.To + "|" + back.Ok + "|" + back.Refusal
                + "|" + back.ToLatest + "|" + back.CurrentTo + "|" + back.CurrentCap);
            Assert.Equal("200|190|40|10|3", back.Ships + "|" + back.Parked + "|" + back.AtYard + "|" + back.Busy + "|" + back.Vacant);
            Assert.Equal(1.5, back.HoursPerShip);
            WireRosterSwapLine line = Assert.Single(back.Needed);
            Assert.Equal("Comp:SteelPlate|30|6000|70", line.Key + "|" + line.PerShip + "|" + line.Total + "|" + line.Held);
            Assert.Equal("Comp:Motor", Assert.Single(back.Returned).Key);
            Assert.True(back.OldHasRecipe && back.Ferried);
            Assert.Equal("no_shipyard|None of your stations has a shipyard.|N7|Kestrel",
                back.HoldCode + "|" + back.HoldText + "|" + back.YardNodeId + "|" + back.YardLabel);

            // A refusal carries nothing but the question and the reason.
            Assert.True(FactionsWire.TryReadRosterSwapQuote(
                FactionsWire.WriteRosterSwapQuote(new WireRosterSwapQuote { RosterId = "R-005", From = "Old", To = "New", Refusal = "No." }), out back));
            Assert.False(back.Ok);
            Assert.Equal("No.", back.Refusal);
            Assert.Empty(back.Needed);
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
            // That server does not send the reference-only designs either: their count is the last 4 bytes.
            System.Array.Resize(ref full, full.Length - 4);
            // The design record is then the payload's last: "Drill" (6) + "Rock Biter" (11) + Own (1) + HasStats (1).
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
