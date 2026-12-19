using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Wire;
using FactionsUI.Fleet;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// What the Fleet window counts and says about a roster (src/FactionsUI/Fleet/RosterFigures.cs and
    /// RosterText.cs, FAC-704).
    /// </summary>
    public class RosterFiguresTests
    {
        private static WireHull Ship(string design, string state, string where, string roster, string label = "")
        {
            return new WireHull { Id = "H", PrefabId = design, State = state, Where = where, WhereLabel = label, RosterId = roster };
        }

        private static IEnumerable<WireHull> Ships(int n, string design, string state, string where, string roster, string label = "")
        {
            return Enumerable.Range(0, n).Select(_ => Ship(design, state, where, roster, label));
        }

        private static WireRosterDesign Design(string id, double dps, long cargo, long units, bool canFly = true)
        {
            return new WireRosterDesign
            {
                PrefabId = id, Label = id, HasStats = true,
                Stats = new WireBuildPrefab { PrefabId = id, Dps = dps, CargoLiters = cargo, BomUnits = units, CanFlyFromHere = canFly },
            };
        }

        private static WireRosterSlot Slot(string design, int count, int have)
        {
            return new WireRosterSlot { PrefabId = design, Count = count, Have = have, Fit = "", FitText = "" };
        }

        private static WireRoster Guard(string id, int squadrons, params WireRosterSlot[] slots)
        {
            return new WireRoster
            {
                Id = id, Name = "Alpha", Duty = "Guard", Squadrons = squadrons, TargetNodeId = "N1", TargetLabel = "Kor Anchorage",
                HomeNodeId = "", HomeLabel = "", Slots = slots,
            };
        }

        private static WireRosters Snapshot(WireRoster[] rosters, IEnumerable<WireHull> hulls, params WireRosterDesign[] designs)
        {
            return new WireRosters { Ok = true, RosterCap = 512, Rosters = rosters, Hulls = hulls.ToArray(), DesignInfo = designs };
        }

        private static string Plain(long v) { return v.ToString(System.Globalization.CultureInfo.InvariantCulture); }

        [Fact]
        public void Ships_are_counted_by_state_and_by_whether_they_are_at_the_rosters_station()
        {
            WireRosters s = Snapshot(new[] { Guard("R1", 1, Slot("Waki", 200, 200)) },
                Ships(160, "Waki", "Parked", "N1", "R1", "Kor Anchorage")
                    .Concat(Ships(3, "Waki", "Parked", "N2", "R1", "Tellus Gate"))
                    .Concat(Ships(9, "Waki", "Parked", "N3", "R1", ""))
                    .Concat(Ships(20, "Waki", "Away", "F7", "R1"))
                    .Concat(Ships(8, "Waki", "Repair", "N1", "R1"))
                    // Not this roster's: another roster, the free pool, and one for sale.
                    .Concat(Ships(5, "Waki", "Parked", "N1", "R2"))
                    .Concat(Ships(4, "Waki", "Parked", "N1", ""))
                    .Concat(Ships(2, "Waki", "Listed", "N1", "")));

            FleetFigures fleet = FleetFigures.Compute(s);
            RosterFigures f = fleet.For("R1");
            Assert.Equal((160, 12, 20, 8), (f.ParkedHome, f.ParkedElsewhere, f.Flying, f.InRepair));
            Assert.Equal((20, 8, 172L), (f.Designs[0].Flying, f.Designs[0].InRepair, f.Designs[0].Parked));
            Assert.Equal((211, 4), (fleet.Ships, fleet.Unassigned));
            Assert.Equal((205, 4), (fleet.InRosters("Waki"), fleet.Free("Waki")));

            FieldText where = RosterText.Where(f);
            Assert.Equal("160 parked at home, 12 parked elsewhere, 20 flying, 8 in repair", where.Value);
            Assert.Equal("Parked elsewhere:\n9 at unnamed node\n3 at Tellus Gate", where.Tip);
        }

        [Fact]
        public void A_squadron_is_complete_only_with_every_design_of_its_make_up()
        {
            // 25 of 30 and 4 of 12: two and a half squadrons of one design, one of the other.
            WireRosters s = Snapshot(new[] { Guard("R1", 3, Slot("A", 10, 25), Slot("B", 4, 4)) }, new WireHull[0]);
            RosterFigures f = FleetFigures.Compute(s).For("R1");
            Assert.Equal(1, f.CompleteSquadrons);
            Assert.Equal("1 of 3 complete", RosterText.Squadrons(f).Value);
            Assert.Equal(Tone.Attention, RosterText.Squadrons(f).Tone);
        }

        [Fact]
        public void Ships_held_past_one_design_do_not_hide_what_another_is_short_of()
        {
            WireRosters s = Snapshot(new[] { Guard("R1", 1, Slot("A", 10, 14), Slot("B", 4, 1)) }, new WireHull[0],
                Design("A", 100, 1000, 500), Design("B", 50, 0, 200));
            RosterFigures f = FleetFigures.Compute(s).For("R1");
            Assert.Equal((15L, 14L, 3L, 600L), (f.Held, f.Wanted, f.Short, f.ShortUnits));
            Assert.Equal(Tone.Attention, RosterText.Ships(f).Tone);
            Assert.Equal("3 (about 600 units to build)", RosterText.Shortfall(f).Value);
        }

        [Fact]
        public void Strength_is_given_now_and_full_while_short_and_once_when_not()
        {
            WireRosterDesign a = Design("A", 100, 1000, 500);
            RosterFigures shorted = FleetFigures.Compute(
                Snapshot(new[] { Guard("R1", 1, Slot("A", 10, 8)) }, new WireHull[0], a)).For("R1");
            Assert.Equal("800 now, 1000 at full strength",
                RosterText.Sum(shorted, shorted.DamageNow, shorted.DamageFull, "", "t", Plain).Value);
            RosterFigures full = FleetFigures.Compute(
                Snapshot(new[] { Guard("R1", 1, Slot("A", 10, 10)) }, new WireHull[0], a)).For("R1");
            Assert.Equal("10000 L in all", RosterText.Sum(full, full.CargoNow, full.CargoFull, " L", "t", Plain).Value);

            // No numbers for the only design is "not known", never a zero.
            RosterFigures blank = FleetFigures.Compute(
                Snapshot(new[] { Guard("R1", 1, Slot("X", 10, 10)) }, new WireHull[0], a)).For("R1");
            Assert.Equal("not known", RosterText.Sum(blank, blank.DamageNow, blank.DamageFull, "", "t", Plain).Value);
        }

        [Fact]
        public void A_keep_roster_counts_the_factions_free_ships()
        {
            var keep = new WireRoster { Id = "R9", Duty = "Keep", Squadrons = 1, Slots = new[] { Slot("Hauler", 20, 20) } };
            WireRosters s = Snapshot(new[] { keep },
                Ships(15, "Hauler", "Parked", "N1", "", "Kor Anchorage").Concat(Ships(5, "Hauler", "Away", "F1", ""))
                    .Concat(Ships(7, "Hauler", "Parked", "N1", "R1")));
            RosterFigures f = FleetFigures.Compute(s).For("R9");
            Assert.Equal("15 parked, 5 flying", RosterText.Where(f).Value);
            Assert.Equal("20 of 20 free", RosterText.Ships(f).Value);
            Assert.Equal("1", RosterText.Squadrons(f).Value);
            Assert.Equal("any", RosterText.StationText(keep, out string id));
            Assert.Null(id);
        }

        [Fact]
        public void Notes_lead_with_ammunition_then_ships_then_a_design_no_yard_can_launch_and_end_with_the_task()
        {
            WireRoster r = Guard("R1", 1, Slot("A", 10, 8));
            r.HomeNodeId = "N1";
            r.HomeLabel = "Kor Anchorage";
            r.HasArmament = true;
            r.ArmShips = 8;
            r.Armable = 6;
            r.ArmShortKey = "Clip";
            r.ArmNeeded = 4000;
            r.ArmHeld = 1200;
            RosterFigures f = FleetFigures.Compute(Snapshot(new[] { r }, new WireHull[0], Design("A", 1, 1, 1, canFly: false))).For("R1");
            List<string> notes = RosterText.Notes(r, f, k => "Autocannon Magazine", d => d);
            Assert.Equal(new[]
            {
                "2 parked ships cannot be armed at Kor Anchorage: Autocannon Magazine is short, 1,200 held and 4,000 needed. "
                    + "Stock it from the station's Stock tab.",
                "2 ships short: free ships of these designs are taken first, then your shipyards build the rest.",
                "None of your shipyards can launch A, so it is not built.",
                RosterTasks.For("Guard").Description,
            }, notes);

            r.Armable = 8;
            Assert.Equal("all 8 parked ships armed", RosterText.Ammunition(r).Value);
            r.Slots = new WireRosterSlot[0];
            f = FleetFigures.Compute(Snapshot(new[] { r }, new WireHull[0])).For("R1");
            Assert.Equal(new[] { "This roster has no designs. Edit... adds them." }, RosterText.Notes(r, f, k => k, d => d));
        }

        [Theory]
        [InlineData("alpha", true)]
        [InlineData("ANSWER", true)]
        [InlineData("kor", true)]
        [InlineData("waki", true)]
        [InlineData(" ", true)]
        [InlineData("tellus", false)]
        public void The_filter_matches_name_task_station_and_designs(string filter, bool kept)
        {
            WireRoster r = Guard("R1", 1, Slot("Wakizashi", 1, 1));
            FleetFigures fleet = FleetFigures.Compute(Snapshot(new[] { r }, new WireHull[0]));
            Assert.Equal(kept, RosterText.Matches(r, fleet.For("R1"), filter));
        }

        [Fact]
        public void The_headings_count_what_is_shown()
        {
            FleetFigures fleet = FleetFigures.Compute(Snapshot(new WireRoster[0], Ships(2, "A", "Parked", "N1", "")));
            Assert.Equal("4 of 512 rosters  -  2 ships, 2 free for any work", RosterText.Heading(4, 4, 512, fleet));
            Assert.Equal("2 of 4 rosters shown  -  2 ships, 2 free for any work", RosterText.Heading(2, 4, 512, fleet));
            Assert.Equal("71 designs, 311 ships  -  4 in repair, 1 waiting for parts", RosterText.OwnedHeading(71, 311, 4, 1));
            Assert.Equal("1 design, 1 ship", RosterText.OwnedHeading(1, 1, 0, 0));
            Assert.Equal("Owned ships (311)", RosterText.TabCaption("Owned ships", 311));
            Assert.Equal("Waiting for ships", RosterText.TabCaption("Waiting for ships", 0));
        }
    }
}
