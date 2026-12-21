using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The stagnation index (docs/world-shocks.md, Indicators): samples the world once per beat, keeps
    /// the rolling window, and reads each indicator's stillness, the stagnation index <c>S</c> and the
    /// turbulence index <c>T</c> from it.
    ///
    /// <para><b>A pure observer.</b> It reads <see cref="FactionState"/> and <see cref="WorldModel"/>
    /// and writes neither; it draws from no random stream, and its only clock is
    /// <see cref="WorldModel.UtcNow"/>.</para>
    ///
    /// <para><b>What survives a restart.</b> The sample rows, the share marks, the decayed decision
    /// tallies and the bank's hold start, through <see cref="ShocksDoc"/>. The beat-to-beat baselines
    /// (owner map, standings, dormant set) are taken again on the first step after a load, so the first
    /// beat after a load records no churn, standing movement or dormancies.</para>
    ///
    /// <para><b>Cost per beat.</b> One pass over nodes, one over the roster, one over each faction's
    /// standings. No influence query.</para>
    /// </summary>
    public sealed class StagnationIndex
    {
        public const int SampleHardCap = 2000;
        public const int MarkHardCap = 64;

        private readonly List<ShockSampleDoc> _samples = new List<ShockSampleDoc>();       // oldest first
        private readonly List<ShockShareMarkDoc> _marks = new List<ShockShareMarkDoc>();   // oldest first
        private readonly Dictionary<string, double[]> _tallies = new Dictionary<string, double[]>(StringComparer.Ordinal);
        private DateTime _talliesUtc = DateTime.MinValue;
        private DateTime _bankHoldSinceUtc = DateTime.MinValue;

        private Dictionary<string, string> _prevOwners;
        private Dictionary<string, double> _prevRelations;
        private HashSet<string> _prevDormant;
        private DateTime _baselineUtc = DateTime.MinValue;

        /// <summary>The last beat's reading; null before the first beat.</summary>
        public StagnationReading Latest { get; private set; }

        /// <summary>The window's rows, oldest first. Read-only view.</summary>
        public IList<ShockSampleDoc> Samples { get { return _samples.AsReadOnly(); } }

        /// <summary>The share marks, oldest first. Read-only view.</summary>
        public IList<ShockShareMarkDoc> ShareMarks { get { return _marks.AsReadOnly(); } }

        /// <summary>Factions with a decision tally.</summary>
        public int TalliedFactions { get { return _tallies.Count; } }

        /// <summary>When the bank's policy last turned to hold; MinValue while it does anything else.</summary>
        public DateTime BankHoldSinceUtc { get { return _bankHoldSinceUtc; } }

        /// <summary>When the last row was taken; MinValue with none.</summary>
        public DateTime LastSampleUtc { get { return _samples.Count == 0 ? DateTime.MinValue : _samples[_samples.Count - 1].Utc; } }

        /// <summary>True once the beat-to-beat baselines exist.</summary>
        public bool HasBaseline { get { return _prevOwners != null; } }

        /// <summary>The decayed decision weight of <paramref name="tag"/> for <paramref name="kind"/>.</summary>
        public double TallyOf(string tag, ActionKind kind)
        {
            double[] w;
            int k = (int)kind;
            return tag != null && _tallies.TryGetValue(tag, out w) && k >= 0 && k < w.Length ? w[k] : 0.0;
        }

        /// <summary>
        /// One faction's decision stillness, 0..1, read off its decayed tallies as the entropy indicator
        /// reads each faction: 1 when it repeats one or two actions or idles, 0 when its mix is varied
        /// and it rarely idles. Null when its decayed weight is under
        /// <see cref="StagnationIndicators.EntropyMinWeight"/>.
        /// </summary>
        public double? DecisionStillness(string tag)
        {
            double[] w;
            if (tag == null || !_tallies.TryGetValue(tag, out w)) return null;
            double total = 0;
            for (int i = 0; i < w.Length; i++) total += w[i];
            if (total < StagnationIndicators.EntropyMinWeight) return null;
            double bits = 0;
            for (int i = 0; i < w.Length; i++)
            {
                if (w[i] <= 0) continue;
                double p = w[i] / total;
                bits -= p * Math.Log(p, 2.0);
            }
            double idle = w[(int)ActionKind.Idle] / total;
            double entStill = 1.0 - Clamp01((bits - StagnationIndicators.EntropyStillBits)
                                            / (StagnationIndicators.EntropyLivelyBits - StagnationIndicators.EntropyStillBits));
            return 1.0 - (1.0 - entStill) * (1.0 - idle);
        }

        // ---- decisions ----

        /// <summary>Decays the tallies to <paramref name="now"/> and adds the decisions in
        /// <paramref name="inputs"/>. Does not clear <paramref name="inputs"/>.</summary>
        public void Observe(ShockInputs inputs, DateTime now, FactionTuning t)
        {
            Decay(now, t);
            if (inputs == null || inputs.IsEmpty) return;
            foreach (KeyValuePair<string, int[]> kv in inputs.Decisions)
            {
                double[] w;
                if (!_tallies.TryGetValue(kv.Key, out w))
                {
                    if (_tallies.Count >= ShockInputs.TagCap) continue;
                    w = new double[ActionKinds.Count];
                    _tallies[kv.Key] = w;
                }
                for (int i = 0; i < kv.Value.Length && i < w.Length; i++) w[i] += kv.Value[i];
            }
        }

        private void Decay(DateTime now, FactionTuning t)
        {
            if (_talliesUtc == DateTime.MinValue || now < _talliesUtc) { _talliesUtc = now; return; }
            double hours = (now - _talliesUtc).TotalHours;
            if (hours <= 0) return;
            _talliesUtc = now;
            if (_tallies.Count == 0) return;
            double tau = Math.Max(1e-6, WindowHours(t) * StagnationIndicators.TallyTauWindowFraction);
            double f = Math.Exp(-hours / tau);
            List<string> empty = null;
            foreach (KeyValuePair<string, double[]> kv in _tallies)
            {
                double total = 0;
                for (int i = 0; i < kv.Value.Length; i++) { kv.Value[i] *= f; total += kv.Value[i]; }
                if (total < 1e-3) (empty ?? (empty = new List<string>())).Add(kv.Key);
            }
            if (empty != null) foreach (string tag in empty) _tallies.Remove(tag);
        }

        // ---- sampling ----

        /// <summary>Takes the beat-to-beat baselines now, without sampling. The next
        /// <see cref="Sample"/> diffs against them.</summary>
        public void TakeBaseline(IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            if (world == null) return;
            int nodes;
            HashSet<string> roster = RosterTags(states);
            _prevOwners = SnapshotOwners(world.Graph, out nodes);
            _prevRelations = SnapshotRelations(states, roster);
            _prevDormant = DormantSet(states, world.UtcNow);
            _baselineUtc = world.UtcNow;
        }

        /// <summary>One beat: diffs the world against the baselines, appends a row, prunes the window and
        /// returns the reading (also <see cref="Latest"/>).</summary>
        public StagnationReading Sample(IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            if (world == null || t == null) return Latest;
            if (states == null) states = new List<FactionState>();
            DateTime now = world.UtcNow;
            Decay(now, t);

            bool diff = _prevOwners != null && _baselineUtc < now;
            HashSet<string> roster = RosterTags(states);
            var row = new ShockSampleDoc { Utc = now, Factions = roster.Count };

            int nodes;
            Dictionary<string, string> owners = SnapshotOwners(world.Graph, out nodes);
            row.Nodes = nodes;
            Dictionary<string, double> relations = SnapshotRelations(states, roster);
            HashSet<string> dormant = DormantSet(states, now);
            if (diff)
            {
                row.Changes = CountTakeovers(_prevOwners, owners);
                int crossings;
                double? moved = StandingMovement(_prevRelations, relations, t.HostileRelationThreshold, out crossings);
                row.Moved = moved.HasValue ? (double?)Math.Round(moved.Value, 6) : null;
                row.Crossings = crossings;
                int newly = 0;
                foreach (string tag in dormant) if (!_prevDormant.Contains(tag)) newly++;
                row.Dormancies = newly;
            }
            _prevOwners = owners;
            _prevRelations = relations;
            _prevDormant = dormant;
            _baselineUtc = now;

            Dictionary<string, double> shares = HoardStrain.Shares(states, world);
            UpdateMarks(now, shares);

            for (int i = _samples.Count - 1; i >= 0; i--) if (_samples[i] == null || _samples[i].Utc >= now) _samples.RemoveAt(i);
            _samples.Add(row);
            Prune(now, t);

            StagnationReading r = Read(now, shares, states, world, t);
            row.S = double.IsNaN(r.S) ? (double?)null : Math.Round(r.S, 4);
            row.T = Math.Round(r.T, 4);
            row.Churn = Round(r.Get(StagnationIndicator.BorderChurn));
            row.Conc = Round(r.Get(StagnationIndicator.Concentration));
            row.Mobility = Round(r.Get(StagnationIndicator.Mobility));
            row.Standing = Round(r.Get(StagnationIndicator.Standing));
            row.Entropy = Round(r.Get(StagnationIndicator.Entropy));
            row.Bank = Round(r.Get(StagnationIndicator.BankDwell));
            row.Price = Round(r.Get(StagnationIndicator.PriceVolatility));
            Latest = r;
            return r;
        }

        private StagnationReading Read(DateTime now, Dictionary<string, double> shares, IList<FactionState> states,
                                       WorldModel world, FactionTuning t)
        {
            var r = new StagnationReading { Utc = now, Samples = _samples.Count };
            double beatHours = BeatHours(t);
            double windowHours = WindowHours(t);
            r.ObservedHours = _samples.Count * beatHours;
            ShockSampleDoc last = _samples[_samples.Count - 1];
            r.Changes = last.Changes;
            r.Crossings = last.Moved.HasValue ? (int?)last.Crossings : null;
            r.Nodes = last.Nodes;

            // Border churn.
            int nChurn = 0, sumChanges = 0;
            long sumNodes = 0;
            int nStanding = 0, sumCross = 0;
            double sumMoved = 0;
            long sumFactions = 0;
            int dormancies = 0;
            foreach (ShockSampleDoc s in _samples)
            {
                dormancies += s.Dormancies;
                if (s.Changes.HasValue) { nChurn++; sumChanges += s.Changes.Value; sumNodes += s.Nodes; }
                if (s.Moved.HasValue) { nStanding++; sumMoved += s.Moved.Value; sumCross += s.Crossings; sumFactions += s.Factions; }
            }
            r.ChangesInWindow = sumChanges;
            r.CrossingsInWindow = sumCross;
            r.DormanciesInWindow = dormancies;
            if (nChurn > 0)
            {
                double meanNodes = Math.Max(1.0, (double)sumNodes / nChurn);
                double days = nChurn * beatHours / 24.0;
                double rate = sumChanges / meanNodes / days;
                r.ChurnPerNodeDay = rate;
                r.Stillness[(int)StagnationIndicator.BorderChurn] = 1.0 - Clamp01(rate / StagnationIndicators.ChurnLivelyPerNodeDay);
                r.ChurnTurbulence = Band(rate, StagnationIndicators.ChurnLivelyPerNodeDay, StagnationIndicators.ChurnTurbulentPerNodeDay);
            }

            // Standing movement and crossings.
            if (nStanding > 0)
            {
                double days = nStanding * beatHours / 24.0;
                double perPairDay = sumMoved / days;
                double meanFactions = Math.Max(1.0, (double)sumFactions / nStanding);
                double crossPerFactionDay = sumCross / days / meanFactions;
                r.StandingPerPairDay = perPairDay;
                r.CrossingsPerFactionDay = crossPerFactionDay;
                double moveStill = 1.0 - Clamp01(perPairDay / StagnationIndicators.StandingLivelyPerPairDay);
                double crossStill = 1.0 - Clamp01(crossPerFactionDay / StagnationIndicators.CrossingsLivelyPerFactionDay);
                r.Stillness[(int)StagnationIndicator.Standing] = Math.Min(moveStill, crossStill);
                r.CrossingTurbulence = Band(crossPerFactionDay, StagnationIndicators.CrossingsLivelyPerFactionDay,
                                            StagnationIndicators.CrossingsTurbulentPerFactionDay);
            }

            r.DormancyTurbulence = Band(dormancies, StagnationIndicators.DormanciesCalmPerWindow,
                                        StagnationIndicators.DormanciesTurbulentPerWindow);

            // Wealth concentration.
            int holders = 0;
            double h = 0;
            foreach (KeyValuePair<string, double> kv in shares)
                if (kv.Value > 0) { holders++; h += kv.Value * kv.Value; }
            r.Holders = holders;
            if (holders >= 2)
            {
                double lo = 1.0 / holders;
                double hi = Math.Max(StagnationIndicators.ConcentrationStillHerfindahl, lo + 0.25 * (1.0 - lo));
                r.Herfindahl = h;
                r.Stillness[(int)StagnationIndicator.Concentration] = Clamp01((h - lo) / (hi - lo));
            }

            // Wealth mobility, against the oldest share mark inside the window.
            ShockShareMarkDoc mark = null;
            foreach (ShockShareMarkDoc m in _marks)
                if ((now - m.Utc).TotalHours <= windowHours + 1e-9) { mark = m; break; }
            if (mark != null)
            {
                double span = (now - mark.Utc).TotalHours;
                r.MobilitySpanHours = span;
                if (span >= StagnationIndicators.MobilityMinSpanHours)
                {
                    double l1 = ShareDistance(shares, mark.Shares);
                    double scaled = l1 * Math.Max(1.0, windowHours / span);
                    r.MobilityL1 = scaled;
                    r.Stillness[(int)StagnationIndicator.Mobility] = 1.0 - Clamp01(scaled / StagnationIndicators.MobilityLivelyL1);
                }
            }

            // Decision entropy.
            ReadEntropy(r, states, now);

            // Bank dwell.
            string mode = world.LastPolicyMode;
            r.BankMode = string.IsNullOrEmpty(mode) ? null : mode;
            if (!string.IsNullOrEmpty(mode))
            {
                if (string.Equals(mode, "hold", StringComparison.Ordinal))
                {
                    if (_bankHoldSinceUtc == DateTime.MinValue || _bankHoldSinceUtc > now) _bankHoldSinceUtc = now;
                    r.BankDwellHours = (now - _bankHoldSinceUtc).TotalHours;
                }
                else
                {
                    _bankHoldSinceUtc = DateTime.MinValue;
                    r.BankDwellHours = 0.0;
                }
                r.Stillness[(int)StagnationIndicator.BankDwell] = Clamp01(r.BankDwellHours.Value / StagnationIndicators.BankStillHours);
            }

            int used;
            r.S = Combine(r.Stillness, out used);
            r.Available = used;
            r.T = Turbulence(r.ChurnTurbulence, r.CrossingTurbulence, r.DormancyTurbulence);
            return r;
        }

        private void ReadEntropy(StagnationReading r, IList<FactionState> states, DateTime now)
        {
            var roster = new HashSet<string>(StringComparer.Ordinal);
            double sumStill = 0, sumBits = 0, sumIdle = 0;
            int counted = 0;
            foreach (FactionState st in states)
            {
                if (st == null || string.IsNullOrEmpty(st.Tag)) continue;
                roster.Add(st.Tag);
                if (FactionLifecycle.IsDormant(st, now)) continue;
                double[] w;
                if (!_tallies.TryGetValue(st.Tag, out w)) continue;
                double total = 0;
                for (int i = 0; i < w.Length; i++) total += w[i];
                if (total < StagnationIndicators.EntropyMinWeight) continue;
                double bits = 0;
                for (int i = 0; i < w.Length; i++)
                {
                    if (w[i] <= 0) continue;
                    double p = w[i] / total;
                    bits -= p * Math.Log(p, 2.0);
                }
                double idle = w[(int)ActionKind.Idle] / total;
                double entStill = 1.0 - Clamp01((bits - StagnationIndicators.EntropyStillBits)
                                                / (StagnationIndicators.EntropyLivelyBits - StagnationIndicators.EntropyStillBits));
                sumStill += 1.0 - (1.0 - entStill) * (1.0 - idle);
                sumBits += bits;
                sumIdle += idle;
                counted++;
            }
            List<string> gone = null;
            foreach (string tag in _tallies.Keys) if (!roster.Contains(tag)) (gone ?? (gone = new List<string>())).Add(tag);
            if (gone != null) foreach (string tag in gone) _tallies.Remove(tag);

            r.EntropyFactions = counted;
            if (counted == 0) return;
            r.EntropyBits = sumBits / counted;
            r.IdleShare = sumIdle / counted;
            r.Stillness[(int)StagnationIndicator.Entropy] = sumStill / counted;
        }

        // ---- the indices ----

        /// <summary>
        /// The stagnation index: the weighted mean of the available stillness values
        /// (<see cref="StagnationIndicators.Weight"/>), with the weights of missing indicators left out
        /// and the rest renormalised. NaN when none is available.
        /// </summary>
        public static double Combine(double?[] stillness, out int used)
        {
            used = 0;
            if (stillness == null) return double.NaN;
            double sum = 0, weights = 0;
            for (int i = 0; i < stillness.Length && i < StagnationIndicators.Count; i++)
            {
                if (!stillness[i].HasValue || double.IsNaN(stillness[i].Value)) continue;
                double w = StagnationIndicators.Weight((StagnationIndicator)i);
                if (w <= 0) continue;
                sum += w * Clamp01(stillness[i].Value);
                weights += w;
                used++;
            }
            return weights > 0 ? sum / weights : double.NaN;
        }

        /// <summary>The turbulence index from its components, each 0..1: one minus the product of their
        /// complements, so any one component near 1 drives it near 1.</summary>
        public static double Turbulence(params double[] components)
        {
            double calm = 1.0;
            if (components != null)
                foreach (double c in components) calm *= 1.0 - Clamp01(c);
            return 1.0 - calm;
        }

        // ---- window upkeep ----

        private void UpdateMarks(DateTime now, Dictionary<string, double> shares)
        {
            for (int i = _marks.Count - 1; i >= 0; i--) if (_marks[i].Utc > now) _marks.RemoveAt(i);
            if (_marks.Count > 0 && (now - _marks[_marks.Count - 1].Utc).TotalHours < StagnationIndicators.ShareMarkHours - 1e-9) return;
            var copy = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, double> kv in shares)
            {
                double v = Math.Round(kv.Value, 4);
                if (v > 0) copy[kv.Key] = v;
            }
            _marks.Add(new ShockShareMarkDoc { Utc = now, Shares = copy });
        }

        private void Prune(DateTime now, FactionTuning t)
        {
            double windowHours = WindowHours(t);
            DateTime cutoff = now.AddHours(-windowHours);
            int cap = SampleCap(t);
            while (_samples.Count > 0 && (_samples[0].Utc <= cutoff || _samples.Count > cap)) _samples.RemoveAt(0);
            DateTime markCutoff = now.AddHours(-(windowHours + StagnationIndicators.ShareMarkHours));
            while (_marks.Count > 0 && (_marks[0].Utc < markCutoff || _marks.Count > MarkHardCap)) _marks.RemoveAt(0);
        }

        /// <summary>The most rows the window holds: one per beat.</summary>
        public static int SampleCap(FactionTuning t)
        {
            double rows = Math.Ceiling(WindowHours(t) / BeatHours(t) - 1e-9);
            return (int)Math.Max(2, Math.Min(SampleHardCap, rows));
        }

        public static double WindowHours(FactionTuning t)
        {
            return t != null && t.ShockWindowHours > 0 ? t.ShockWindowHours : 72.0;
        }

        public static double BeatHours(FactionTuning t)
        {
            return Math.Max(1.0, t != null ? t.ShockBeatMinutes : 30.0) / 60.0;
        }

        // ---- snapshots ----

        private static HashSet<string> RosterTags(IList<FactionState> states)
        {
            var tags = new HashSet<string>(StringComparer.Ordinal);
            if (states == null) return tags;
            foreach (FactionState st in states)
                if (st != null && !string.IsNullOrEmpty(st.Tag) && st.Tag != NeutralFaction.Tag) tags.Add(st.Tag);
            return tags;
        }

        private static Dictionary<string, string> SnapshotOwners(SpatialGraph graph, out int owned)
        {
            owned = 0;
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (graph == null) return map;
            foreach (KeyValuePair<string, SpatialNode> kv in graph.Nodes)
            {
                if (kv.Value == null || kv.Value.OwnerFactionTag == null) continue;
                map[kv.Key] = kv.Value.OwnerFactionTag;
                owned++;
            }
            return map;
        }

        /// <summary>Nodes that passed from one faction to another between two snapshots. Claiming empty or
        /// derelict ground, founding a node and abandoning one are not takeovers and do not count.</summary>
        private static int CountTakeovers(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            int changes = 0;
            foreach (KeyValuePair<string, string> kv in after)
            {
                string prev;
                if (kv.Value == NeutralFaction.Tag || !before.TryGetValue(kv.Key, out prev) || prev == NeutralFaction.Tag) continue;
                if (!string.Equals(prev, kv.Value, StringComparison.Ordinal)) changes++;
            }
            return changes;
        }

        private static Dictionary<string, double> SnapshotRelations(IList<FactionState> states, HashSet<string> roster)
        {
            var map = new Dictionary<string, double>(StringComparer.Ordinal);
            if (states == null) return map;
            foreach (FactionState st in states)
            {
                if (st == null || !roster.Contains(st.Tag)) continue;
                foreach (KeyValuePair<string, double> kv in st.Relations)
                    if (kv.Key != st.Tag && roster.Contains(kv.Key)) map[st.Tag + "|" + kv.Key] = kv.Value;
            }
            return map;
        }

        private static double? StandingMovement(Dictionary<string, double> before, Dictionary<string, double> after,
                                                double hostileLine, out int crossings)
        {
            crossings = 0;
            int pairs = 0;
            double sum = 0;
            foreach (KeyValuePair<string, double> kv in after)
            {
                double prev;
                if (!before.TryGetValue(kv.Key, out prev)) continue;
                pairs++;
                sum += Math.Abs(kv.Value - prev);
                if ((prev < hostileLine) != (kv.Value < hostileLine)) crossings++;
            }
            return pairs == 0 ? (double?)null : sum / pairs;
        }

        private static HashSet<string> DormantSet(IList<FactionState> states, DateTime now)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (states == null) return set;
            foreach (FactionState st in states)
                if (st != null && !string.IsNullOrEmpty(st.Tag) && st.Tag != NeutralFaction.Tag && FactionLifecycle.IsDormant(st, now))
                    set.Add(st.Tag);
            return set;
        }

        private static double ShareDistance(Dictionary<string, double> now, Dictionary<string, double> then)
        {
            double l1 = 0;
            if (now != null)
                foreach (KeyValuePair<string, double> kv in now)
                {
                    double was = 0;
                    if (then != null) then.TryGetValue(kv.Key, out was);
                    l1 += Math.Abs(kv.Value - was);
                }
            if (then != null)
                foreach (KeyValuePair<string, double> kv in then)
                    if (now == null || !now.ContainsKey(kv.Key)) l1 += Math.Abs(kv.Value);
            return l1;
        }

        private static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

        /// <summary>0 at or below <paramref name="lo"/>, 1 at or above <paramref name="hi"/>, linear between.</summary>
        private static double Band(double v, double lo, double hi)
        {
            if (hi <= lo) return v > lo ? 1.0 : 0.0;
            return Clamp01((v - lo) / (hi - lo));
        }

        private static double? Round(double? v) { return v.HasValue ? (double?)Math.Round(v.Value, 4) : null; }

        // ---- persistence ----

        /// <summary>Restores the window from <paramref name="doc"/>; a null doc empties it. Rows, marks
        /// and tallies that cannot be read are dropped. The baselines are not persisted and are re-taken
        /// on the next step.</summary>
        public void Load(ShocksDoc doc, FactionTuning t)
        {
            _samples.Clear();
            _marks.Clear();
            _tallies.Clear();
            _talliesUtc = DateTime.MinValue;
            _bankHoldSinceUtc = DateTime.MinValue;
            _prevOwners = null;
            _prevRelations = null;
            _prevDormant = null;
            _baselineUtc = DateTime.MinValue;
            Latest = null;
            if (doc == null) return;

            if (doc.Samples != null)
                foreach (ShockSampleDoc s in doc.Samples)
                    if (s != null && s.Utc != DateTime.MinValue) _samples.Add(s);
            _samples.Sort((a, b) => a.Utc.CompareTo(b.Utc));
            int cap = SampleCap(t);
            while (_samples.Count > cap) _samples.RemoveAt(0);

            if (doc.ShareMarks != null)
                foreach (ShockShareMarkDoc m in doc.ShareMarks)
                    if (m != null && m.Utc != DateTime.MinValue)
                        _marks.Add(new ShockShareMarkDoc { Utc = m.Utc, Shares = m.Shares ?? new Dictionary<string, double>(StringComparer.Ordinal) });
            _marks.Sort((a, b) => a.Utc.CompareTo(b.Utc));
            while (_marks.Count > MarkHardCap) _marks.RemoveAt(0);

            if (doc.Tallies != null)
                foreach (KeyValuePair<string, Dictionary<string, double>> kv in doc.Tallies)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value == null || _tallies.Count >= ShockInputs.TagCap) continue;
                    var w = new double[ActionKinds.Count];
                    bool any = false;
                    foreach (KeyValuePair<string, double> e in kv.Value)
                    {
                        ActionKind kind;
                        if (!Enum.TryParse(e.Key, false, out kind) || !Enum.IsDefined(typeof(ActionKind), kind)) continue;
                        if (double.IsNaN(e.Value) || double.IsInfinity(e.Value) || e.Value <= 0) continue;
                        w[(int)kind] = e.Value;
                        any = true;
                    }
                    if (any) _tallies[kv.Key] = w;
                }
            _talliesUtc = doc.TalliesUtc;
            _bankHoldSinceUtc = doc.BankHoldSinceUtc;
        }

        /// <summary>Writes the window into <paramref name="doc"/>. Empty collections are left null.</summary>
        public void WriteTo(ShocksDoc doc)
        {
            if (doc == null) return;
            doc.Samples = _samples.Count == 0 ? null : new List<ShockSampleDoc>(_samples);
            doc.ShareMarks = _marks.Count == 0 ? null : new List<ShockShareMarkDoc>(_marks);
            if (_tallies.Count == 0) doc.Tallies = null;
            else
            {
                var tallies = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, double[]> kv in _tallies)
                {
                    var counts = new Dictionary<string, double>(StringComparer.Ordinal);
                    for (int i = 0; i < kv.Value.Length; i++)
                        if (kv.Value[i] > 0) counts[((ActionKind)i).ToString()] = kv.Value[i];
                    if (counts.Count > 0) tallies[kv.Key] = counts;
                }
                doc.Tallies = tallies.Count == 0 ? null : tallies;
            }
            doc.TalliesUtc = _tallies.Count == 0 ? DateTime.MinValue : _talliesUtc;
            doc.BankHoldSinceUtc = _bankHoldSinceUtc;
        }
    }
}
