using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>What <see cref="ShockEngine.Cancel"/> did.</summary>
    public sealed class ShockCancelResult
    {
        /// <summary>Shocks ended at once: brewing ones, and running ones cancelled with <c>now</c>.</summary>
        public readonly List<long> Ended = new List<long>();
        /// <summary>Running shocks moved into their decay, and when each reaches identity.</summary>
        public readonly List<KeyValuePair<long, DateTime>> Decaying = new List<KeyValuePair<long, DateTime>>();
    }

    /// <summary>
    /// The operator's mode changes (docs/world-shocks.md, Decided: the engine ships in dry-run, and
    /// Operator controls): <c>arm</c> per effect class, <c>disarm</c>, <c>cancel</c>.
    ///
    /// <para><b>Arming starts clean.</b> Every dry shock still running or brewing is ended into history
    /// (reason <c>cancelled</c>), tension goes to zero, the gap clock starts at the arm time, and the
    /// per-kind and per-faction cooldowns that dry shocks of the armed class held are lifted: a dry
    /// entry counts toward a cooldown only while its class is still dry
    /// (<see cref="CountsForCooldown"/>). The first real shock therefore cannot begin before
    /// <see cref="FactionTuning.ShockMinGapHours"/> after arming, and is chosen from the world then.</para>
    /// </summary>
    public sealed partial class ShockEngine
    {
        /// <summary><c>modifiers</c>, <c>grants</c> or <c>acts</c>: the class as the verbs and lines name it.</summary>
        public static string ClassName(ShockEffectClass cls)
        {
            switch (cls)
            {
                case ShockEffectClass.Grants: return "grants";
                case ShockEffectClass.Acts: return "acts";
                default: return "modifiers";
            }
        }

        /// <summary>
        /// Arms <paramref name="cls"/>. <c>modifiers</c> sets <see cref="Mode"/> to
        /// <see cref="ShockMode.Armed"/>; grants and acts are armed on top of it and are refused while the
        /// modifier class is dry. Starts clean (see the type's summary), logs <c>SHOCK_MODE</c> in
        /// <see cref="LastLines"/>, and moves the revision so the host writes <c>shocks.json</c>.
        /// Returns null on success, with the dry shocks discarded in <paramref name="discarded"/>,
        /// otherwise the refusal; a refusal changes nothing.
        /// </summary>
        public string Arm(ShockEffectClass cls, DateTime now, FactionTuning t, string by, out int discarded)
        {
            discarded = 0;
            _lastLines.Clear();
            _lastNotices.Clear();
            if (cls == ShockEffectClass.Modifiers)
            {
                if (IsArmed) return "modifiers are already armed";
            }
            else
            {
                if (!IsArmed) return "the modifier class is dry; arm it first with 'factions shocks arm'";
                if (cls == ShockEffectClass.Grants && _grantsArmed) return "grants are already armed";
                if (cls == ShockEffectClass.Acts && _actsArmed) return "acts are already armed";
            }

            for (int i = 0; i < _active.Count; )
            {
                ShockActiveDoc a = _active[i];
                if (!a.Dry) { i++; continue; }
                _active.RemoveAt(i);
                CollapseIfBrewing(a, now);
                End(a, "cancelled", now, t);
                discarded++;
            }

            switch (cls)
            {
                case ShockEffectClass.Modifiers: _mode = ShockMode.Armed; break;
                case ShockEffectClass.Grants: _grantsArmed = true; break;
                case ShockEffectClass.Acts: _actsArmed = true; break;
            }
            _tension = 0;
            _armedUtc = now;
            _revision++;
            _lastLines.Add(ShockReport.ModeLine(ShockMode.Armed, ClassName(cls), by, "discarded", discarded));
            RebuildModifiers(now);
            return null;
        }

        /// <summary>
        /// Returns every class to dry-run: every live shock, running or brewing, is ended with reason
        /// <c>disarmed</c> and every modifier reads identity at once. Grants already made and acts
        /// already performed stay. Dry shocks keep running dry. Logs <c>SHOCK_MODE</c>. Returns null on
        /// success, with the live shocks ended in <paramref name="ended"/>, or the refusal when nothing is armed.
        /// </summary>
        public string Disarm(DateTime now, FactionTuning t, string by, out int ended)
        {
            ended = 0;
            _lastLines.Clear();
            _lastNotices.Clear();
            if (!IsArmed && !_grantsArmed && !_actsArmed) return "nothing is armed";
            for (int i = 0; i < _active.Count; )
            {
                ShockActiveDoc a = _active[i];
                if (a.Dry) { i++; continue; }
                _active.RemoveAt(i);
                CollapseIfBrewing(a, now);
                End(a, "disarmed", now, t);
                ended++;
            }
            _mode = ShockMode.Dry;
            _grantsArmed = false;
            _actsArmed = false;
            _revision++;
            _lastLines.Add(ShockReport.ModeLine(ShockMode.Dry, "all", by, "ended", ended));
            RebuildModifiers(now);
            return null;
        }

        /// <summary>
        /// <c>factions shocks cancel &lt;id|all&gt; [now]</c>. A brewing shock ends at once. A running one
        /// enters its decay from the value it has now and ends when the decay is spent, or, with
        /// <paramref name="immediate"/>, ends at once and its modifiers read identity on the next read.
        /// Either way it ends with reason <c>cancelled</c>; dry shocks are cancelled the same way.
        /// Returns null on success (with what was done in <paramref name="result"/>), otherwise the refusal.
        /// </summary>
        public string Cancel(string which, bool immediate, DateTime now, FactionTuning t, out ShockCancelResult result)
        {
            result = new ShockCancelResult();
            _lastLines.Clear();
            _lastNotices.Clear();
            bool all = string.Equals(which, "all", StringComparison.OrdinalIgnoreCase);
            long id = 0;
            if (!all && !long.TryParse(which, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                return "expected a shock id or 'all', got '" + which + "'";
            var targets = new List<ShockActiveDoc>();
            foreach (ShockActiveDoc a in _active) if (all || a.Id == id) targets.Add(a);
            if (targets.Count == 0)
                return all ? "no shock is running or brewing" : "no running or brewing shock #" + id.ToString(CultureInfo.InvariantCulture);

            foreach (ShockActiveDoc a in targets)
            {
                bool brewing = now < a.OnsetUtc;
                if (brewing || immediate)
                {
                    _active.Remove(a);
                    CollapseIfBrewing(a, now);
                    End(a, "cancelled", now, t);
                    result.Ended.Add(a.Id);
                    continue;
                }
                IntoDecay(a, now);
                a.EndReason = "cancelled";
                _revision++;
                if (a.EndUtc <= now)
                {
                    _active.Remove(a);
                    End(a, "cancelled", now, t);
                    result.Ended.Add(a.Id);
                }
                else result.Decaying.Add(new KeyValuePair<long, DateTime>(a.Id, a.EndUtc));
            }
            RebuildModifiers(now);
            return null;
        }

        /// <summary>
        /// True when a past or running shock still holds the per-kind and per-faction cooldowns: always
        /// for a live one; for a dry one only while its effect class is still dry. Arming a class lifts
        /// the cooldowns its dry shocks took, which is how arming starts clean.
        /// </summary>
        private bool CountsForCooldown(bool dry, ShockKind kind)
        {
            if (!dry) return true;
            ShockDefinition d = ShockDefinitions.Get(kind);
            return d == null || IsDryFor(d.EffectClass);
        }

        /// <summary>Moves a running shock's decay to start now, from the envelope's present value, so
        /// the factors fall to identity along the kind's decay slope. A shock already decaying keeps
        /// its decay.</summary>
        private static void IntoDecay(ShockActiveDoc a, DateTime now)
        {
            if (now >= a.DecayUtc) return;
            double e = EnvelopeAt(a, now);
            double decay = Math.Max(0.0, (a.EndUtc - a.DecayUtc).TotalHours);
            a.EndUtc = now.AddHours(decay * e);
            a.DecayUtc = a.EndUtc.AddHours(-decay);
            if (a.PlateauUtc > a.DecayUtc) a.PlateauUtc = a.DecayUtc;
            if (a.OnsetUtc > a.PlateauUtc) a.PlateauUtc = a.OnsetUtc;
        }

        /// <summary>A shock ended before its onset never began: its phase times collapse to
        /// <paramref name="now"/>, so its history row does not hold an onset in the future (which the
        /// gap clock and cooldowns would read).</summary>
        private static void CollapseIfBrewing(ShockActiveDoc a, DateTime now)
        {
            if (now >= a.OnsetUtc) return;
            a.OnsetUtc = now;
            a.PlateauUtc = now;
            a.DecayUtc = now;
            a.EndUtc = now;
        }
    }
}
