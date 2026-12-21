using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>One (kind, target) pair the engine could fire: the target's fit, the pair's leverage, the
    /// precondition's cause and the plan.</summary>
    public sealed class ShockCandidate
    {
        public string Target;
        public double Fit;
        public double Leverage;
        public string Cause;
        public ShockPlan Plan;
    }

    /// <summary>One kind's standing on a beat: why it is refused, or its candidates, the best of them and
    /// its hazard.</summary>
    public sealed class ShockKindEvaluation
    {
        public ShockDefinition Definition;
        /// <summary>Null when the kind may fire; otherwise <c>active</c>, <c>domain_active</c>,
        /// <c>cooldown</c>, <c>no_target</c>, or <c>precondition</c> for a world-wide kind.</summary>
        public string Refusal;
        /// <summary>For <c>no_target</c>: how many factions each exclusion or failed precondition removed,
        /// and the last precondition's cause.</summary>
        public string RefusalDetail;
        /// <summary>Hours of the kind's own cooldown left; 0 when none.</summary>
        public double CooldownHours;
        public double Novelty = 1.0;
        /// <summary>Chance per beat this kind fires, before the global gates.</summary>
        public double Hazard;
        public readonly List<ShockCandidate> Candidates = new List<ShockCandidate>();
        public ShockCandidate Best;
    }

    /// <summary>The engine's view of one beat: the global gate, tension, and each defined kind.</summary>
    public sealed class ShockEvaluation
    {
        public DateTime Now;
        /// <summary>Null when the gates are open; otherwise <c>turbulence</c>, <c>warmup</c>,
        /// <c>max_active</c> or <c>gap</c>.</summary>
        public string Gate;
        /// <summary>Hours until the gate opens by the clock (warm-up, gap); 0 otherwise.</summary>
        public double GateHours;
        public double Tension;
        public double TotalHazard;
        public readonly List<ShockKindEvaluation> Kinds = new List<ShockKindEvaluation>();
    }

    public sealed partial class ShockEngine
    {
        /// <summary>Tension earned per week at or above the trigger index, in shocks' worth. With
        /// <see cref="FactionTuning.ShockBackgroundPerWeek"/> it gives about one shock every two days.</summary>
        public const double FullTensionPerWeek = 1.5;
        /// <summary>Tension one shock costs, and the most the world can hold.</summary>
        public const double TensionPerShock = 1.0;
        /// <summary>Scales every kind's base rate into a per-beat chance at full tension.</summary>
        public const double HazardGain = 4.0;

        // ---- tension ----

        /// <summary>
        /// Adds one beat's tension: the full rate scaled by how far <c>S</c> is toward the trigger index,
        /// plus the background rate, capped at one shock's worth. A beat with no index reading earns the
        /// background only.
        /// </summary>
        private void AccrueTension(StagnationReading r, FactionTuning t)
        {
            double s = r != null && !double.IsNaN(r.S) ? r.S : 0.0;
            double trigger = t.ShockTriggerIndex > 0 ? t.ShockTriggerIndex : 0.6;
            double perWeek = Clamp01(s / trigger) * FullTensionPerWeek + Math.Max(0.0, t.ShockBackgroundPerWeek);
            double add = perWeek * StagnationIndex.BeatHours(t) / 168.0;
            double next = Math.Min(TensionPerShock, _tension + add);
            if (next != _tension) { _tension = next; _revision++; }
        }

        // ---- gates ----

        /// <summary>The latest onset the engine knows of: running and brewing shocks (a brewing one's
        /// onset lies ahead), history, and the arm time.</summary>
        public DateTime LastOnsetUtc()
        {
            DateTime last = _armedUtc;
            foreach (ShockActiveDoc a in _active) if (a.OnsetUtc > last) last = a.OnsetUtc;
            foreach (ShockHistoryDoc h in _history) if (h.StartUtc > last) last = h.StartUtc;
            return last;
        }

        /// <summary>
        /// The first global gate that is shut, or null when every one is open (docs/world-shocks.md, When
        /// a shock fires): turbulence under its line, the warm-up over, a free active slot, and
        /// <see cref="FactionTuning.ShockMinGapHours"/> since the last onset.
        /// </summary>
        public string GateRefusal(DateTime now, FactionTuning t, out double hoursLeft)
        {
            hoursLeft = 0;
            StagnationReading r = Latest;
            if (r != null && r.T > t.ShockTurbulenceLine) return "turbulence";
            double warm = _startedUtc == DateTime.MinValue ? t.ShockWarmupDays * 24.0
                                                           : t.ShockWarmupDays * 24.0 - (now - _startedUtc).TotalHours;
            if (warm > 0) { hoursLeft = warm; return "warmup"; }
            if (_active.Count >= Math.Min(ActiveHardCap, Math.Max(0, t.ShockMaxActive))) return "max_active";
            DateTime last = LastOnsetUtc();
            if (last != DateTime.MinValue)
            {
                double gap = t.ShockMinGapHours - (now - last).TotalHours;
                if (gap > 0) { hoursLeft = gap; return "gap"; }
            }
            return null;
        }

        /// <summary>Why <paramref name="d"/> may not fire now, whatever the target: the same kind or
        /// another of its domain active, or its own cooldown since its last onset.</summary>
        public string KindRefusal(ShockDefinition d, DateTime now, out double cooldownHours)
        {
            cooldownHours = 0;
            foreach (ShockActiveDoc a in _active)
            {
                if (a.Kind == d.Kind) return "active";
                ShockDefinition other = ShockDefinitions.Get(a.Kind);
                if (other != null && other.Domain == d.Domain) return "domain_active";
            }
            DateTime last = LastOnsetOf(d.Kind);
            if (last != DateTime.MinValue)
            {
                double left = d.CooldownDays * 24.0 - (now - last).TotalHours;
                if (left > 0) { cooldownHours = left; return "cooldown"; }
            }
            return null;
        }

        private DateTime LastOnsetOf(ShockKind kind)
        {
            DateTime last = DateTime.MinValue;
            foreach (ShockActiveDoc a in _active) if (a.Kind == kind && a.OnsetUtc > last && CountsForCooldown(a.Dry, a.Kind)) last = a.OnsetUtc;
            foreach (ShockHistoryDoc h in _history) if (h.Kind == kind && h.StartUtc > last && CountsForCooldown(h.Dry, h.Kind)) last = h.StartUtc;
            return last;
        }

        /// <summary>
        /// Why <paramref name="tag"/> may not be the target of <paramref name="d"/> on account of earlier
        /// shocks: it is the target of a running or brewing shock, or it was the target of a shock on the
        /// same axis (hit, or empowered) inside <see cref="FactionTuning.ShockFactionCooldownDays"/>, or, for
        /// a grant, it is barred by the windfall breaker (<see cref="WindfallBar"/>).
        /// </summary>
        public string TargetCooldown(ShockDefinition d, string tag, DateTime now, FactionTuning t)
        {
            foreach (ShockActiveDoc a in _active)
                if (a.Subjects != null && a.Subjects.Length > 0 && a.Subjects[0] == tag) return "target_active";
            double days = Math.Max(0.0, t.ShockFactionCooldownDays);
            foreach (ShockHistoryDoc h in _history)
            {
                if (h.Subjects == null || h.Subjects.Length == 0 || h.Subjects[0] != tag || !CountsForCooldown(h.Dry, h.Kind)) continue;
                ShockDefinition hd = ShockDefinitions.Get(h.Kind);
                if (hd == null || hd.Axis != d.Axis) continue;
                if ((now - h.StartUtc).TotalDays < days) return "faction_cooldown";
            }
            return d.EffectClass == ShockEffectClass.Grants ? WindfallBar(tag, now) : null;
        }

        /// <summary>Damps a kind that fired recently: 1 when it never has or not for three cooldowns,
        /// down to 0.25 just after its cooldown.</summary>
        public double Novelty(ShockDefinition d, DateTime now)
        {
            DateTime last = LastOnsetOf(d.Kind);
            if (last == DateTime.MinValue) return 1.0;
            double span = Math.Max(1.0, 3.0 * d.CooldownDays);
            return 0.25 + 0.75 * Clamp01((now - last).TotalDays / span);
        }

        // ---- leverage ----

        /// <summary>
        /// How far firing <paramref name="d"/> at a target of fit <paramref name="fit"/> would move the
        /// stagnation the engine measures: the kind's affinity-weighted mean of the indicators' stillness,
        /// times the fit. An indicator the reading lacks is left out; with none available the mean
        /// reads 0.5.
        /// </summary>
        public static double Leverage(ShockDefinition d, StagnationReading r, double fit)
        {
            if (d == null) return 0;
            double sum = 0, weights = 0;
            for (int i = 0; i < StagnationIndicators.Count; i++)
            {
                double a = d.AffinityFor((StagnationIndicator)i);
                if (a <= 0 || r == null) continue;
                double? s = r.Stillness[i];
                if (!s.HasValue || double.IsNaN(s.Value)) continue;
                sum += a * Clamp01(s.Value);
                weights += a;
            }
            double still = weights > 0 ? sum / weights : 0.5;
            return still * Clamp01(fit);
        }

        // ---- evaluation ----

        private ShockContext Context(IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            return new ShockContext
            {
                States = states,
                World = world,
                Tuning = t,
                Now = world.UtcNow,
                Reading = Latest,
                Facts = ShockFacts.Build(states, world, t, _index),
            };
        }

        /// <summary>
        /// Every defined kind's standing now: refused (and why), or its eligible targets with their fit,
        /// leverage, cause and plan, and its hazard per beat. Reads state and writes nothing.
        /// </summary>
        public ShockEvaluation Evaluate(IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            var ev = new ShockEvaluation { Tension = _tension };
            if (world == null || t == null) return ev;
            if (states == null) states = new List<FactionState>();
            DateTime now = world.UtcNow;
            ev.Now = now;
            double gateHours;
            ev.Gate = GateRefusal(now, t, out gateHours);
            ev.GateHours = gateHours;
            ShockContext ctx = Context(states, world, t);
            double beatShare = StagnationIndex.BeatHours(t) / 168.0;
            foreach (ShockDefinition d in ShockDefinitions.All())
            {
                ShockKindEvaluation ke = EvaluateKind(d, ctx);
                if (ke.Refusal == null && ke.Best != null)
                    ke.Hazard = Math.Max(0.0, d.RatePerWeek) * beatShare * HazardGain * _tension * ke.Novelty * ke.Best.Leverage;
                ev.TotalHazard += ke.Hazard;
                ev.Kinds.Add(ke);
            }
            return ev;
        }

        private ShockKindEvaluation EvaluateKind(ShockDefinition d, ShockContext ctx)
        {
            var ke = new ShockKindEvaluation { Definition = d };
            double cd;
            ke.Refusal = KindRefusal(d, ctx.Now, out cd);
            ke.CooldownHours = cd;
            ke.Novelty = Novelty(d, ctx.Now);
            if (d.Role == ShockRole.World) { EvaluateWorldKind(d, ctx, ke); return ke; }
            var removed = new SortedDictionary<string, int>(StringComparer.Ordinal);
            string lastCause = null;
            foreach (string tag in ctx.Facts.Roster)
            {
                ShockCandidate c;
                string why = Candidate(d, ctx, tag, out c, ref lastCause);
                if (why != null)
                {
                    int n;
                    removed.TryGetValue(why, out n);
                    removed[why] = n + 1;
                    continue;
                }
                ke.Candidates.Add(c);
                if (ke.Best == null || c.Leverage > ke.Best.Leverage) ke.Best = c;
            }
            if (ke.Candidates.Count == 0)
            {
                var parts = new List<string>();
                foreach (KeyValuePair<string, int> kv in removed) parts.Add(kv.Key + "=" + kv.Value.ToString(CultureInfo.InvariantCulture));
                ke.RefusalDetail = string.Join(" ", parts) + (lastCause != null ? " last=" + lastCause : "");
                if (ke.Refusal == null) ke.Refusal = "no_target";
            }
            return ke;
        }

        /// <summary>Null and the candidate when <paramref name="tag"/> may be the target of
        /// <paramref name="d"/>; otherwise the reason it may not.</summary>
        private string Candidate(ShockDefinition d, ShockContext ctx, string tag, out ShockCandidate c, ref string lastCause)
        {
            c = null;
            string ex = ctx.Facts.Exclusion(d, tag) ?? TargetCooldown(d, tag, ctx.Now, ctx.Tuning);
            if (ex != null) return ex;
            string cause = null;
            if (d.Precondition != null && !d.Precondition(ctx, tag, out cause))
            {
                lastCause = tag + ":" + cause;
                return "precondition";
            }
            double fit = ctx.Facts.Fit(d, tag);
            if (fit <= 0) return "no_fit";
            var plan = new ShockPlan();
            if (d.Planner != null && !d.Planner(ctx, tag, plan)) return "no_plan";
            c = new ShockCandidate { Target = tag, Fit = fit, Leverage = Leverage(d, ctx.Reading, fit), Cause = cause, Plan = plan };
            return null;
        }

        /// <summary>Why <paramref name="tag"/> may not be the target of <paramref name="kind"/> now, or
        /// null when it may. Ignores the global gates and the kind's own cooldown.</summary>
        public string TargetRefusal(ShockKind kind, string tag, IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            ShockDefinition d = ShockDefinitions.Get(kind);
            if (d == null) return "undefined";
            ShockContext ctx = Context(states ?? new List<FactionState>(), world, t);
            ShockCandidate c;
            string last = null;
            string why = Candidate(d, ctx, tag, out c, ref last);
            return why == "precondition" ? "precondition(" + last + ")" : why;
        }

        // ---- the roll ----

        /// <summary>
        /// On a beat with every gate open: scores each kind, rolls once against the total hazard, and
        /// on a hit picks the kind by a roll over the kinds' hazards and the target by a roll over its
        /// candidates' leverage. Every roll hashes the seed and the beat index.
        /// </summary>
        private void MaybeFire(IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            DateTime now = world.UtcNow;
            double gh;
            string gate = GateRefusal(now, t, out gh);
            if (gate != null)
            {
                if (Trace != null) Trace("SHOCK_GATE refused=" + gate + " hours_left=" + gh.ToString("0.0", CultureInfo.InvariantCulture)
                                         + " tension=" + _tension.ToString("0.000", CultureInfo.InvariantCulture));
                return;
            }
            ShockEvaluation ev = Evaluate(states, world, t);
            if (Trace != null)
                foreach (ShockKindEvaluation ke in ev.Kinds) Trace(ShockReport.HazardTrace(ke));
            long beat = ShockRoll.BeatIndex(now, t);
            double u = ShockRoll.Unit(_seed, beat, "fire");
            if (Trace != null)
                Trace("SHOCK_ROLL beat=" + beat.ToString(CultureInfo.InvariantCulture) + " tension=" + _tension.ToString("0.000", CultureInfo.InvariantCulture)
                      + " hazard=" + ev.TotalHazard.ToString("0.00000", CultureInfo.InvariantCulture) + " roll=" + u.ToString("0.00000", CultureInfo.InvariantCulture));
            if (ev.TotalHazard <= 0 || u >= Math.Min(1.0, ev.TotalHazard)) return;

            ShockKindEvaluation pick = null;
            double v = ShockRoll.Unit(_seed, beat, "kind") * ev.TotalHazard, acc = 0;
            foreach (ShockKindEvaluation ke in ev.Kinds)
            {
                if (ke.Hazard <= 0) continue;
                pick = ke;
                acc += ke.Hazard;
                if (v < acc) break;
            }
            if (pick == null) return;
            double sumLev = 0;
            foreach (ShockCandidate c in pick.Candidates) sumLev += c.Leverage;
            ShockCandidate target = pick.Best;
            if (sumLev > 0)
            {
                double w = ShockRoll.Unit(_seed, beat, "target:" + pick.Definition.Kind) * sumLev;
                acc = 0;
                foreach (ShockCandidate c in pick.Candidates)
                {
                    if (c.Leverage <= 0) continue;
                    target = c;
                    acc += c.Leverage;
                    if (w < acc) break;
                }
            }
            Begin(pick.Definition, target, null, null, false, states, world, t);
        }

        /// <summary>True when shocks of <paramref name="cls"/> run dry now: everything in dry mode;
        /// grants until they are armed too; acts until they are armed too.</summary>
        public bool IsDryFor(ShockEffectClass cls)
        {
            if (!IsArmed) return true;
            switch (cls)
            {
                case ShockEffectClass.Modifiers: return false;
                case ShockEffectClass.Grants: return !_grantsArmed;
                case ShockEffectClass.Acts: return !_actsArmed;
                default: return true;
            }
        }

        /// <summary>
        /// Starts a chosen shock brewing: issues its id, rolls its magnitude, lead and plateau, lays out
        /// its phase times and its modifiers' peaks, spends one shock's worth of tension, and takes its
        /// slot. A forced shock has no lead and its onset is processed at once.
        /// </summary>
        private ShockActiveDoc Begin(ShockDefinition d, ShockCandidate c, double? magnitude, double? hours, bool forced,
                                     IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            DateTime now = world.UtcNow;
            long id = ++_seq;
            double mag = magnitude.HasValue ? Clamp01(magnitude.Value) : ShockRoll.Unit(_seed, id, "magnitude");
            double lead = forced ? 0.0 : ShockRoll.Between(d.LeadMinHours, d.LeadMaxHours, ShockRoll.Unit(_seed, id, "lead"));
            double plateau = ShockRoll.Between(d.Envelope.PlateauMinHours, d.Envelope.PlateauMaxHours, ShockRoll.Unit(_seed, id, "plateau"));

            var subjects = new List<string>();
            if (c.Target != null) subjects.Add(c.Target);
            foreach (string o in c.Plan.Others) if (!subjects.Contains(o)) subjects.Add(o);
            var a = new ShockActiveDoc
            {
                Id = id,
                Kind = d.Kind,
                Subjects = subjects.Count > 0 ? subjects.ToArray() : null,
                Scope = ShockScopeDoc.From(c.Plan.Scope ?? (c.Target != null ? ShockScope.Faction(c.Target) : ShockScope.World)),
                Phase = ShockPhase.Brewing,
                BrewUtc = now,
                OnsetUtc = now.AddHours(Math.Max(0.0, lead)),
                Magnitude = Math.Round(mag, 4),
                Cause = forced ? "forced" + (string.IsNullOrEmpty(c.Cause) ? "" : "," + c.Cause) : c.Cause,
                Leverage = Math.Round(c.Leverage, 4),
                Dry = IsDryFor(d.EffectClass),
                Projection = new ShockProjectionDoc { Modifiers = Peaks(d, c.Plan, mag, t) },
            };
            LayOutPhases(a, d, plateau, hours);
            _tension = Math.Max(0.0, _tension - TensionPerShock);
            _active.Add(a);
            _revision++;
            if (a.OnsetUtc > now)
            {
                _lastLines.Add(ShockReport.BrewingLine(a, now));
                if (!a.Dry) Notice(a, ShockPhase.Brewing, null, now);
            }
            else Onset(a, d, states, world, t);
            return a;
        }

        /// <summary>Each planned modifier's peak: the spec's factor at <paramref name="mag"/>, its distance
        /// from identity scaled by <see cref="FactionTuning.ShockMagnitudeScale"/> and the plan's sign,
        /// clamped to the channel's band. Null when the kind lays none.</summary>
        private static List<ShockProjectedModifierDoc> Peaks(ShockDefinition d, ShockPlan plan, double mag, FactionTuning t)
        {
            if (plan == null || plan.Modifiers.Count == 0 || d.Modifiers == null) return null;
            var list = new List<ShockProjectedModifierDoc>();
            foreach (ShockPlannedModifier pm in plan.Modifiers)
            {
                if (pm.Spec < 0 || pm.Spec >= d.Modifiers.Length) continue;
                ShockModifierSpec spec = d.Modifiers[pm.Spec];
                double id = ShockChannels.Identity(spec.Channel);
                double raw = spec.PeakMin + (spec.PeakMax - spec.PeakMin) * mag;
                double peak = id + (raw - id) * Math.Max(0.0, t.ShockMagnitudeScale) * pm.Sign;
                peak = ShockChannels.Clamp(spec.Channel, peak);
                list.Add(new ShockProjectedModifierDoc { Channel = spec.Channel, Scope = ShockScopeDoc.From(pm.Scope), Peak = Math.Round(peak, 4) });
            }
            return list.Count == 0 ? null : list;
        }

        /// <summary>Sets the ramp, plateau and decay times from the onset. A forced duration
        /// <paramref name="hours"/> replaces the plateau, compressing ramp and decay when it is shorter
        /// than both; the kind's hard maximum shortens the plateau.</summary>
        private static void LayOutPhases(ShockActiveDoc a, ShockDefinition d, double plateau, double? hours)
        {
            double ramp = Math.Max(0.0, d.Envelope.RampHours), decay = Math.Max(0.0, d.Envelope.DecayHours);
            plateau = Math.Max(0.0, plateau);
            if (hours.HasValue && hours.Value > 0)
            {
                double h = hours.Value;
                if (h >= ramp + decay) plateau = h - ramp - decay;
                else
                {
                    double k = ramp + decay > 0 ? h / (ramp + decay) : 0;
                    ramp *= k;
                    decay *= k;
                    plateau = ramp + decay > 0 ? 0 : h;
                }
            }
            if (d.Envelope.MaxHours > 0 && ramp + plateau + decay > d.Envelope.MaxHours)
                plateau = Math.Max(0.0, d.Envelope.MaxHours - ramp - decay);
            a.PlateauUtc = a.OnsetUtc.AddHours(ramp);
            a.DecayUtc = a.PlateauUtc.AddHours(plateau);
            a.EndUtc = a.DecayUtc.AddHours(decay);
        }

        // ---- force ----

        /// <summary>
        /// <c>factions shocks force</c>: starts one shock of <paramref name="kind"/> now, with no lead, at
        /// <paramref name="tag"/> (or the kind's likeliest target), through the same exclusions, faction
        /// cooldowns and channel clamps as a rolled one; in dry mode it is a dry shock. Skips the global
        /// gates, the kind's cooldown and the precondition (a failed precondition is named in the cause).
        /// Spends tension and takes a slot as any shock does. Clears and fills <see cref="LastLines"/>.
        /// Returns null on success, otherwise the refusal.
        /// </summary>
        public string Force(ShockKind kind, string tag, double? magnitude, double? hours,
                            IList<FactionState> states, WorldModel world, FactionTuning t, out ShockActiveDoc started)
        {
            started = null;
            _lastLines.Clear();
            _lastNotices.Clear();
            _lastActs.Clear();
            if (world == null || t == null) return "no world";
            ShockDefinition d = ShockDefinitions.Get(kind);
            if (d == null) return "kind " + kind + " has no definition";
            if (_active.Count >= ActiveHardCap) return "the active list is full (" + ActiveHardCap.ToString(CultureInfo.InvariantCulture) + ")";
            if (states == null) states = new List<FactionState>();
            if (_startedUtc == DateTime.MinValue) { _startedUtc = world.UtcNow; _revision++; }
            ShockContext ctx = Context(states, world, t);
            ShockCandidate c = null;
            if (d.Role == ShockRole.World)
            {
                if (!string.IsNullOrEmpty(tag)) return "kind " + kind + " is world-wide and takes no target";
                string why = WorldCandidate(d, ctx, false, out c);
                if (c == null) return "no eligible plan: " + why;
            }
            else if (string.IsNullOrEmpty(tag))
            {
                ShockKindEvaluation ke = EvaluateKind(d, ctx);
                c = ke.Best;
                if (c == null) return "no eligible target: " + ke.RefusalDetail;
            }
            else
            {
                string resolved = null;
                foreach (string r in ctx.Facts.Roster)
                    if (string.Equals(r, tag, StringComparison.OrdinalIgnoreCase)) { resolved = r; break; }
                if (resolved == null) return "no faction '" + tag + "' in the roster";
                string ex = ctx.Facts.Exclusion(d, resolved) ?? TargetCooldown(d, resolved, ctx.Now, t);
                if (ex != null) return resolved + " is excluded: " + ex;
                string cause = null;
                bool pre = d.Precondition == null || d.Precondition(ctx, resolved, out cause);
                var plan = new ShockPlan();
                if (d.Planner != null && !d.Planner(ctx, resolved, plan)) return "no plan for " + resolved + ": " + cause;
                double fit = ctx.Facts.Fit(d, resolved);
                c = new ShockCandidate
                {
                    Target = resolved,
                    Fit = fit,
                    Leverage = Leverage(d, ctx.Reading, fit),
                    Cause = pre ? cause : "precondition_failed," + cause,
                    Plan = plan,
                };
            }
            started = Begin(d, c, magnitude, hours, true, states, world, t);
            RebuildModifiers(world.UtcNow);
            RefreshZones(world, false);
            return null;
        }

        private static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    }
}
