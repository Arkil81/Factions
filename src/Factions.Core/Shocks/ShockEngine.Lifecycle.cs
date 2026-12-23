using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Factions.Core
{
    public sealed partial class ShockEngine
    {
        private long _stepCount;
        private long _stepTicksTotal;
        private long _stepTicksMax;
        private int _stepFailures;

        /// <summary>Steps taken since this engine was created.</summary>
        public long StepCount { get { return _stepCount; } }
        /// <summary>Mean wall time of a step since this engine was created, milliseconds.</summary>
        public double StepMeanMs { get { return _stepCount == 0 ? 0 : _stepTicksTotal * 1000.0 / Stopwatch.Frequency / _stepCount; } }
        /// <summary>The longest step since this engine was created, milliseconds.</summary>
        public double StepMaxMs { get { return _stepTicksMax * 1000.0 / Stopwatch.Frequency; } }
        /// <summary>Steps that threw since this engine was created, as the caller reported them.</summary>
        public int StepFailures { get { return _stepFailures; } }

        /// <summary>Records one step that threw; the caller calls it from its catch.</summary>
        public void RecordStepFailure() { _stepFailures++; }

        // ---- phases ----

        /// <summary>Where <paramref name="a"/> is at <paramref name="now"/>, from its phase times.</summary>
        public static ShockPhase PhaseAt(ShockActiveDoc a, DateTime now)
        {
            if (a == null) return ShockPhase.Ended;
            if (now < a.OnsetUtc) return ShockPhase.Brewing;
            if (now >= a.EndUtc) return ShockPhase.Ended;
            if (now >= a.DecayUtc) return ShockPhase.Decay;
            if (now < a.PlateauUtc) return ShockPhase.Ramp;
            return ShockPhase.Plateau;
        }

        /// <summary>
        /// The envelope at <paramref name="now"/>, 0..1: 0 brewing, rising linearly through the ramp, 1 on
        /// the plateau, falling linearly through the decay, 0 once ended. A decay moved early by a breaker
        /// starts from the value the shock had when it tripped.
        /// </summary>
        public static double EnvelopeAt(ShockActiveDoc a, DateTime now)
        {
            switch (PhaseAt(a, now))
            {
                case ShockPhase.Ramp:
                {
                    double span = (a.PlateauUtc - a.OnsetUtc).TotalHours;
                    return span <= 0 ? 1.0 : Clamp01((now - a.OnsetUtc).TotalHours / span);
                }
                case ShockPhase.Plateau:
                    return 1.0;
                case ShockPhase.Decay:
                {
                    double span = (a.EndUtc - a.DecayUtc).TotalHours;
                    return span <= 0 ? 0.0 : Clamp01((a.EndUtc - now).TotalHours / span);
                }
                default:
                    return 0.0;
            }
        }

        /// <summary>
        /// The modifier values <paramref name="a"/> lays at <paramref name="now"/>: each projected peak's
        /// distance from identity times the envelope. What <see cref="WorldModifiers.Rebuild"/> takes for
        /// every live (not dry) shock.
        /// </summary>
        public static IEnumerable<ShockModifierValue> ModifierValuesAt(ShockActiveDoc a, DateTime now)
        {
            if (a == null || a.Projection == null || a.Projection.Modifiers == null) yield break;
            double e = EnvelopeAt(a, now);
            if (e <= 0) yield break;
            bool settled = HasAct(a, SettleAct);
            foreach (ShockProjectedModifierDoc m in a.Projection.Modifiers)
            {
                if (m == null || m.Scope == null) continue;
                // A settled trait shift is carried by the permanent offset, not by the shock.
                if (settled && m.Channel == ShockChannel.TraitDelta) continue;
                double id = ShockChannels.Identity(m.Channel);
                yield return new ShockModifierValue(m.Channel, m.Scope.ToScope(), id + (m.Peak - id) * e);
            }
        }

        /// <summary>Lays the live shocks' modifier values on <see cref="Modifiers"/>. A dry shock lays
        /// nothing, so in dry mode the table stays empty and every read is identity.</summary>
        private void RebuildModifiers(DateTime now)
        {
            bool live = false;
            foreach (ShockActiveDoc a in _active) if (!a.Dry) { live = true; break; }
            if (live || _modifiers.Count > 0)
            {
                var values = new List<ShockModifierValue>();
                foreach (ShockActiveDoc a in _active)
                    if (!a.Dry) values.AddRange(ModifierValuesAt(a, now));
                _modifiers.Rebuild(values);
            }
            _modifiers.SetArmed(IsArmed);
            _modifiersStale = false;
        }

        // ---- advancing ----

        /// <summary>
        /// Moves every running and brewing shock along the clock: processes an onset that has come,
        /// checks the breakers on a running modifier shock, and ends one whose time is up. Builds the
        /// roster facts only when an onset needs them.
        /// </summary>
        private void AdvanceActive(IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            DateTime now = world.UtcNow;
            ShockFacts facts = null;
            for (int i = 0; i < _active.Count; i++)
            {
                ShockActiveDoc a = _active[i];
                ShockDefinition d = ShockDefinitions.Get(a.Kind);
                if (a.Phase == ShockPhase.Brewing && now >= a.OnsetUtc && d != null)
                {
                    if (facts == null) facts = ShockFacts.Build(states, world, t, _index);
                    Onset(a, d, facts, now, t);
                }
                if (d != null && a.Phase != ShockPhase.Brewing && a.Phase != ShockPhase.Ended)
                    CheckBreakers(a, d, states, world, t, now);
                if (d != null && a.Phase != ShockPhase.Brewing && a.Phase != ShockPhase.Ended && GrantOwed(a, d))
                {
                    if (facts == null) facts = ShockFacts.Build(states, world, t, _index);
                    CatchUpGrant(a, d, facts, now);
                }
                if (d != null && a.Phase != ShockPhase.Brewing && a.Phase != ShockPhase.Ended && ActOwed(a, d))
                {
                    if (facts == null) facts = ShockFacts.Build(states, world, t, _index);
                    CatchUpActs(a, d, facts, now);
                }
                if (d != null && a.Phase != ShockPhase.Brewing && a.Phase != ShockPhase.Ended)
                    CheckResolution(a, d, world, now);
                if (a.Phase != ShockPhase.Brewing && SettleOwed(a, now)) Settle(a, states);
                ShockPhase p = PhaseAt(a, now);
                if (p != a.Phase && a.Phase != ShockPhase.Brewing) { a.Phase = p; _revision++; }
            }
            for (int i = 0; i < _active.Count; )
            {
                ShockActiveDoc a = _active[i];
                if (a.Phase == ShockPhase.Ended || (a.Phase != ShockPhase.Brewing && now >= a.EndUtc))
                {
                    _active.RemoveAt(i);
                    End(a, a.EndReason ?? (a.Projection != null && a.Projection.Breaker != null ? "breaker"
                         : a.Projection != null && a.Projection.Resolved != null ? "resolved" : "expired"), now, t);
                }
                else i++;
            }
        }

        private void Onset(ShockActiveDoc a, ShockDefinition d, IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            Onset(a, d, ShockFacts.Build(states, world, t, _index), world.UtcNow, t);
            if (a.Phase == ShockPhase.Ended)
            {
                _active.Remove(a);
                End(a, "breaker", world.UtcNow, t);
            }
        }

        /// <summary>
        /// A shock's onset: the target is checked against the exclusions again (state may have moved while
        /// it brewed; an excluded target ends it at once with its breaker named), the first-order
        /// projection is read off state now, and the onset is recorded.
        /// </summary>
        private void Onset(ShockActiveDoc a, ShockDefinition d, ShockFacts facts, DateTime now, FactionTuning t)
        {
            string target = a.Subjects != null && a.Subjects.Length > 0 ? a.Subjects[0] : null;
            if (a.Projection == null) a.Projection = new ShockProjectionDoc();
            string ex = target != null ? facts.Exclusion(d, target) : null;
            if (ex == null) { Project(a, d, facts, t); ProjectActs(a, d, facts); }
            if (ex == null && d.GrantsHulls && a.Projection.Hulls <= 0) ex = "at_median";
            string grantLine = null;
            if (ex == null && d.EffectClass == ShockEffectClass.Grants) ex = GrantOnset(a, d, facts, now, out grantLine);
            List<string> actLines = null;
            if (ex == null && d.EffectClass == ShockEffectClass.Acts) ex = ActOnset(a, d, facts, now, out actLines);
            if (ex != null)
            {
                a.Projection.Breaker = ex;
                a.Projection.BreakerUtc = now;
                a.OnsetUtc = now;
                a.PlateauUtc = now;
                a.DecayUtc = now;
                a.EndUtc = now;
                a.Phase = ShockPhase.Ended;
                _revision++;
                return;
            }
            a.Phase = PhaseAt(a, now);
            if (a.Phase == ShockPhase.Ended || a.Phase == ShockPhase.Brewing) a.Phase = ShockPhase.Plateau;
            _revision++;
            if (a.Dry)
            {
                _lastLines.Add(ShockReport.WouldFireLine(a));
                _lastLines.Add(ShockReport.ProjectedLine(a));
            }
            else
            {
                _lastLines.Add(ShockReport.BeganLine(a));
                MarkStandings(a, facts);
                if (grantLine != null) _lastLines.Add(grantLine);
                if (actLines != null) _lastLines.AddRange(actLines);
                Notice(a, ShockPhase.Ramp, null, now);
            }
        }

        /// <summary>The act a standing shock records for each ordered pair it marks:
        /// <c>mark:&lt;from&gt;&gt;&lt;toward&gt;</c>.</summary>
        public const string MarkAct = "mark";

        /// <summary>
        /// What a live standing shock leaves on the record (docs/world-shocks.md, Political): at onset each
        /// <see cref="ShockChannel.StandingBias"/> pair it lays gets its peak written to the conduct ledger
        /// as one act (<see cref="Diplomacy.MarkConduct"/>), which fades as any act does and so outlasts
        /// the bias. Once per pair per shock: the mark is recorded on the shock before it is written, so a
        /// restart or a second onset pass does not repeat it. A dry shock marks nothing, and nothing a
        /// mark wrote is undone by a disarm or a cancel.
        /// </summary>
        private void MarkStandings(ShockActiveDoc a, ShockFacts f)
        {
            if (a.Dry || a.Projection == null || a.Projection.Modifiers == null) return;
            foreach (ShockProjectedModifierDoc m in a.Projection.Modifiers)
            {
                if (m == null || m.Scope == null || m.Channel != ShockChannel.StandingBias
                    || m.Scope.Kind != ShockScopeKind.FactionPair || m.Peak == 0) continue;
                string id = MarkAct + ":" + m.Scope.A + ">" + m.Scope.B;
                if (a.Acts != null && a.Acts.Contains(id)) continue;
                FactionState st = f.State(m.Scope.A);
                if (st == null || Diplomacy.IsImplacable(st)) continue;
                RecordAct(a, id);
                Diplomacy.MarkConduct(st, m.Scope.B, m.Peak);
                _lastLines.Add(ShockReport.MarkLine(a, m.Scope.A, m.Scope.B, m.Peak, st.EarnedLedgerTo(m.Scope.B)));
            }
        }

        /// <summary>
        /// The first-order projection, read off state at onset: for an ore factor, the nodes it reaches
        /// and the ore units per hour it adds or removes there; for a standing bias, the ordered pairs
        /// whose standing would cross the hostile line; for a fleet grant, the hulls it would place, the
        /// node they land at and where the recipient would then rank; for a cash grant, the credits it
        /// would pay and where the recipient would then rank by treasury; for a demand or bank-reserve
        /// factor, <see cref="ProjectEconomic"/>; for a mine-rate, farm-yield or transit-hazard factor,
        /// <see cref="ProjectNatural"/>.
        /// </summary>
        private void Project(ShockActiveDoc a, ShockDefinition d, ShockFacts f, FactionTuning t)
        {
            ShockProjectionDoc p = a.Projection;
            p.Nodes = 0;
            p.OrePerHour = 0;
            p.Crossings = 0;
            p.ReferenceShift = 0;
            p.TargetShift = 0;
            p.Trait = null;
            p.TraitDelta = 0;
            p.HoldLossPerDay = 0;
            ResetNatural(p);
            if (p.Modifiers != null)
            {
                double line = t.HostileRelationThreshold;
                var counted = new HashSet<string>(StringComparer.Ordinal);
                foreach (ShockProjectedModifierDoc m in p.Modifiers)
                {
                    if (m == null || m.Scope == null) continue;
                    if (m.Channel == ShockChannel.OreYield)
                        ProjectOre(m, f, p, counted);
                    else if (m.Channel == ShockChannel.StandingBias && m.Scope.Kind == ShockScopeKind.FactionPair)
                    {
                        double cur = f.Standing(m.Scope.A, m.Scope.B);
                        if ((cur >= line) != (cur + m.Peak >= line)) p.Crossings++;
                    }
                    else if (m.Channel == ShockChannel.DemandFactor || m.Channel == ShockChannel.BankReserve)
                        ProjectEconomic(m, f, p, counted);
                    else if (m.Channel == ShockChannel.TraitDelta || m.Channel == ShockChannel.HoldDecay)
                        ProjectPolitical(m, f, p, counted);
                    else if (IsNaturalChannel(m.Channel))
                        ProjectNatural(m, f, p, counted);
                }
                p.OrePerHour = Math.Round(p.OrePerHour, 1);
                RoundNatural(p);
            }
            if (d.GrantsHulls)
            {
                string target = a.Subjects[0];
                int have;
                double median;
                int room = f.FleetGrantCeiling(target, out have, out median);
                int hulls = room <= 0 ? 0 : Math.Min(room, Math.Max(1, (int)Math.Round(room * (0.5 + 0.5 * a.Magnitude))));
                p.Hulls = hulls;
                p.Rank = hulls > 0 ? f.HullRank(target, have + hulls) : 0;
                SpatialNode n = f.HullNode(target);
                p.Node = n != null ? n.Id : null;
            }
            else if (d.EffectClass == ShockEffectClass.Grants) ProjectCash(a, f);
        }

        private static void ProjectOre(ShockProjectedModifierDoc m, ShockFacts f, ShockProjectionDoc p, HashSet<string> counted)
        {
            if (f.World == null || f.World.Graph == null) return;
            double delta = m.Peak - 1.0;
            if (m.Scope.Kind == ShockScopeKind.Node)
            {
                SpatialNode n;
                if (m.Scope.A == null || !f.World.Graph.Nodes.TryGetValue(m.Scope.A, out n) || n == null) return;
                if (counted.Add(n.Id)) p.Nodes++;
                p.OrePerHour += f.OrePerHour(n) * delta;
                return;
            }
            if (m.Scope.Kind != ShockScopeKind.Faction) return;
            var ids = new List<string>(f.World.Graph.Nodes.Keys);
            ids.Sort(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                SpatialNode n = f.World.Graph.Nodes[id];
                if (n == null || !string.Equals(n.OwnerFactionTag, m.Scope.A, StringComparison.Ordinal)) continue;
                if (!ShockFacts.IsOreGround(n, f.Tuning)) continue;
                if (counted.Add(n.Id)) p.Nodes++;
                p.OrePerHour += f.OrePerHour(n) * delta;
            }
        }

        // ---- breakers ----

        /// <summary>
        /// The circuit breakers (docs/world-shocks.md, Guarantees) on a running modifier shock not yet in
        /// its decay: turbulence over its line cuts any; a harmful shock is also cut when its target
        /// reaches the insolvency floor or goes dormant. A cut moves the decay to now, from the envelope's
        /// present value. A dry shock records the trip for its end line; a live one logs it.
        /// </summary>
        private void CheckBreakers(ShockActiveDoc a, ShockDefinition d, IList<FactionState> states, WorldModel world, FactionTuning t, DateTime now)
        {
            if (d.EffectClass != ShockEffectClass.Modifiers || a.Projection == null || a.Projection.Breaker != null || a.EndReason != null) return;
            if (PhaseAt(a, now) != ShockPhase.Ramp && PhaseAt(a, now) != ShockPhase.Plateau) return;
            string trip = null;
            StagnationReading r = Latest;
            if (r != null && r.T > t.ShockTurbulenceLine) trip = "turbulence";
            else if (d.Axis == ShockAxis.Harm && a.Subjects != null && a.Subjects.Length > 0)
            {
                string target = a.Subjects[0];
                FactionState st = null;
                if (states != null)
                    foreach (FactionState s in states) if (s != null && s.Tag == target) { st = s; break; }
                long margin = Math.Max(ShockFacts.NearFloorMinMargin, Math.Abs(t.InsolvencyFloor));
                if (st == null || FactionLifecycle.IsDormant(st, now)) trip = "dormant";
                else if (world.GetTreasury(target) <= t.InsolvencyFloor + margin) trip = "floor";
            }
            if (trip == null) return;
            double e = EnvelopeAt(a, now);
            double decay = (a.EndUtc - a.DecayUtc).TotalHours;
            a.EndUtc = now.AddHours(Math.Max(0.0, decay) * e);
            a.DecayUtc = a.EndUtc.AddHours(-Math.Max(0.0, decay));
            if (a.PlateauUtc > a.DecayUtc) a.PlateauUtc = a.DecayUtc;
            if (a.OnsetUtc > a.PlateauUtc) a.PlateauUtc = a.OnsetUtc;
            a.Projection.Breaker = trip;
            a.Projection.BreakerUtc = now;
            _revision++;
            if (!a.Dry) _lastLines.Add(ShockReport.BreakerLine(a));
        }

        // ---- ending ----

        /// <summary>Moves a shock to history with <paramref name="reason"/> and records its end.</summary>
        private void End(ShockActiveDoc a, string reason, DateTime now, FactionTuning t)
        {
            a.Phase = ShockPhase.Ended;
            var h = new ShockHistoryDoc
            {
                Id = a.Id,
                Kind = a.Kind,
                Subjects = a.Subjects,
                Scope = a.Scope,
                StartUtc = a.OnsetUtc,
                EndUtc = a.EndUtc < now ? a.EndUtc : now,
                Reason = reason,
                Magnitude = a.Magnitude,
                Cause = a.Cause,
                Dry = a.Dry,
                Projection = a.Projection,
            };
            _history.Add(h);
            TrimHistory(t);
            _revision++;
            if (a.Dry) _lastLines.Add(ShockReport.WouldEndLine(h));
            else
            {
                _lastLines.Add(ShockReport.EndedLine(h));
                Notice(a, ShockPhase.Ended, reason, now);
            }
        }

        private void Notice(ShockActiveDoc a, ShockPhase phase, string reason, DateTime now)
        {
            if (a.Dry) return;
            _lastNotices.Add(new ShockNotice
            {
                ShockId = a.Id,
                Kind = a.Kind,
                Phase = phase,
                Subjects = a.Subjects != null ? (string[])a.Subjects.Clone() : new string[0],
                Reason = reason,
                Scope = a.Scope != null ? a.Scope.ToScope() : ShockScope.World,
                Began = a.OnsetUtc <= now && a.EndUtc > a.OnsetUtc,
                Utc = now,
            });
        }
    }
}
