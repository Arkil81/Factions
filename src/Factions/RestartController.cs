using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Factions.Core;
using Torch.API;
using Torch.API.Managers;
using Torch.API.Session;

namespace Factions
{
    /// <summary>
    /// Runs <c>factions restart &lt;seconds&gt;</c>: Torch-cadence chat countdown, then a save that is waited on,
    /// then <c>Restart(save: false)</c> only if that save succeeded (FAC-676). On the AWL cluster AMPUtilities
    /// kills the process as soon as Torch's own restart starts its save, so a save that has not finished
    /// before the restart call is lost; with <c>save: false</c> the prefix kills without starting one.
    /// Ticked from the game thread every frame.
    /// </summary>
    internal sealed class RestartController
    {
        /// <summary>How long the save may take before the restart is called off.</summary>
        public const int SaveTimeoutMs = 120000;

        private readonly ITorchBase _torch;
        private readonly Action<string> _outbox;
        private readonly RestartCountdown _countdown = new RestartCountdown();
        private Task<GameSaveResult> _save;
        private Stopwatch _saveClock;
        private string _source;

        public RestartController(ITorchBase torch, Action<string> outbox)
        {
            _torch = torch;
            _outbox = outbox;
        }

        /// <summary>
        /// <c>factions restart</c> (status), <c>factions restart &lt;seconds&gt;</c>, <c>factions restart cancel</c>.
        /// <paramref name="t"/> is the whole tokenised line; <paramref name="source"/> names who asked, for the log.
        /// </summary>
        public string Handle(string[] t, string source)
        {
            DateTime now = DateTime.UtcNow;
            string arg = t.Length > 2 ? t[2] : null;

            if (arg == null) return Status(now);

            if (string.Equals(arg, "cancel", StringComparison.OrdinalIgnoreCase))
            {
                RestartCountdown.Phase phase = _countdown.State;
                int left = _countdown.SecondsLeft(now);
                if (!_countdown.Cancel()) return "restart: nothing to cancel.";
                ClearTorchPending();
                Chat(RestartCountdown.CancelledText);
                FactionsPlugin.Log.Info("RESTART_CANCELLED phase=" + phase + " secondsLeft=" + left + " source=" + source);
                return phase == RestartCountdown.Phase.Saving
                    ? "restart: cancelled. The save already under way will finish; no restart follows it."
                    : "restart: cancelled with " + left + " s left.";
            }

            int seconds;
            if (!RestartCountdown.TryParseSeconds(arg, out seconds))
                return "restart: expected whole seconds 0-" + RestartCountdown.MaxSeconds
                     + ", or 'cancel'. Usage: factions restart <seconds>|cancel";

            if (_save != null)
                return "restart: a save from a cancelled restart is still finishing; try again in a few seconds.";
            if (_torch.IsRestartPending && !_countdown.Active)
                return "restart: Torch already has a restart pending (a plain !restart). Cancel that one with !restart cancel first.";
            if (!_countdown.Start(now, seconds))
                return "restart: already " + (_countdown.State == RestartCountdown.Phase.Saving
                    ? "saving before restart."
                    : "counting down, " + _countdown.SecondsLeft(now) + " s left.")
                    + " 'factions restart cancel' first.";

            _source = source;
            _torch.IsRestartPending = true;
            _torch.SecondsUntilRestart = seconds;
            FactionsPlugin.Log.Info("RESTART_COUNTDOWN seconds=" + seconds + " source=" + source);
            return "restart: counting down " + seconds + " s. At zero the game is saved; the server restarts only"
                 + " once that save has succeeded. The save result is written to the outbox and the Torch log"
                 + " (RESTART_SAVED / RESTART_ABORTED).";
        }

        /// <summary>Advances the countdown and, once saving, polls the save. Game thread.</summary>
        public void Tick()
        {
            if (_save != null)
            {
                if (!_save.IsCompleted) return;
                FinishSave();
                return;
            }
            if (_countdown.State != RestartCountdown.Phase.Counting) return;

            DateTime now = DateTime.UtcNow;
            _torch.SecondsUntilRestart = _countdown.SecondsLeft(now);
            RestartStep step = _countdown.Tick(now);
            if (step.Kind == RestartStepKind.Announce)
            {
                Chat(step.Text);
            }
            else if (step.Kind == RestartStepKind.Save)
            {
                Chat(step.Text);
                FactionsPlugin.Log.Info("RESTART_SAVING source=" + _source);
                _saveClock = Stopwatch.StartNew();
                try { _save = _torch.Save(SaveTimeoutMs); }
                catch (Exception ex)
                {
                    FactionsPlugin.Log.Warn(ex, "RESTART_ABORTED result=exception");
                    _save = null;
                    Abort("exception");
                    return;
                }
                if (_save == null)
                {
                    FactionsPlugin.Log.Warn("RESTART_ABORTED result=not-started source=" + _source);
                    Abort("not-started");
                }
            }
        }

        private void FinishSave()
        {
            Task<GameSaveResult> save = _save;
            _save = null;
            long ms = _saveClock != null ? _saveClock.ElapsedMilliseconds : -1;
            GameSaveResult result = save.IsFaulted || save.IsCanceled ? GameSaveResult.UnknownError : save.Result;
            bool cancelled = !_countdown.Active;
            bool restart = _countdown.SaveFinished(result == GameSaveResult.Success);

            if (restart)
            {
                FactionsPlugin.Log.Info("RESTART_SAVED result=" + result + " ms=" + ms + " source=" + _source);
                _outbox("RESTART: saved (" + result + ", " + ms + " ms); restarting.");
                _torch.SecondsUntilRestart = -1;
                _torch.Invoke(() => _torch.Restart(false));
                return;
            }
            if (cancelled)
            {
                FactionsPlugin.Log.Info("RESTART_SAVED result=" + result + " ms=" + ms + " restart=cancelled source=" + _source);
                _outbox("RESTART: saved (" + result + ", " + ms + " ms); the restart was cancelled, so none follows.");
                return;
            }
            FactionsPlugin.Log.Warn("RESTART_ABORTED result=" + result + " ms=" + ms + " source=" + _source);
            Abort(result.ToString());
        }

        private void Abort(string reason)
        {
            _countdown.Cancel();
            ClearTorchPending();
            Chat(RestartCountdown.SaveFailedText);
            _outbox("RESTART: the save did not succeed (" + reason + "); the restart is called off and the server keeps running.");
        }

        private void ClearTorchPending()
        {
            _torch.IsRestartPending = false;
            _torch.SecondsUntilRestart = -1;
        }

        private string Status(DateTime now)
        {
            switch (_countdown.State)
            {
                case RestartCountdown.Phase.Counting:
                    return "restart: counting down, " + _countdown.SecondsLeft(now) + " of " + _countdown.StartedSeconds
                         + " s left (source=" + _source + ").";
                case RestartCountdown.Phase.Saving:
                    return "restart: saving before restart, " + (_saveClock != null ? _saveClock.ElapsedMilliseconds : 0) + " ms so far.";
                default:
                    return "restart: idle. Usage: factions restart <seconds>|cancel";
            }
        }

        private void Chat(string text)
        {
            try
            {
                IChatManagerClient chat = _torch.CurrentSession != null
                    ? _torch.CurrentSession.Managers.GetManager<IChatManagerClient>()
                    : null;
                if (chat != null) chat.SendMessageAsSelf(text);
            }
            catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "Restart chat notice failed."); }
        }
    }
}
