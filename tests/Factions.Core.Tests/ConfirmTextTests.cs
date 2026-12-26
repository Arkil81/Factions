using System;
using FactionsUI;
using FactionsUI.Nodes;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The client's confirm wording (FAC-573): cost, payer, balance and shortfall, and the
    /// consequence lines each spend must carry. Pure text, so it is pinned here rather than in game.</summary>
    public class ConfirmTextTests
    {
        [Fact]
        public void CostLine_names_payer_balance_and_shortfall()
        {
            string line = ConfirmText.CostLine(50000, ConfirmPayer.Wallet, 12000);
            Assert.Equal("Cost: 50,000 cr from your wallet (you have 12,000 cr, 38,000 cr short - it will be refused).", line);
        }

        [Fact]
        public void CostLine_without_a_balance_names_only_the_payer()
        {
            Assert.Equal("Cost: 5,000 cr from the faction account.", ConfirmText.CostLine(5000, ConfirmPayer.Treasury, -1));
        }

        [Fact]
        public void CostLine_with_enough_has_no_shortfall()
        {
            string line = ConfirmText.CostLine(100, ConfirmPayer.Treasury, 100);
            Assert.Contains("it holds 100 cr", line);
            Assert.DoesNotContain("short", line);
        }

        [Fact]
        public void CostLine_unknown_cost_does_not_say_zero()
        {
            string line = ConfirmText.CostLine(-1, ConfirmPayer.Treasury, 5000);
            Assert.Contains("not known yet", line);
            Assert.DoesNotContain("0 cr", line);
        }

        [Fact]
        public void Body_skips_empty_parts_and_marks_irreversible()
        {
            string body = ConfirmText.Body("Q?", null, new[] { "a", null, "", "b" }, irreversible: true);
            Assert.Equal("\nQ?\n\na\nb\n\n" + ConfirmText.CannotBeUndone, body);
        }

        [Fact]
        public void LeaveAllianceBody_names_the_faction_and_what_ends()
        {
            string body = ConfirmText.LeaveAllianceBody("UNGD");
            Assert.Contains("Leave your alliance with UNGD?", body);
            Assert.Contains("no longer defends your nodes", body);
            Assert.DoesNotContain(ConfirmText.CannotBeUndone, body);
        }

        [Fact]
        public void GiftBody_carries_cost_treasury_and_cooldown()
        {
            string body = ConfirmText.GiftBody("SPRT", 25000, 10000, "2h 5m");
            Assert.Contains("25,000 cr from the faction account", body);
            Assert.Contains("15,000 cr short", body);
            Assert.Contains("2h 5m", body);
            Assert.Contains(ConfirmText.CannotBeUndone, body);
        }

        [Fact]
        public void GiftBody_ready_gift_has_no_cooldown_line()
        {
            Assert.DoesNotContain("refused until then", ConfirmText.GiftBody("SPRT", 1, 10, "now"));
            Assert.DoesNotContain("refused until then", ConfirmText.GiftBody("SPRT", 1, 10, null));
        }

        [Fact]
        public void QueueBody_warns_a_stranded_hull()
        {
            Assert.Contains("stranded", ConfirmText.QueueBody("A", "N1", 1200, canFly: false));
            Assert.DoesNotContain("stranded", ConfirmText.QueueBody("A", "N1", 1200, canFly: true));
            Assert.Contains("1,200 units", ConfirmText.QueueBody("A", "N1", 1200, canFly: true));
        }

        [Fact]
        public void CancelBuildBody_says_what_comes_back()
        {
            Assert.Contains("300 of 1,000 component units", ConfirmText.CancelBuildBody("B1", "A", 300, 1000));
            Assert.Contains("nothing comes back", ConfirmText.CancelBuildBody("B1", "A", 0, 1000));
        }

        [Fact]
        public void Stall_text_names_the_duration()
        {
            Assert.Equal("stalled 2 h 05 min", ConfirmText.StalledCell(2 * 3600 + 5 * 60));
            Assert.Equal("stalled 45 s", ConfirmText.StalledCell(45));
            Assert.Contains("abandoned", ConfirmText.StallConsequence(600));
            Assert.Contains("10 min", ConfirmText.StallConsequence(600));
        }

        [Fact]
        public void LeftQueueLine_distinguishes_cancel_finish_and_unfinished()
        {
            Assert.Contains("was cancelled", ConfirmText.LeftQueueLine("B1", "A", 10, 100, cancelledHere: true));
            Assert.Contains("finished", ConfirmText.LeftQueueLine("B1", "A", 100, 100, cancelledHere: false));
            Assert.Contains("unfinished", ConfirmText.LeftQueueLine("B1", "A", 10, 100, cancelledHere: false));
        }

        [Fact]
        public void StrikeBody_unknown_cost_is_not_free()
        {
            string body = ConfirmText.StrikeBody(true, "Kor Mine", "[ABC]", 0, costKnown: false);
            Assert.Contains("not known yet", body);
            Assert.Contains("act of war", body);
            Assert.Contains("12,000 cr", ConfirmText.StrikeBody(false, "X", "[ABC]", 12000, costKnown: true));
        }

        [Fact]
        public void CancelCampaignBody_names_kind()
        {
            Assert.Contains("Cancel the defence on X", ConfirmText.CancelCampaignBody(2, "X"));
            Assert.Contains("strikes", ConfirmText.CancelCampaignBody(0, "X"));
        }

        [Fact]
        public void RegisterBody_mentions_replacement_only_when_it_replaces()
        {
            Assert.Contains("replaces", ConfirmText.RegisterBody("Ship", 50000, 60000, replaces: true));
            Assert.DoesNotContain("replaces", ConfirmText.RegisterBody("Ship", 50000, 60000, replaces: false));
            Assert.Contains("you have 60,000 cr", ConfirmText.RegisterBody("Ship", 50000, 60000, replaces: false));
        }

        [Fact]
        public void SendToNodeBody_says_cargo_stays_and_gas_is_lost()
        {
            string body = ConfirmText.SendToNodeBody("Rover", 120, 3400);
            Assert.Contains("Blocks: 120   PCU: 3400", body);
            Assert.Contains("cargo", body);
            Assert.Contains("Gas", body);
        }

        [Fact]
        public void WithdrawLandedText_replaces_the_pull_instruction()
        {
            const string server = "Laevateinn is in storage at Kor Mine. Pull it to bring it here.";
            string started = ConfirmText.WithdrawLandedText(server, retrievalStarted: true);
            Assert.DoesNotContain("Pull it", started);
            Assert.Contains("retrieval has started", started);
            Assert.Equal(server, ConfirmText.WithdrawLandedText(server, retrievalStarted: false));
        }

        /// <summary>FAC-733: the server's own sentence, through the client that rewrites it.</summary>
        [Fact]
        public void WithdrawLandedText_keeps_the_empty_holds_and_drops_the_pull_instruction()
        {
            string server = ShipAssetRules.WithdrawnMessage("Laevateinn", "Kor Mine");
            string started = ConfirmText.WithdrawLandedText(server, retrievalStarted: true);
            Assert.StartsWith("Laevateinn is in storage at Kor Mine. Its holds, reactors and guns are empty. ", started);
            Assert.DoesNotContain("Pull it", started);
        }

        [Fact]
        public void WithdrawLandedText_promises_no_countdown_for_a_hull_held_here()
        {
            const string server = "Laevateinn is in storage at Kor Mine. Pull it to bring it here.";
            string now = ConfirmText.WithdrawLandedText(server, retrievalStarted: true, immediate: true);
            Assert.DoesNotContain("countdown", now);
            Assert.Contains("brought out at this terminal now", now);
        }

        [Fact]
        public void ScanBody_asks_only_when_the_scan_reaches_further()
        {
            Assert.Null(ConfirmText.ScanBody(false, false, null, null, false, false));
            Assert.Contains("v3", ConfirmText.ScanBody(false, true, "Fam", "v3", false, false));
            Assert.Contains("respawns", ConfirmText.ScanBody(true, false, null, null, false, false));
            Assert.Contains("every faction", ConfirmText.ScanBody(false, false, null, null, true, false));
            Assert.Contains("already a design", ConfirmText.ScanBody(false, false, "Fam", null, false, true));
        }

        [Fact]
        public void InstallBody_with_a_bill_lists_every_line_have_against_need()
        {
            var bill = new[]
            {
                new Factions.Wire.WireBillLine { Key = "Comp:SteelPlate", Need = 200, Have = 80 },
                new Factions.Wire.WireBillLine { Key = "Comp:Motor", Need = 10, Have = 12 },
            };
            string body = ConfirmText.InstallBody("Refinery", 0, 3, 5000, 9000, "x", bill, null);
            Assert.Contains("Steel Plate (component): 80 of 200, 120 short", body);
            Assert.Contains("Motor (component): 12 of 10, covered", body);
            Assert.Contains("refused", body);
            Assert.DoesNotContain("not shown here", body);
            Assert.Contains("not shown here", ConfirmText.InstallBody("Refinery", 0, 3, 5000, 9000, "x", null, null));
        }

        [Fact]
        public void StallConsequence_with_the_allowance_says_how_long_is_left()
        {
            string line = ConfirmText.StallConsequence(600, 6600, working: true);
            Assert.StartsWith("Nothing has landed in it for 10 min. ", line);
            Assert.Contains("another 1 h 50 min of working time", line);
            Assert.Contains("off on this server", ConfirmText.StallConsequence(0, -1, working: true));
        }

        [Fact]
        public void BoxHeight_keeps_the_last_line_above_the_buttons()
        {
            const float padding = 0.021f, button = 0.045f, seHeight = 0.2675f, text = 0.5f;
            float height = ConfirmText.BoxHeight(text, ConfirmText.BoxReserved(padding, button), seHeight);
            // SE centres the text 0.013 above the middle and stands the buttons 0.013 above the frame padding.
            float textBottom = height / 2f - 0.013f + text / 2f;
            float buttonTop = height - padding - 0.013f - button;
            Assert.True(textBottom < buttonTop, textBottom + " is under the buttons at " + buttonTop);
        }

        [Fact]
        public void BoxHeight_stays_between_the_vanilla_box_and_the_screen()
        {
            float reserved = ConfirmText.BoxReserved(0.021f, 0.045f);
            Assert.Equal(0.2675f, ConfirmText.BoxHeight(0.03f, reserved, 0.2675f));
            Assert.Equal(ConfirmText.BoxMaxHeight, ConfirmText.BoxHeight(3f, reserved, 0.2675f));
        }

        [Fact]
        public void InstallBody_has_cost_payer_and_components_note()
        {
            string body = ConfirmText.InstallBody("Refinery", 0, 3, 5000, 900, CapabilityText.Describe("Refinery"));
            Assert.Contains("level 1 of 3", body);
            Assert.Contains("5,000 cr from the faction account", body);
            Assert.Contains("4,100 cr short", body);
            Assert.Contains("components", body);
            Assert.Contains("common metals", body);
        }

        [Theory]
        [InlineData("3", true, 3)]
        [InlineData(" 12 ", true, 12)]
        [InlineData("2.7", false, 0)]
        [InlineData("0", false, 0)]
        [InlineData("-1", false, 0)]
        [InlineData("", false, 0)]
        [InlineData(null, false, 0)]
        public void TryParseWholeNumber_refuses_fractions(string text, bool ok, int expected)
        {
            int value;
            Assert.Equal(ok, ConfirmText.TryParseWholeNumber(text, out value));
            if (ok) Assert.Equal(expected, value);
        }

        [Fact]
        public void Every_capability_has_a_sentence()
        {
            foreach (string cap in new[] { "Refinery", "Manufactory", "Shipyard", "FuelDepot", "ManufactoryII",
                                           "RefineryII", "SensorArray", "PrototechForge", "PrototechRefinery",
                                           "Farm", "FoodProcessor", "Habitat" })
                Assert.False(string.IsNullOrEmpty(CapabilityText.Describe(cap)), cap);
            Assert.Null(CapabilityText.Describe("SomethingNew"));
        }

        [Fact]
        public void Capability_names_match_the_core_enum()
        {
            foreach (string name in Enum.GetNames(typeof(Factions.Core.NodeCapabilityKind)))
                Assert.NotNull(CapabilityText.Describe(name));
        }
    }
}
