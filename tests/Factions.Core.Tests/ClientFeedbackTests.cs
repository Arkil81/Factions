using System;
using FactionsUI;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The client's status-line rule and its texts (src/FactionsUI/Feedback.cs, FAC-571). The
    /// characteristic failure is a window whose idle line replaces a refusal on the next frame, so
    /// the player presses a button and sees nothing: a fresh message must outrank both the blocked
    /// reason and the idle line, and must give way once it is stale.
    /// </summary>
    public class ClientFeedbackTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void A_fresh_reply_outranks_the_idle_line_and_the_blocked_reason()
        {
            var line = new StatusLine();
            Assert.Equal("Refused: no money.",
                line.Pick(T0.AddSeconds(5), "Refused: no money.", T0, 12, "Not in a faction.", "updated 1s ago"));
        }

        [Fact]
        public void A_stale_reply_gives_way_to_the_blocked_reason_then_the_idle_line()
        {
            var line = new StatusLine();
            Assert.Equal("Not in a faction.",
                line.Pick(T0.AddSeconds(12), "Refused.", T0, 12, "Not in a faction.", "idle"));
            Assert.Equal("idle", line.Pick(T0.AddSeconds(12), "Refused.", T0, 12, null, "idle"));
            Assert.Equal("", line.Pick(T0, null, T0, 12, null, null));
        }

        [Fact]
        public void A_flash_survives_the_frames_after_it_and_expires()
        {
            var line = new StatusLine();
            line.Flash("Type a target first.", T0);
            for (int frame = 1; frame <= 60; frame++)
                Assert.Equal("Type a target first.", line.Pick(T0.AddMilliseconds(16 * frame), null, default(DateTime), 12, null, "idle"));
            Assert.Equal("idle", line.Pick(T0.AddSeconds(StatusLine.FlashSeconds), null, default(DateTime), 12, null, "idle"));
        }

        [Fact]
        public void The_newer_of_a_flash_and_a_reply_wins()
        {
            var line = new StatusLine();
            line.Flash("local", T0);
            Assert.Equal("reply", line.Pick(T0.AddSeconds(2), "reply", T0.AddSeconds(1), 12, null, "idle"));
            line.Flash("local again", T0.AddSeconds(3));
            Assert.Equal("local again", line.Pick(T0.AddSeconds(4), "reply", T0.AddSeconds(1), 12, null, "idle"));
            line.ClearFlash();
            Assert.Equal("reply", line.Pick(T0.AddSeconds(4), "reply", T0.AddSeconds(1), 12, null, "idle"));
        }

        [Fact]
        public void FirstLine_takes_the_first_non_blank_line_and_says_whether_more_follow()
        {
            bool more;
            Assert.Equal("Budget set.", StatusText.FirstLine("\r\n  Budget set.  \r\nCap 40\n", out more));
            Assert.True(more);
            Assert.Equal("One line", StatusText.FirstLine("One line\n\n", out more));
            Assert.False(more);
            Assert.Equal("", StatusText.FirstLine(null, out more));
            Assert.False(more);
        }

        [Fact]
        public void Clip_cuts_at_a_word_boundary_and_marks_the_cut()
        {
            Assert.Equal("short", StatusText.Clip("short", 10));
            string clipped = StatusText.Clip("the station will not release any of that", 20);
            Assert.EndsWith("...", clipped);
            Assert.True(clipped.Length <= 20);
            Assert.Equal("the station will...", clipped);
        }

        [Fact]
        public void Wrap_breaks_long_lines_and_keeps_existing_breaks()
        {
            string wrapped = StatusText.Wrap("aaa bbb ccc ddd\nshort", 8);
            Assert.Equal("aaa bbb\nccc ddd\nshort", wrapped);
            Assert.Equal("averyverylongword", StatusText.Wrap("averyverylongword", 5));
        }

        [Fact]
        public void Tooltip_is_null_when_the_label_already_says_everything()
        {
            Assert.Null(StatusText.Tooltip("all of it", false, null));
            Assert.Equal("a\nb", StatusText.Tooltip("a\nb", true, ""));
            Assert.Equal("a\nb\n\nhistory", StatusText.Tooltip("a\nb", true, "history"));
            Assert.Equal("history", StatusText.Tooltip("shown", false, "history"));
        }

        [Fact]
        public void NotOffered_separates_an_unlinked_client_from_a_withheld_feature()
        {
            Assert.Equal("Not linked to a Factions server.", StatusText.NotOffered(false, "x"));
            Assert.Equal("This server does not offer standing orders to the client.",
                StatusText.NotOffered(true, "standing orders"));
        }

        [Fact]
        public void ReplyLog_keeps_the_newest_eight_newest_first_and_skips_blanks()
        {
            var log = new ReplyLog();
            Assert.Equal("", log.Describe());
            log.Add("  ", T0);
            Assert.Equal(0, log.Count);
            Assert.Equal(0, log.Version);
            for (int i = 0; i < ReplyLog.Capacity + 2; i++) log.Add("reply " + i + "\nsecond line", T0.AddSeconds(i));
            Assert.Equal(ReplyLog.Capacity, log.Count);
            string text = log.Describe();
            Assert.StartsWith("Replies from the server, newest first:", text);
            Assert.DoesNotContain("reply 0", text, StringComparison.Ordinal);
            Assert.DoesNotContain("reply 1\n", text, StringComparison.Ordinal);
            Assert.True(text.IndexOf("reply 9", StringComparison.Ordinal) < text.IndexOf("reply 2", StringComparison.Ordinal));
            Assert.Contains("\n          second line", text, StringComparison.Ordinal);
            int version = log.Version;
            log.Clear();
            Assert.Equal(0, log.Count);
            Assert.NotEqual(version, log.Version);
        }

        [Fact]
        public void PendingReplies_reports_each_expired_request_once()
        {
            var pending = new PendingReplies();
            Assert.False(pending.Any);
            pending.Begin("rearm survey", T0);
            pending.Begin("refuel", T0.AddSeconds(10));
            Assert.True(pending.IsPending("rearm survey"));
            Assert.Null(pending.TakeExpired(T0.AddSeconds(14), PendingReplies.Timeout));
            var expired = pending.TakeExpired(T0.AddSeconds(15), PendingReplies.Timeout);
            Assert.Equal(new[] { "rearm survey" }, expired);
            Assert.Null(pending.TakeExpired(T0.AddSeconds(16), PendingReplies.Timeout));
            pending.End("refuel");
            Assert.False(pending.Any);
            Assert.Null(pending.TakeExpired(T0.AddMinutes(5), PendingReplies.Timeout));
        }

        [Fact]
        public void An_answered_request_is_never_reported()
        {
            var pending = new PendingReplies();
            pending.Begin("scan request", T0);
            pending.End("scan request");
            Assert.Null(pending.TakeExpired(T0.AddMinutes(1), PendingReplies.Timeout));
            Assert.Contains("scan request", PendingReplies.NoAnswer("scan request"), StringComparison.Ordinal);
        }

        [Fact]
        public void A_partial_store_trade_gives_the_count_and_the_reason()
        {
            Assert.Equal("Sold 40 of 100. The rest was refused: The store has run out of money.",
                PartialText.ShipTrade(true, 40, 100, "The store has run out of money."));
            Assert.Equal("Bought 3 of 10.", PartialText.ShipTrade(false, 3, 10, null));
            string timeout = PartialText.ShipTradeTimeout(true, 40, 100, 15);
            Assert.Contains("40 of 100 sold", timeout, StringComparison.Ordinal);
            Assert.Contains("15 seconds", timeout, StringComparison.Ordinal);
        }

        [Fact]
        public void A_short_transfer_gives_the_servers_reason()
        {
            Assert.Equal("Withdrew 40 of 100 Steel Plate; the inventory filled up.",
                PartialText.Transfer(false, 40, 100, "SteelPlate", "Moved 40 of 100; the inventory filled up."));
            Assert.Equal("Deposited 5 of 9 Iron (ingot); that was all there was.",
                PartialText.Transfer(true, 5, 9, "Ingot:Iron", "Stored 5 of 9; that was all there was."));
            Assert.Equal("Withdrew 100 of 100 Steel Plate.",
                PartialText.Transfer(false, 100, 100, "SteelPlate", "Moved 100 SteelPlate."));
            Assert.Equal("Withdrew 40 of 100 Steel Plate; there was no more room.",
                PartialText.Transfer(false, 40, 100, "SteelPlate", null));
            Assert.Equal("Withdrew 1,200 of 1,200 Magnesium Powder.",
                PartialText.Transfer(false, 1200, 1200, "Ingot:Magnesium", null, "Magnesium Powder"));
        }

        [Fact]
        public void A_count_only_leg_reply_carries_no_reason()
        {
            Assert.Null(PartialText.ShortfallReason("Moved 40 SteelPlate."));
            Assert.Null(PartialText.ShortfallReason("Stored 5 Ingot:Iron at Alpha."));
            Assert.Null(PartialText.ShortfallReason(null));
            Assert.Equal("the inventory filled up", PartialText.ShortfallReason("Moved 40 of 100; the inventory filled up."));
        }

        /// <summary>FAC-610: a dialog with no item list kept "Waiting for the server..." after the snapshot
        /// came, because nothing else ever wrote its status line.</summary>
        [Fact]
        public void AfterWait_ShowsWaitingUntilAnswered_ThenClearsOnlyItsOwnText()
        {
            Assert.Equal(StatusText.Waiting, StatusText.AfterWait("", false));
            Assert.Equal(StatusText.Waiting, StatusText.AfterWait("Pick an item first.", false));
            Assert.Equal("", StatusText.AfterWait(StatusText.Waiting, true));
            Assert.Equal("Wanted takes a whole number, 0 or more.",
                StatusText.AfterWait("Wanted takes a whole number, 0 or more.", true));
            Assert.Equal("", StatusText.AfterWait(null, true));
        }
    }
}
