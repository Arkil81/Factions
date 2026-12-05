using System.Collections.Generic;
using System.Linq;
using FactionsUI;
using FactionsUI.Respawn;
using FactionsUI.Settings.Tools;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-569: the client introduces itself, says when the link failed, and points at the
    /// next step. The text and the state machines behind it are SE-free and read here; what they look
    /// like on screen is only visible in game.</summary>
    public class FirstContactTests
    {
        // ---- LinkWatch --------------------------------------------------------------------------

        private static List<LinkStep> Run(LinkWatch watch, int ticks, bool canSend = true)
        {
            var steps = new List<LinkStep>();
            for (int i = 0; i < ticks; i++)
            {
                LinkStep step = watch.Tick(canSend);
                if (step != LinkStep.None) steps.Add(step);
            }
            return steps;
        }

        [Fact]
        public void LinkWatch_FiveUnansweredTries_GiveUpOnceAfterOneMoreInterval()
        {
            var watch = new LinkWatch();
            // Five sends land on ticks 0, 300, ... 1200; the give-up a full interval after the fifth.
            List<LinkStep> beforeGiveUp = Run(watch, LinkWatch.RetryIntervalTicks * LinkWatch.MaxAttempts);
            Assert.Equal(Enumerable.Repeat(LinkStep.Send, LinkWatch.MaxAttempts), beforeGiveUp);
            Assert.Equal(LinkState.Linking, watch.State);

            List<LinkStep> after = Run(watch, LinkWatch.RetryIntervalTicks * 3);
            Assert.Equal(new[] { LinkStep.GaveUp }, after);
            Assert.Equal(LinkState.NoAnswer, watch.State);
            Assert.Equal(LinkWatch.MaxAttempts, watch.Attempts);
        }

        [Fact]
        public void LinkWatch_WithoutASession_NeverTriesAndNeverGivesUp()
        {
            // Single player: no server to link to, so no "not linked" notice either.
            var watch = new LinkWatch();
            Assert.Empty(Run(watch, LinkWatch.RetryIntervalTicks * 20, canSend: false));
            Assert.Equal(LinkState.Waiting, watch.State);
            Assert.Equal(0, watch.Attempts);
        }

        [Fact]
        public void LinkWatch_AGrantStopsTheTriesAndTheGiveUp()
        {
            var watch = new LinkWatch();
            Run(watch, LinkWatch.RetryIntervalTicks * 2);
            watch.Granted();
            Assert.Empty(Run(watch, LinkWatch.RetryIntervalTicks * 20));
            Assert.Equal(LinkState.Linked, watch.State);
        }

        [Fact]
        public void LinkWatch_RetryRearmsOnlyAfterNoAnswer()
        {
            var watch = new LinkWatch();
            Assert.False(watch.Retry());   // still linking: leave it alone
            Run(watch, LinkWatch.RetryIntervalTicks * (LinkWatch.MaxAttempts + 1));
            Assert.Equal(LinkState.NoAnswer, watch.State);

            Assert.True(watch.Retry());
            Assert.Equal(LinkState.Waiting, watch.State);
            Assert.Equal(new[] { LinkStep.Send }, Run(watch, 1));

            var refused = new LinkWatch();
            Run(refused, 1);
            refused.Refused(true, "protocol 65");
            Assert.False(refused.Retry());   // a refusal is final until the server changes
            Assert.Empty(Run(refused, LinkWatch.RetryIntervalTicks * 20));
            Assert.Equal(LinkState.RefusedProtocol, refused.State);
        }

        [Fact]
        public void LinkWatch_ResetStartsAFreshRound()
        {
            var watch = new LinkWatch();
            Run(watch, LinkWatch.RetryIntervalTicks * (LinkWatch.MaxAttempts + 1));
            watch.Reset();
            Assert.Equal(0, watch.Attempts);
            Assert.Equal(new[] { LinkStep.Send }, Run(watch, 1));
        }

        // ---- Text -------------------------------------------------------------------------------

        [Fact]
        public void Welcome_NamesTheMapKeyAltAndBothTabs()
        {
            List<string> lines = FirstContactText.Welcome("M", map: true, scanner: true, assets: true, events: true);
            string all = string.Join("\n", lines);
            Assert.Contains("[M] opens the map", all);
            Assert.Contains("hold [Alt]", all);
            Assert.Contains("signal mode", all);
            Assert.Contains("Assets tab", all);
            Assert.Contains("Events tab", all);
            Assert.Contains("Plugins > Factions UI", all);
        }

        [Fact]
        public void Welcome_LeavesOutWhatTheServerDidNotGrant_AndNeverNamesAnUnboundKey()
        {
            List<string> bare = FirstContactText.Welcome("M", map: false, scanner: false, assets: false, events: false);
            string all = string.Join("\n", bare);
            Assert.DoesNotContain("map", all.Replace("Factions UI", ""), System.StringComparison.Ordinal);
            Assert.DoesNotContain("Alt", all, System.StringComparison.Ordinal);
            Assert.DoesNotContain("Terminal", all, System.StringComparison.Ordinal);

            string unbound = string.Join("\n", FirstContactText.Welcome(null, true, false, false, false));
            Assert.Contains("map key is unbound", unbound);
            Assert.DoesNotContain("[]", unbound, System.StringComparison.Ordinal);
            Assert.DoesNotContain("[None]", string.Join("\n", FirstContactText.Welcome("None", true, false, false, false)),
                System.StringComparison.Ordinal);
        }

        [Fact]
        public void NoAnswer_SaysNotLinkedAndHowToRetry()
        {
            Assert.Contains("not linked to this server", FirstContactText.NoAnswer("M"));
            Assert.Contains("[M] tries again", FirstContactText.NoAnswer("M"));
            Assert.DoesNotContain("tries again", FirstContactText.NoAnswer(null), System.StringComparison.Ordinal);
        }

        [Fact]
        public void MapUnavailable_GivesACauseForEveryState()
        {
            foreach (LinkState state in System.Enum.GetValues(typeof(LinkState)))
            {
                string text = FirstContactText.MapUnavailable(state, retried: false);
                Assert.False(string.IsNullOrEmpty(text));
                Assert.StartsWith("Factions map:", text, System.StringComparison.Ordinal);
            }
            Assert.Contains("Trying again", FirstContactText.MapUnavailable(LinkState.Waiting, retried: true));
            Assert.Contains("different versions", FirstContactText.MapUnavailable(LinkState.RefusedProtocol, false));
        }

        [Fact]
        public void LinkStatus_NamesTheServerVersionWhenLinked()
        {
            Assert.Equal("Link: linked to Factions v0.662.0.",
                FirstContactText.LinkStatus(true, LinkState.Linked, "v0.662.0", 1, null));
            Assert.Equal("Link: not in a multiplayer game.",
                FirstContactText.LinkStatus(false, LinkState.Linked, "v0.662.0", 1, null));
            Assert.Contains("try 3 of 5", FirstContactText.LinkStatus(true, LinkState.Linking, null, 3, null));
            Assert.Contains("malformed", FirstContactText.LinkStatus(true, LinkState.Refused, null, 1, "malformed"));
        }

        [Fact]
        public void CommitHint_NamesTheBoundKeyOrTheMap()
        {
            Assert.Equal("  [Ctrl+K] to create", FirstContactText.CommitHint("Ctrl+K"));
            Assert.Equal("  create it from the map", FirstContactText.CommitHint(null));
            Assert.Equal("  create it from the map", FirstContactText.CommitHint("None"));
        }

        [Fact]
        public void CommitKeyRefusal_SaysWhyTheKeyDidNothing_AndNothingWhenItActs()
        {
            Assert.Contains("[J]", FirstContactText.CommitKeyRefusal(false, false, false, "J"));
            Assert.Contains("Expand here on the map", FirstContactText.CommitKeyRefusal(false, false, false, null));
            Assert.Contains("Waiting", FirstContactText.CommitKeyRefusal(true, false, false, "J"));
            Assert.Contains("not clear", FirstContactText.CommitKeyRefusal(true, true, false, "J"));
            Assert.Null(FirstContactText.CommitKeyRefusal(true, true, true, "J"));
        }

        [Fact]
        public void EveryLineIsAscii()
        {
            // SE's fonts drop glyphs they do not have; an em dash can vanish from the line.
            var lines = new List<string>();
            lines.AddRange(FirstContactText.Welcome("M", true, true, true, true));
            lines.AddRange(FirstContactText.Welcome(null, true, true, true, false));
            lines.AddRange(FirstContactText.Welcome("M", false, false, false, true));
            lines.Add(FirstContactText.NoAnswer("M"));
            lines.Add(FirstContactText.Refused("malformed"));
            foreach (LinkState state in System.Enum.GetValues(typeof(LinkState)))
            {
                lines.Add(FirstContactText.MapUnavailable(state, false));
                lines.Add(FirstContactText.MapUnavailable(state, true));
                lines.Add(FirstContactText.LinkStatus(true, state, "v1", 2, "why"));
            }
            lines.Add(FirstContactText.CommitHint("K"));
            lines.Add(FirstContactText.CommitHint(null));
            lines.Add(FirstContactText.CommitKeyRefusal(false, false, false, null));
            lines.Add(FirstContactText.CommitKeyRefusal(true, false, false, null));
            lines.Add(FirstContactText.CommitKeyRefusal(true, true, false, null));
            lines.Add(FirstContactText.OccupiedOpenMap("M"));
            lines.Add(FirstContactText.OccupiedOpenMap(null));
            lines.Add(FirstContactText.NpcFactionReadout);
            lines.Add(FirstContactText.NpcFactionNotice);
            lines.Add(FirstContactText.CommitDropped);
            for (byte b = 0; b < 8; b++) lines.Add(RespawnRowText.Tooltip(b));

            foreach (string line in lines)
                foreach (char ch in line)
                    Assert.True(ch == '\n' || (ch >= 0x20 && ch < 0x7F), "non-ASCII or control char in: " + line);
        }

        // ---- Expand commit watch ----------------------------------------------------------------

        [Fact]
        public void CommitWatch_AReadoutAheadOfTheAnswerMeansTheCommitWasDropped()
        {
            var watch = new ExpandCommitWatch();
            watch.Sent(41);
            Assert.True(watch.OnReadout());
            Assert.False(watch.OnReadout());   // said once
        }

        [Fact]
        public void CommitWatch_AnAnsweredCommitIsNotDropped()
        {
            var watch = new ExpandCommitWatch();
            watch.Sent(41);
            Assert.True(watch.OnCommitted());
            Assert.False(watch.OnReadout());   // the fresh quote after a success
        }

        [Fact]
        public void CommitWatch_AnUnpromptedAnswerIsTold()
        {
            // The no-faction and NPC-faction answers come as committed statuses nobody asked for.
            var watch = new ExpandCommitWatch();
            Assert.False(watch.OnCommitted());
            watch.Sent(0);   // quote id 0 still counts as sent
            Assert.True(watch.Pending);
        }

        // ---- SIG --------------------------------------------------------------------------------

        [Fact]
        public void Signature_ShowsOnlyForTheSeatedGridWhileFresh()
        {
            var reading = new SignatureReading();
            reading.Accept(1.25, nowSeconds: 10, seatedGridId: 7);
            Assert.Equal(1.25, reading.Current(12, 7));
            Assert.Equal(0, reading.Current(12, 0));     // on foot
            Assert.Equal(0, reading.Current(12, 8));     // another ship, before its first sample
            Assert.Equal(0, reading.Current(10 + SignatureReading.StaleSeconds + 0.1, 7));   // stale

            reading.Accept(0, 13, 7);                    // unresolved grid: keep the last good one
            Assert.Equal(1.25, reading.Current(14, 7));
            reading.Accept(2.5, 14, 8);
            Assert.Equal(2.5, reading.Current(15, 8));
            reading.Clear();
            Assert.Equal(0, reading.Current(15, 8));
        }

        // ---- Respawn ----------------------------------------------------------------------------

        [Fact]
        public void RespawnTooltip_ExplainsEachStatus()
        {
            Assert.Contains("shared by all your stations", RespawnRowText.Tooltip(0));
            Assert.Contains("founded station", RespawnRowText.Tooltip(0));
            Assert.Contains("safe zone", RespawnRowText.Tooltip(3));
            Assert.Contains("5 minutes", RespawnRowText.Tooltip(4));
            Assert.Contains("no founded station", RespawnRowText.Tooltip(1));
            var distinct = new HashSet<string>();
            for (byte b = 0; b <= 5; b++) distinct.Add(RespawnRowText.Tooltip(b));
            Assert.Equal(6, distinct.Count);
        }

        // ---- Keybind modifiers ------------------------------------------------------------------

        [Fact]
        public void KeyChord_ExactAlwaysMatches()
        {
            Assert.True(KeyChord.ModifiersMatch(false, false, false, false, false, false, lenient: false));
            Assert.True(KeyChord.ModifiersMatch(true, false, true, true, false, true, lenient: false));
            Assert.False(KeyChord.ModifiersMatch(false, false, false, false, true, false, lenient: false));
        }

        [Fact]
        public void KeyChord_LenientBareBindingToleratesAltAndShiftButNotCtrl()
        {
            Assert.True(KeyChord.ModifiersMatch(false, false, false, false, true, false, lenient: true));
            Assert.True(KeyChord.ModifiersMatch(false, false, false, false, false, true, lenient: true));
            Assert.False(KeyChord.ModifiersMatch(false, false, false, true, false, false, lenient: true));
            // A chord binding never fires leniently on a different chord.
            Assert.False(KeyChord.ModifiersMatch(false, true, false, false, true, true, lenient: true));
            Assert.False(KeyChord.ModifiersMatch(true, false, false, false, false, false, lenient: true));
        }
    }
}
