using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The shock engine (docs/world-shocks.md): a second engine beside the faction brains that measures
    /// how still the world is and, once armed, breaks the equilibrium with bounded, temporary world
    /// events. This part owns the persisted state, the beat and the stagnation index; the trigger,
    /// effects and operator controls extend it in further partial files.
    ///
    /// <para><b>Dry by default.</b> A missing or unreadable <c>shocks.json</c> loads as
    /// <see cref="ShockMode.Dry"/>, and in dry mode <see cref="Modifiers"/> reads identity whatever the
    /// engine holds, so the simulation is exactly what it would be without the engine.</para>
    ///
    /// <para><b>Deterministic.</b> Its only inputs are the faction states, the world, the tuning, the
    /// reported decisions and its own document; its only clock is <see cref="WorldModel.UtcNow"/>. It
    /// draws from no random stream: a roll hashes <see cref="Seed"/> with
    /// <see cref="WorldRecipe.StableHash"/>.</para>
    ///
    /// <para>Runs only where the simulation runs (Standalone, Authority), never on a Nexus agent.</para>
    /// </summary>
    public sealed partial class ShockEngine
    {
        public const int DocVersion = 1;
        /// <summary>The most running plus brewing shocks <c>shocks.json</c> holds, whatever
        /// <see cref="FactionTuning.ShockMaxActive"/> says.</summary>
        public const int ActiveHardCap = 8;

        private readonly StagnationIndex _index = new StagnationIndex();
        private readonly WorldModifiers _modifiers = new WorldModifiers();
        private readonly List<ShockActiveDoc> _active = new List<ShockActiveDoc>();
        private readonly List<ShockHistoryDoc> _history = new List<ShockHistoryDoc>();   // oldest first
        private readonly List<ShockNotice> _lastNotices = new List<ShockNotice>();
        private readonly List<string> _lastLines = new List<string>();

        private string _mode = ShockMode.Dry;
        private bool _grantsArmed;
        private bool _actsArmed;
        /// <summary>The seed of an engine loaded before any world was known;
        /// <see cref="SeedFromWorld"/> replaces it.</summary>
        public const int UnseededSeed = 1;

        private int _seed = UnseededSeed;
        private long _seq;
        private double _tension;
        private DateTime _armedUtc = DateTime.MinValue;
        private DateTime _startedUtc = DateTime.MinValue;
        private DateTime _nextBeatUtc = DateTime.MinValue;
        private long _revision;
        private int _beats;
        /// <summary>True after a load restored running shocks and before the table was rebuilt from
        /// them; <see cref="Attach"/> rebuilds it from the world's clock.</summary>
        private bool _modifiersStale;

        /// <summary>Debug trace, one line per beat with every indicator's raw value. Null (the default)
        /// costs nothing; the host routes it behind <c>factions debug shocks</c>.</summary>
        public Action<string> Trace;

        /// <summary><see cref="ShockMode.Dry"/> or <see cref="ShockMode.Armed"/>.</summary>
        public string Mode { get { return _mode; } }
        public bool IsArmed { get { return _mode == ShockMode.Armed; } }
        public bool GrantsArmed { get { return _grantsArmed; } }
        public bool ActsArmed { get { return _actsArmed; } }
        public int Seed { get { return _seed; } }
        /// <summary>The last shock id issued.</summary>
        public long Seq { get { return _seq; } }
        public double Tension { get { return _tension; } }
        public DateTime ArmedUtc { get { return _armedUtc; } }
        /// <summary>When the engine first stepped on this world; MinValue before.</summary>
        public DateTime StartedUtc { get { return _startedUtc; } }

        /// <summary>Moves every time the persisted state changes; the host writes <c>shocks.json</c> when
        /// it differs from the value at the last write.</summary>
        public long Revision { get { return _revision; } }

        /// <summary>Beats taken since this engine was created.</summary>
        public int Beats { get { return _beats; } }

        public StagnationIndex Index { get { return _index; } }

        /// <summary>The last beat's reading; null before the first beat.</summary>
        public StagnationReading Latest { get { return _index.Latest; } }

        /// <summary>The factors this engine lays on the world. Hand it to the world with
        /// <see cref="Attach"/>.</summary>
        public WorldModifiers Modifiers { get { return _modifiers; } }

        /// <summary>Running and brewing shocks. Read-only view.</summary>
        public IList<ShockActiveDoc> Active { get { return _active.AsReadOnly(); } }

        /// <summary>Past shocks, oldest first. Read-only view.</summary>
        public IList<ShockHistoryDoc> History { get { return _history.AsReadOnly(); } }

        /// <summary>DecisionLog lines the last <see cref="Step"/> (or <see cref="Force"/>) produced, in
        /// order: shock phase lines, the <c>STAGNATION</c> line on a beat, a new shock's lines. The caller
        /// writes them.</summary>
        public IList<string> LastLines { get { return _lastLines.AsReadOnly(); } }

        /// <summary>Notices the last <see cref="Step"/> produced, as it returned them.</summary>
        public IList<ShockNotice> LastNotices { get { return _lastNotices.AsReadOnly(); } }

        /// <summary>Points <paramref name="world"/>'s <see cref="WorldModel.Modifiers"/> at this engine's.</summary>
        public void Attach(WorldModel world)
        {
            if (world == null) return;
            if (_modifiersStale) RebuildModifiers(world.UtcNow);
            RefreshZones(world, false);
            world.Modifiers = _modifiers;
        }

        /// <summary>
        /// One engine step. Consumes and clears <paramref name="inputs"/>. Moves every running and brewing
        /// shock along the clock (onsets, breakers, ends). On a beat
        /// (<see cref="FactionTuning.ShockBeatMinutes"/>) samples the stagnation index and adds a
        /// <c>STAGNATION</c> line to <see cref="LastLines"/>, earns tension, and, with every gate open,
        /// rolls for a new shock. A shock whose effect class is not armed runs dry: it is chosen, spends
        /// tension, takes its cooldowns and its slot, and is logged and recorded, and it lays nothing.
        /// Returns the notices of live (not dry) phase changes (also in <see cref="LastNotices"/>), empty
        /// when none; a dry shock produces none.
        /// </summary>
        public IList<ShockNotice> Step(IList<FactionState> states, WorldModel world, FactionTuning tuning, ShockInputs inputs)
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                return StepCore(states, world, tuning, inputs);
            }
            finally
            {
                long ticks = System.Diagnostics.Stopwatch.GetTimestamp() - started;
                _stepCount++;
                _stepTicksTotal += ticks;
                if (ticks > _stepTicksMax) _stepTicksMax = ticks;
            }
        }

        private IList<ShockNotice> StepCore(IList<FactionState> states, WorldModel world, FactionTuning tuning, ShockInputs inputs)
        {
            _lastNotices.Clear();
            _lastLines.Clear();
            _lastActs.Clear();
            if (world == null || tuning == null)
            {
                if (inputs != null) inputs.Clear();
                return LastNotices;
            }
            if (states == null) states = new List<FactionState>();
            DateTime now = world.UtcNow;
            if (_startedUtc == DateTime.MinValue) { _startedUtc = now; _revision++; }

            _index.Observe(inputs, now, tuning);
            if (inputs != null) inputs.Clear();
            if (!_index.HasBaseline) _index.TakeBaseline(states, world, tuning);

            AdvanceActive(states, world, tuning);

            double beatMinutes = Math.Max(1.0, tuning.ShockBeatMinutes);
            if (_nextBeatUtc == DateTime.MinValue)
            {
                DateTime last = _index.LastSampleUtc;
                _nextBeatUtc = last == DateTime.MinValue || last > now ? now : last.AddMinutes(beatMinutes);
                if (_nextBeatUtc < now) _nextBeatUtc = now;
            }
            bool beat = now >= _nextBeatUtc;
            if (beat)
            {
                _nextBeatUtc = _nextBeatUtc.AddMinutes(beatMinutes);
                if (_nextBeatUtc <= now) _nextBeatUtc = now.AddMinutes(beatMinutes);
                StagnationReading r = _index.Sample(states, world, tuning);
                _beats++;
                _revision++;
                _lastLines.Add(ShockReport.StagnationLine(r));
                if (Trace != null) Trace(ShockReport.IndicatorTrace(r));
                AccrueTension(r, tuning);
                WatchWindfalls(states, world, tuning);
                MaybeFire(states, world, tuning);
            }

            RebuildModifiers(now);
            RefreshZones(world, beat);
            return LastNotices;
        }

        // ---- persistence ----

        /// <summary>The engine's persisted state. Empty collections are null so the file omits them.</summary>
        public ShocksDoc ToDoc()
        {
            var doc = new ShocksDoc
            {
                Version = DocVersion,
                Mode = _mode,
                GrantsArmed = _grantsArmed,
                ActsArmed = _actsArmed,
                Seed = _seed,
                Seq = _seq,
                Tension = _tension,
                ArmedUtc = _armedUtc,
                StartedUtc = _startedUtc,
                Active = _active.Count == 0 ? null : new List<ShockActiveDoc>(_active),
                History = _history.Count == 0 ? null : new List<ShockHistoryDoc>(_history),
                Settled = SettledToDoc(),
            };
            _index.WriteTo(doc);
            return doc;
        }

        /// <summary>
        /// Restores the engine from <paramref name="doc"/>. A null doc is a new engine: dry, empty, seeded
        /// with <paramref name="seedIfNew"/>. A doc with an unknown or missing mode loads dry; entries that
        /// cannot be read are dropped; collections are trimmed to their bounds.
        /// </summary>
        public void Load(ShocksDoc doc, FactionTuning tuning, int seedIfNew)
        {
            _active.Clear();
            _history.Clear();
            _lastNotices.Clear();
            _lastLines.Clear();
            _modifiers.Clear();
            _mode = ShockMode.Dry;
            _grantsArmed = false;
            _actsArmed = false;
            _seed = seedIfNew != 0 ? seedIfNew : UnseededSeed;
            _seq = 0;
            _tension = 0;
            _armedUtc = DateTime.MinValue;
            _startedUtc = DateTime.MinValue;
            _nextBeatUtc = DateTime.MinValue;
            _revision = 0;
            _index.Load(doc, tuning);
            LoadSettled(doc);
            if (doc != null)
            {
                _mode = ShockMode.Parse(doc.Mode);
                _grantsArmed = doc.GrantsArmed;
                _actsArmed = doc.ActsArmed;
                if (doc.Seed != 0) _seed = doc.Seed;
                _seq = Math.Max(0, doc.Seq);
                _tension = double.IsNaN(doc.Tension) || doc.Tension < 0 ? 0 : doc.Tension;
                _armedUtc = doc.ArmedUtc;
                _startedUtc = doc.StartedUtc;

                if (doc.Active != null)
                    foreach (ShockActiveDoc a in doc.Active)
                    {
                        if (a == null || a.Kind == ShockKind.None || !Enum.IsDefined(typeof(ShockKind), a.Kind)) continue;
                        if (_active.Count >= ActiveHardCap) break;
                        _active.Add(a);
                        if (a.Id > _seq) _seq = a.Id;
                    }
                if (doc.History != null)
                    foreach (ShockHistoryDoc h in doc.History)
                    {
                        if (h == null || h.Kind == ShockKind.None || !Enum.IsDefined(typeof(ShockKind), h.Kind)) continue;
                        _history.Add(h);
                        if (h.Id > _seq) _seq = h.Id;
                    }
                _history.Sort((x, y) => x.Id.CompareTo(y.Id));
                TrimHistory(tuning);
            }
            _modifiers.SetArmed(IsArmed);
            _modifiersStale = _active.Count > 0;
        }

        /// <summary>Gives an engine still on <see cref="UnseededSeed"/> the seed <paramref name="seed"/>;
        /// an engine with a seed of its own keeps it. Returns true when the seed changed.</summary>
        public bool SeedFromWorld(int seed)
        {
            if (_seed != UnseededSeed || seed == 0 || seed == UnseededSeed) return false;
            _seed = seed;
            _revision++;
            return true;
        }

        private void TrimHistory(FactionTuning tuning)
        {
            int cap = tuning != null ? Math.Max(1, tuning.ShockHistoryCap) : 60;
            while (_history.Count > cap) _history.RemoveAt(0);
        }
    }
}
