using System;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>What a <see cref="RestartCountdown"/> asks its host to do on one tick.</summary>
    public enum RestartStepKind
    {
        None = 0,
        /// <summary>Post <see cref="RestartStep.Text"/> to server chat.</summary>
        Announce = 1,
        /// <summary>The countdown reached zero: start the save, then report it with
        /// <see cref="RestartCountdown.SaveFinished"/>.</summary>
        Save = 2,
    }

    /// <summary>One tick's instruction from a <see cref="RestartCountdown"/>.</summary>
    public struct RestartStep
    {
        public RestartStepKind Kind;
        public string Text;

        public static readonly RestartStep Nothing = new RestartStep { Kind = RestartStepKind.None };
    }

    /// <summary>
    /// A server restart whose save comes after the countdown and is finished before the restart begins.
    ///
    /// <para>Torch's own <c>!restart</c> saves at zero, but on the AWL cluster AMPUtilities replaces
    /// <c>TorchServer.Restart</c> with a prefix that starts the save and kills the process on the next line,
    /// so that save never completes and the world reloads from the last one that did (FAC-676). The host
    /// therefore saves first, waits for the result, and restarts with <c>save: false</c> only after a
    /// successful save.</para>
    ///
    /// <para>Chat follows Torch's restart cadence: hourly, every 15 minutes in the last hour, every minute
    /// from 10 minutes, and every second for the last 10.</para>
    /// </summary>
    public sealed class RestartCountdown
    {
        /// <summary>The longest countdown accepted: one day.</summary>
        public const int MaxSeconds = 86400;

        /// <summary>Chat posted at zero, as Torch posts it.</summary>
        public const string SavingText = "Saving game before restart.";

        /// <summary>Chat posted when a countdown is cancelled, as Torch posts it.</summary>
        public const string CancelledText = "Restart cancelled.";

        /// <summary>Chat posted when the save fails and the restart is called off.</summary>
        public const string SaveFailedText = "Restart cancelled: the game could not be saved.";

        public enum Phase { Idle, Counting, Saving }

        private DateTime _deadlineUtc;
        private int _lastSecondSeen;

        public Phase State { get; private set; }

        /// <summary>The countdown length it was started with.</summary>
        public int StartedSeconds { get; private set; }

        public bool Active { get { return State != Phase.Idle; } }

        /// <summary>Whole seconds left, rounded up; 0 once the deadline has passed or nothing is counting.</summary>
        public int SecondsLeft(DateTime nowUtc)
        {
            if (State != Phase.Counting) return 0;
            double left = (_deadlineUtc - nowUtc).TotalSeconds;
            return left <= 0 ? 0 : (int)Math.Ceiling(left);
        }

        /// <summary>Starts counting. False while a countdown or its save is already under way.</summary>
        public bool Start(DateTime nowUtc, int seconds)
        {
            if (Active) return false;
            if (seconds < 0) seconds = 0;
            if (seconds > MaxSeconds) seconds = MaxSeconds;
            StartedSeconds = seconds;
            _deadlineUtc = nowUtc.AddSeconds(seconds);
            _lastSecondSeen = seconds + 1;
            State = Phase.Counting;
            return true;
        }

        /// <summary>
        /// Advances to <paramref name="nowUtc"/>. Returns at most one step per call: the announcement for
        /// the lowest second crossed since the last call, if it has one, or <see cref="RestartStepKind.Save"/>
        /// once at zero. A frame that stalls across several announced seconds posts only the latest.
        /// </summary>
        public RestartStep Tick(DateTime nowUtc)
        {
            if (State != Phase.Counting) return RestartStep.Nothing;

            int left = SecondsLeft(nowUtc);
            int previous = _lastSecondSeen;
            if (left >= previous) return RestartStep.Nothing;
            _lastSecondSeen = left;

            if (left == 0)
            {
                State = Phase.Saving;
                return new RestartStep { Kind = RestartStepKind.Save, Text = SavingText };
            }

            string text = null;
            for (int s = left; s < previous && text == null; s++) text = Announcement(s);
            return text == null
                ? RestartStep.Nothing
                : new RestartStep { Kind = RestartStepKind.Announce, Text = text };
        }

        /// <summary>
        /// Ends the save phase. Returns true when the host should restart now: the save succeeded and the
        /// countdown was not cancelled while it ran.
        /// </summary>
        public bool SaveFinished(bool succeeded)
        {
            bool restart = State == Phase.Saving && succeeded;
            State = Phase.Idle;
            return restart;
        }

        /// <summary>Stops a countdown, or stops a save in progress from being followed by a restart.
        /// False when nothing was active.</summary>
        public bool Cancel()
        {
            if (!Active) return false;
            State = Phase.Idle;
            return true;
        }

        /// <summary>
        /// Torch's restart chat for <paramref name="secondsLeft"/>, or null when that second announces
        /// nothing. The one difference from Torch is that 10 minutes is announced: Torch's every-minute
        /// window starts below 600 s, so a countdown of 10 to 15 minutes says nothing until 9.
        /// </summary>
        public static string Announcement(int secondsLeft)
        {
            int i = secondsLeft;
            if (i >= 3600 && i % 3600 == 0)
                return "Restarting server in " + (i / 3600) + " hour" + Plural(i / 3600) + ".";
            if (i < 3600 && i >= 900 && i % 900 == 0)
                return "Restarting server in " + (i / 60) + " minute" + Plural(i / 60) + ".";
            if (i <= 600 && i >= 60 && i % 60 == 0)
                return "Restarting server in " + (i / 60) + " minute" + Plural(i / 60) + ".";
            if (i < 11 && i > 0)
                return "Restarting server in " + i + " second" + Plural(i) + ".";
            return null;
        }

        /// <summary>Reads a countdown length in whole seconds, 0 to <see cref="MaxSeconds"/>.</summary>
        public static bool TryParseSeconds(string text, out int seconds)
        {
            seconds = 0;
            if (string.IsNullOrEmpty(text)) return false;
            int value;
            if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value)) return false;
            if (value > MaxSeconds) return false;
            seconds = value;
            return true;
        }

        private static string Plural(int n) { return n == 1 ? "" : "s"; }
    }
}
