using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Core;

namespace Factions
{
    /// <summary>
    /// The host half of the shock engine (docs/world-shocks.md, Architecture): owns the
    /// <see cref="ShockEngine"/>, collects its <see cref="ShockInputs"/> where the brains decide, steps it
    /// once per global pass before the news desk, writes its DecisionLog lines, and keeps
    /// <c>shocks.json</c>.
    ///
    /// <para>The runtime exists only on a server that simulates (Standalone or Authority), so the engine
    /// never runs on a Nexus agent. Game thread only.</para>
    /// </summary>
    public sealed partial class FactionRuntime
    {
        /// <summary><c>factions debug shocks</c>: one <c>SHOCK_INDICATORS</c> line per beat with the raw
        /// value behind every indicator. Off by default; per-process.</summary>
        public static bool DebugShocks;

        private ShockEngine _shockEngine;
        private readonly ShockInputs _shockInputs = new ShockInputs();
        private long _shocksSavedRevision;

        /// <summary>The engine; null before the first <see cref="Load"/>.</summary>
        public ShockEngine Shocks { get { return _shockEngine; } }

        /// <summary>Creates the engine from <c>shocks.json</c> on the first <see cref="Load"/> and attaches
        /// its modifiers to the world on every load. A registry reload rebuilds the world but keeps the
        /// engine: the file is only as fresh as the last flush, and reading it back would drop every beat
        /// since.</summary>
        private void LoadShocksOnce()
        {
            if (_shockEngine == null)
            {
                _shockEngine = new ShockEngine();
                _shockEngine.CombatHullPool = ResurgenceHullPool;
                _shockEngine.FarmOutput = ShockFarmOutput;
                ShocksDoc doc = null;
                try { doc = _store.LoadShocks(); }
                catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "shocks.json could not be read; the shock engine starts dry and empty."); }
                _shockEngine.Load(doc, _tuning, ShockEngine.UnseededSeed);
                _shocksSavedRevision = _shockEngine.Revision;
                FactionsPlugin.Log.Info(ShockReport.LoadedLine(_shockEngine, doc != null));
            }
            if (_world != null) _shockEngine.Attach(_world);
        }

        /// <summary>One faction's production history, for a blight's projected food loss; empty before the
        /// production manager exists.</summary>
        private IList<ProductionManager.ProductionHistoryEntry> ShockFarmOutput(string tag)
        {
            return _productionManager != null ? _productionManager.SnapshotProductionHistory(tag) : null;
        }

        /// <summary>Seeds an engine that has no seed of its own yet. Called once the brains are loaded: they
        /// carry the nodes <see cref="ShockSeedForWorld"/> hashes, and the graph is empty before them.</summary>
        private void SeedShocksFromWorld()
        {
            if (_shockEngine != null && _shockEngine.SeedFromWorld(ShockSeedForWorld()))
                FactionsPlugin.Log.Info("Shock engine seeded: seed=" + _shockEngine.Seed.ToString(CultureInfo.InvariantCulture)
                    + " nodes=" + _world.Graph.Nodes.Count.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>A stable hash of the world's node ids, so one world seeds one schedule; kept in
        /// <c>shocks.json</c> from then on. <see cref="ShockEngine.UnseededSeed"/> for an empty world.</summary>
        private int ShockSeedForWorld()
        {
            if (_world == null || _world.Graph == null || _world.Graph.Nodes.Count == 0) return ShockEngine.UnseededSeed;
            var ids = new List<string>(_world.Graph.Nodes.Keys);
            ids.Sort(StringComparer.Ordinal);
            var sb = new StringBuilder("shocks");
            foreach (string id in ids) sb.Append('/').Append(id);
            int seed = WorldRecipe.StableHash(sb.ToString());
            return seed;
        }

        /// <summary>Reports one brain decision to the engine. Called wherever the host calls
        /// <see cref="FactionBrain.Think"/>.</summary>
        private void ReportShockDecision(FactionState st, Decision d)
        {
            if (_shockEngine == null || st == null || d == null) return;
            _shockInputs.OnDecision(st.Tag, d.Intent.Kind);
        }

        /// <summary>One engine step, on the global pass after the lifecycle step and before the news
        /// desk, so its notices reach the desk in the same pass. A failure is logged and skipped, and the
        /// world's modifiers go to identity for the pass.</summary>
        private void StepShocks()
        {
            if (_shockEngine == null || _world == null) return;
            IList<ShockNotice> notices;
            try
            {
                _shockEngine.Trace = DebugShocks ? (Action<string>)(line => _log.Write(line)) : null;
                notices = _shockEngine.Step(_states, _world, _tuning, _shockInputs);
                _shockEngine.Attach(_world);
            }
            catch (Exception ex)
            {
                _shockInputs.Clear();
                _shockEngine.RecordStepFailure();
                _world.Modifiers = null;
                FactionsPlugin.Log.Warn(ex, "Shock engine step failed; skipped.");
                return;
            }
            foreach (string line in _shockEngine.LastLines) _log.Write(line);
            MirrorShockActs();
            SubmitShockNotices(notices);
        }

        /// <summary>The SE side of the acts the last step performed, as <see cref="OnResurgence"/> does it for a
        /// node that turned: each node handed over moves its founded station's registration and name to the new
        /// owner (UNKN for a secession, which names it derelict), and the hulls a secession flew off are
        /// logged. A settled trait needs nothing here.</summary>
        private void MirrorShockActs()
        {
            bool evacuated = false;
            foreach (ShockActRecord act in _shockEngine.LastActs)
            {
                if (act.NodeId == null) continue;
                FactionState owner = FindFaction(act.To);
                if (act.Act == ShockEngine.SecedeAct)
                {
                    RenameStationForNewOwner(act.NodeId, owner, "STATION_SECEDED");
                    evacuated = true;
                }
                else if (act.Act == ShockEngine.DefectAct) RenameStationForNewOwner(act.NodeId, owner, "STATION_DEFECTED");
                else if (act.Act == ShockEngine.MutinyAct) RenameStationForNewOwner(act.NodeId, owner, "STATION_MUTINIED");
            }
            if (evacuated) LogShipEvacuations();
        }

        /// <summary>Writes <c>shocks.json</c> when the engine's revision moved since the last write. On the
        /// flush cadence, beside <c>central_bank_state.json</c> and <c>news.json</c>.</summary>
        private void SaveShocksIfMoved()
        {
            if (_shockEngine == null || _shockEngine.Revision == _shocksSavedRevision) return;
            try
            {
                _store.SaveShocks(_shockEngine.ToDoc());
                _shocksSavedRevision = _shockEngine.Revision;
            }
            catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "shocks.json could not be written; retried on the next flush."); }
        }

        /// <summary>
        /// Bridge verb <c>factions shocks [sub]</c>. <paramref name="t"/> is the whole tokenised line
        /// (<c>t[0]</c> = <c>factions</c>, <c>t[1]</c> = <c>shocks</c>). Each sub-verb is one case
        /// dispatching to its own method.
        /// </summary>
        internal string ShocksVerb(string[] t)
        {
            if (_world == null) return "shocks: no session loaded.";
            string sub = t != null && t.Length > 2 ? t[2].ToLowerInvariant() : "";
            switch (sub)
            {
                case "":
                case "status":
                    return ShockReport.Describe(_shockEngine, _world.UtcNow, _tuning);
                case "why":
                    return ShocksWhy();
                case "history":
                    return ShocksHistory(t);
                case "review":
                    return ShockReport.Review(_shockEngine, _states, _world.UtcNow, _tuning);
                case "force":
                    return ShocksForce(t);
                case "arm":
                    return ShocksArm(t);
                case "disarm":
                    return ShocksDisarm();
                case "cancel":
                    return ShocksCancel(t);
                default:
                    return "shocks: unknown sub-verb '" + sub + "'. Available: factions shocks [status|why|history [n]|review|force <kind> [tag] [magnitude] [hours]|arm [grants|acts]|disarm|cancel <id|all> [now]].";
            }
        }

        /// <summary>Who a mode change is attributed to in <c>SHOCK_MODE</c>: every path into
        /// <see cref="ShocksVerb"/> is a bridge (the inbox, or an agent's bridge relayed to the authority).</summary>
        private const string ShocksVerbCaller = "bridge";

        /// <summary><c>factions shocks arm [grants|acts]</c>: arms one effect class, starting it clean.
        /// Grants and acts need the modifier class armed first.</summary>
        private string ShocksArm(string[] t)
        {
            if (_shockEngine == null) return "shocks arm: no engine (this server does not simulate).";
            string what = t.Length > 3 ? t[3].ToLowerInvariant() : "";
            ShockEffectClass cls;
            switch (what)
            {
                case "": case "modifiers": cls = ShockEffectClass.Modifiers; break;
                case "grants": cls = ShockEffectClass.Grants; break;
                case "acts": cls = ShockEffectClass.Acts; break;
                default: return "shocks arm: usage factions shocks arm [grants|acts], got '" + t[3] + "'.";
            }
            int discarded;
            string refusal = _shockEngine.Arm(cls, _world.UtcNow, _tuning, ShocksVerbCaller, out discarded);
            foreach (string line in _shockEngine.LastLines) _log.Write(line);
            if (refusal != null) return "shocks arm: refused, " + refusal + ".";
            _shockEngine.Attach(_world);
            SaveShocksIfMoved();
            return ShockReport.Armed(_shockEngine, cls, _world.UtcNow, _tuning, discarded);
        }

        /// <summary><c>factions shocks disarm</c>: every class back to dry-run; live shocks end and every
        /// modifier reads identity at once.</summary>
        private string ShocksDisarm()
        {
            if (_shockEngine == null) return "shocks disarm: no engine (this server does not simulate).";
            int ended;
            string refusal = _shockEngine.Disarm(_world.UtcNow, _tuning, ShocksVerbCaller, out ended);
            foreach (string line in _shockEngine.LastLines) _log.Write(line);
            if (refusal != null) return "shocks disarm: refused, " + refusal + ".";
            _shockEngine.Attach(_world);
            SaveShocksIfMoved();
            return ShockReport.Disarmed(ended);
        }

        /// <summary><c>factions shocks cancel &lt;id|all&gt; [now]</c>: ends a shock into its decay, or with
        /// <c>now</c> to identity at once.</summary>
        private string ShocksCancel(string[] t)
        {
            if (_shockEngine == null) return "shocks cancel: no engine (this server does not simulate).";
            if (t.Length < 4) return "shocks cancel: usage factions shocks cancel <id|all> [now].";
            bool now = t.Length > 4 && string.Equals(t[4], "now", StringComparison.OrdinalIgnoreCase);
            if (t.Length > 4 && !now) return "shocks cancel: expected 'now' after the id, got '" + t[4] + "'.";
            ShockCancelResult result;
            string refusal = _shockEngine.Cancel(t[3], now, _world.UtcNow, _tuning, out result);
            foreach (string line in _shockEngine.LastLines) _log.Write(line);
            if (refusal != null) return "shocks cancel: refused, " + refusal + ".";
            _shockEngine.Attach(_world);
            SaveShocksIfMoved();
            return ShockReport.Cancelled(result, _world.UtcNow);
        }

        private string ShocksWhy()
        {
            if (_shockEngine == null) return ShockReport.Why(null, null, _tuning);
            return ShockReport.Why(_shockEngine, _shockEngine.Evaluate(_states, _world, _tuning), _tuning);
        }

        private string ShocksHistory(string[] t)
        {
            int n = 10;
            if (t.Length > 3 && !int.TryParse(t[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                return "shocks history: expected a count, got '" + t[3] + "'.";
            return ShockReport.History(_shockEngine, _world.UtcNow, n);
        }

        /// <summary><c>factions shocks force &lt;kind&gt; [tag] [magnitude] [hours]</c>: one shock now,
        /// through the same exclusions and clamps; dry while its effect class is not armed. A tag of
        /// <c>-</c> lets the engine pick the likeliest target.</summary>
        private string ShocksForce(string[] t)
        {
            if (_shockEngine == null) return "shocks force: no engine (this server does not simulate).";
            if (t.Length < 4)
                return "shocks force: usage factions shocks force <kind> [tag|-] [magnitude 0..1] [hours]. Kinds: " + DefinedShockKinds() + ".";
            ShockKind kind;
            if (!Enum.TryParse(t[3], true, out kind) || kind == ShockKind.None || ShockDefinitions.Get(kind) == null)
                return "shocks force: unknown or undefined kind '" + t[3] + "'. Kinds: " + DefinedShockKinds() + ".";
            string tag = t.Length > 4 && t[4] != "-" ? t[4] : null;
            double? magnitude = null, hours = null;
            double v;
            if (t.Length > 5)
            {
                if (!double.TryParse(t[5], NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v < 0 || v > 1)
                    return "shocks force: magnitude must be a number from 0 to 1, got '" + t[5] + "'.";
                magnitude = v;
            }
            if (t.Length > 6)
            {
                if (!double.TryParse(t[6], NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v <= 0)
                    return "shocks force: hours must be a positive number, got '" + t[6] + "'.";
                hours = v;
            }
            ShockActiveDoc started;
            string refusal = _shockEngine.Force(kind, tag, magnitude, hours, _states, _world, _tuning, out started);
            foreach (string line in _shockEngine.LastLines) _log.Write(line);
            MirrorShockActs();
            SubmitShockNotices(_shockEngine.LastNotices);
            if (refusal != null) return "shocks force: refused, " + refusal + ".";
            SaveShocksIfMoved();
            return ShockReport.Forced(started, _world.UtcNow);
        }

        private static string DefinedShockKinds()
        {
            var names = new List<string>();
            foreach (ShockDefinition d in ShockDefinitions.All()) names.Add(d.Kind.ToString());
            return string.Join(", ", names);
        }
    }
}
