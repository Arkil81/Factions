using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Wire;
using FactionsUI.Fleet;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// What the Fleet and Replace design windows count and say while one design in a roster is replaced
    /// with another (src/FactionsUI/Fleet/SwapText.cs and RosterFigures.cs, FAC-705).
    /// </summary>
    public class SwapTextTests
    {
        private static string Name(string id) { return id == "Waki_B" ? "Waki B" : id; }

        private static string Item(string key) { return key; }

        /// <summary>200 wanted: 12 refitted, 7 in the yard, 3 on the way, 161 parked, 12 out, 5 empty.</summary>
        private static WireRosterSwap Swap(string holdCode = "", string holdText = "", int cap = 10)
        {
            return new WireRosterSwap
            {
                From = "Waki", To = "Waki_B", Cap = cap, Wanted = 200, Converted = 12, WaitingParts = 2, Working = 5, InTransit = 3,
                Waiting = 161, Busy = 12, Vacant = 5, HoldCode = holdCode, HoldText = holdText, ShortKey = "", NextDoneMinutes = 35,
            };
        }

        private static WireRoster Roster(WireRosterSwap swap, params WireRosterSlot[] more)
        {
            return new WireRoster
            {
                Id = "R1", Name = "Alpha", Duty = "Guard", Squadrons = 1, TargetNodeId = "N1", TargetLabel = "Kor",
                Slots = new[] { new WireRosterSlot { PrefabId = "Waki", Count = 200, Have = 183 } }.Concat(more).ToArray(),
                Swaps = new[] { swap },
            };
        }

        private static RosterFigures Figures(WireRoster r, IEnumerable<WireHull> hulls = null)
        {
            return FleetFigures.Compute(new WireRosters
            {
                Ok = true, Rosters = new[] { r }, Hulls = (hulls ?? new WireHull[0]).ToArray(),
                DesignInfo = new[]
                {
                    new WireRosterDesign { PrefabId = "Waki", HasStats = true, Stats = new WireBuildPrefab { Dps = 100, BomUnits = 900 } },
                    new WireRosterDesign { PrefabId = "Waki_B", HasStats = true, Stats = new WireBuildPrefab { Dps = 200, BomUnits = 1000 } },
                },
            }).For("R1");
        }

        private static WireRosterSwapQuote Quote(int ships = 200, int busy = 0, int vacant = 0)
        {
            return new WireRosterSwapQuote
            {
                RosterId = "R1", From = "Waki", To = "Waki_B", ToLatest = "Waki_B", Ok = true, OldHasRecipe = true, Ships = ships,
                Parked = ships - busy, Busy = busy, Vacant = vacant, HoursPerShip = 2, HoldText = "", YardNodeId = "N1", YardLabel = "Kor",
                Needed = new[]
                {
                    new WireRosterSwapLine { Key = "Plate", PerShip = 300, Total = 300L * ships, Held = 1000000 },
                    new WireRosterSwapLine { Key = "Grid", PerShip = 40, Total = 40L * ships, Held = 1200 },
                },
                Returned = new[] { new WireRosterSwapLine { Key = "Interior", PerShip = 120, Total = 120L * ships } },
            };
        }

        [Fact]
        public void A_roster_part_way_is_short_only_of_its_empty_places()
        {
            RosterFigures f = Figures(Roster(Swap()));
            Assert.Equal((200L, 195L, 5L, 5000L), (f.Wanted, f.Held, f.Short, f.ShortUnits));
            Assert.Equal(new[] { "Waki", "Waki_B" }, f.Designs.Select(d => d.PrefabId));
            RosterFigures.Design old = f.Designs[0], next = f.Designs[1];
            Assert.True(old.Retiring);
            Assert.Equal((0L, 183L, 0L), (old.Wanted, old.Held, old.Short));
            Assert.Equal((200, 200L, 12L, 5L), (next.PerSquadron, next.Wanted, next.Held, next.Short));
            Assert.Equal((183 * 100.0 + 12 * 200.0, 200 * 200.0), (f.DamageNow, f.DamageFull));
        }

        [Fact]
        public void A_new_design_with_a_slot_of_its_own_has_one_row()
        {
            var own = new WireRosterSlot { PrefabId = "Waki_B", Count = 40, Have = 38 };
            RosterFigures f = Figures(Roster(Swap(), own), Enumerable.Range(0, 6).Select(_ =>
                new WireHull { PrefabId = "Waki_B", RosterId = "R1", State = "Away" }));
            Assert.Equal(2, f.Designs.Count);
            RosterFigures.Design next = f.Designs[1];
            Assert.Equal((240, 240L, 50L, 7L), (next.PerSquadron, next.Wanted, next.Held, next.Short));
            Assert.Equal((240L, 233L, 7L), (f.Wanted, f.Held, f.Short));
            Assert.Equal(6, f.Flying);
        }

        [Fact]
        public void The_fleet_window_says_how_far_it_is_and_what_holds_it()
        {
            WireRoster r = Roster(Swap());
            Assert.Equal("Waki with Waki B: 12 of 200", SwapText.Replacing(r, Name).Value);
            Assert.Equal("7 in the yard, 176 still to do, 10 at a time.", SwapText.Replacing(r, Name).Tip);
            Assert.Null(SwapText.Note(Swap(), Item, Name));

            WireRosterSwap held = Swap("cannot_leave_shipyard", "Waki_B cannot fly out of Kor.");
            Assert.Equal(Tone.Attention, SwapText.Replacing(Roster(held), Name).Tone);
            Assert.Equal("Replacing Waki is held up: Waki B cannot fly out of Kor.", SwapText.Note(held, Item, Name));
            Assert.Equal("Held up: Waki B cannot fly out of Kor.", RosterText.DesignNote(Figures(Roster(held)).Designs[1], Name).Value);

            // Neither a pause nor ships that are out is something to act on.
            WireRosterSwap paused = Swap("paused", "Paused.", cap: 0);
            Assert.Equal("Waki with Waki B: 12 of 200 (paused)", SwapText.Replacing(Roster(paused), Name).Value);
            Assert.Equal(Tone.Plain, SwapText.Replacing(Roster(paused), Name).Tone);
            Assert.Equal(Tone.Plain, SwapText.HeldUpField(Swap("ships_busy", "The remaining ships are flying or in repair."), Name).Tone);
            Assert.Equal("Being replaced: 183 left", RosterText.DesignNote(Figures(r).Designs[0], Name).Value);
        }

        [Fact]
        public void Parts_are_a_note_only_while_the_faction_lacks_them()
        {
            WireRosterSwap x = Swap();
            x.ShortKey = "Metal Grid";
            x.ShortNeeded = 1200;
            x.ShortHeld = 300;
            Assert.Equal("Replacing Waki waits for Metal Grid: 1,200 more to collect, 300 in stock.", SwapText.Note(x, Item, Name));
            Assert.Equal(Tone.Attention, SwapText.WaitingFor(x, Item).Tone);
            x.ShortHeld = 5000;
            Assert.Null(SwapText.Note(x, Item, Name));
        }

        [Fact]
        public void Progress_reads_every_count()
        {
            WireRosterSwap x = Swap();
            Assert.Equal("12 of 200", SwapText.Refitted(x).Value);
            Assert.Equal("7  (2 waiting for parts)", SwapText.InYard(x).Value);
            Assert.Equal("176  -  3 being flown to a shipyard, 161 parked, 12 flying or in repair", SwapText.StillToDo(x).Value);
            Assert.Equal("5, filled with new Waki B", SwapText.Empty(x, Name).Value);
            Assert.Equal("in about 35 min", SwapText.NextDone(x).Value);
            Assert.Equal("no", SwapText.HeldUpField(x, Name).Value);
            x.NextDoneMinutes = -1;
            Assert.Equal("no ship is being worked on", SwapText.NextDone(x).Value);
        }

        [Fact]
        public void The_price_names_what_is_short_and_where_the_work_is_done()
        {
            Assert.Equal(new[]
            {
                "Each ship needs 340 units: 300 Plate, 40 Grid.",
                "Each ship returns 120 units: 120 Interior.",
                "All 200 ships: needs 68,000 units, returns 24,000 units.",
                "Short for all of them: Grid 6,800. Ships wait in the yard until the parts arrive.",
                "About 2 h 00 min in the yard per ship, once its parts are in.",
                "The work is done at Kor. 188 are parked now; 12 are flying or in repair and go in when they are back.",
                "5 empty places are filled with new Waki B.",
            }, SwapText.CostLines(Quote(busy: 12, vacant: 5), Item, Name));

            WireRosterSwapQuote q = Quote();
            q.HoldText = "Waki_B cannot fly out of Kor.";
            q.Returned = new WireRosterSwapLine[0];
            Assert.Equal("Nothing can go in yet: Waki B cannot fly out of Kor.", SwapText.CostLines(q, Item, Name)[0]);
            Assert.Contains("Nothing is returned: Waki B uses everything Waki is made of.", SwapText.CostLines(q, Item, Name));
            q.OldHasRecipe = false;
            Assert.Contains("Nothing is returned: Waki has no build recipe, so each ship pays for a whole Waki B.", SwapText.CostLines(q, Item, Name));
        }

        [Fact]
        public void Starting_asks_with_the_whole_price()
        {
            Assert.Equal(new[]
            {
                "200 ships are refitted, at most 10 away from duty at a time. The others stay on duty.",
                "The work is done at Kor.",
                "Needs 68,000 units of components in all, 340 per ship, collected at the shipyard while each ship is in it.",
                "Returns 24,000 units in all, 120 per ship, to the shipyard as each ship comes out.",
                "You can stop at any time: ships already refitted stay Waki B, and ships in the yard come out as Waki.",
            }, SwapText.StartLines(Quote(), 10, Name));
        }

        [Fact]
        public void Stopping_says_how_the_squadrons_divide()
        {
            List<string> one = SwapText.StopLines(Swap(), 1, 200, 0, Name);
            Assert.Equal(new[]
            {
                "The 12 already refitted stay Waki B.",
                "The 7 in the yard come out now, still Waki. The parts they collected go back to the station's inventory; the yard time is lost.",
                "The roster then keeps 188 Waki and 12 Waki B.",
                "To let the ships in the yard finish first, use Pause.",
            }, one);

            // 12 refitted over 5 squadrons of 40: two each, two over.
            List<string> five = SwapText.StopLines(Swap(), 5, 40, 3, Name);
            Assert.Contains("The roster then keeps 38 Waki and 5 Waki B per squadron.", five);
            Assert.Contains("2 of the refitted ships do not divide among the 5 squadrons and go back to ordinary work; "
                + "their places are filled with Waki.", five);

            WireRosterSwap none = Swap();
            none.Converted = 0;
            Assert.Contains("The roster then keeps 200 Waki, as before.", SwapText.StopLines(none, 1, 200, 0, Name));
        }

        [Fact]
        public void A_finished_replacement_is_told_from_a_stopped_one()
        {
            WireRosterSlot S(string id, int n) { return new WireRosterSlot { PrefabId = id, Count = n }; }
            bool Done(params WireRosterSlot[] slots) { return SwapText.Finished(new WireRoster { Slots = slots }, Swap(), 200); }
            Assert.True(Done(S("Waki_B", 200)));
            Assert.False(Done(S("Waki", 188), S("Waki_B", 12)));
            Assert.False(Done(S("Waki", 200)));
            Assert.False(Done(S("Other", 1)));
        }

        [Theory]
        [InlineData(1, 1)]
        [InlineData(20, 1)]
        [InlineData(21, 2)]
        [InlineData(200, 10)]
        [InlineData(0, 1)]
        public void The_number_at_once_starts_at_a_twentieth(int ships, int expected)
        {
            Assert.Equal(expected, SwapText.StartAtOnce(ships));
        }

        [Theory]
        [InlineData("10", true)]
        [InlineData(" 200 ", true)]
        [InlineData("0", false)]
        [InlineData("201", false)]
        [InlineData("-1", false)]
        [InlineData("2.5", false)]
        [InlineData("", false)]
        public void The_number_at_once_is_from_one_to_the_ships(string text, bool ok)
        {
            Assert.Equal(ok, SwapText.TryParseAtOnce(text, 200, out _));
        }

        [Fact]
        public void Differences_colour_only_what_is_better_or_worse()
        {
            string W(double v) { return UiText.Number((long)v); }
            FieldText more = SwapText.MoreIsBetter(5100, 6300, W), less = SwapText.MoreIsBetter(400, 100, W);
            Assert.Equal(("+1,200", Tone.Good), (more.Value, more.Tone));
            Assert.Equal(("-300", Tone.Attention), (less.Value, less.Tone));
            Assert.Equal("0", SwapText.MoreIsBetter(400, 400.4, W).Value);
            Assert.Equal(("+300", Tone.Plain), (SwapText.Signed(9100, 9400, UiText.Number).Value, SwapText.Signed(9100, 9400, UiText.Number).Tone));
            Assert.Equal("ion to hydro", SwapText.Changed("ion", "hydro").Value);
            FieldText roles = SwapText.RoleChange(new[] { "Hauler", "Warship" }, new[] { "Warship", "Miner" });
            Assert.Equal((UiText.Role("Miner"), UiText.Role("Hauler"), Tone.Attention),
                (roles.Value.Split(';')[0].Replace("gains ", ""), roles.Value.Split(';')[1].Replace(" loses ", ""), roles.Tone));
        }
    }
}
