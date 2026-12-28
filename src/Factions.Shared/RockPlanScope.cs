using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace Factions
{
    /// <summary>What one feature rock is authored to be made of: its ore, and SE's two deposit knobs
    /// for it. Unset knobs inherit the world's own setting.</summary>
    public struct RockPlan
    {
        public string Ore;
        public bool HasCount;
        public float Count;
        public bool HasSize;
        public float Size;

        /// <summary>A plan from the authored values. A denominator of zero or less is not a size SE
        /// can use (it falls back to <c>size / 10</c>), so it counts as unset; a count of zero is a
        /// rock with no ore pockets and is kept.</summary>
        public static RockPlan Of(string ore, double? depositCount, double? depositSize)
        {
            var p = new RockPlan { Ore = ore };
            if (depositCount.HasValue) { p.HasCount = true; p.Count = (float)depositCount.Value; }
            if (depositSize.HasValue && depositSize.Value > 0) { p.HasSize = true; p.Size = (float)depositSize.Value; }
            return p;
        }

        public float CountOr(float world) { return HasCount ? Count : world; }
        public float SizeOr(float world) { return HasSize ? Size : world; }
    }

    /// <summary>
    /// The plan in force for the asteroid being generated on this thread, wherever the generation
    /// came from. SE-free, so the precedence rule is unit-tested; the Harmony patches that feed and
    /// read it are in <see cref="FeatureRockMaterialControl"/>.
    ///
    /// <para>An explicit scope (<see cref="Want"/>) covers a build we start. A registration
    /// (<see cref="Register"/>) covers every later regeneration of the same seed, including SE
    /// rebuilding a rock from replicated storage after its first edit, where nothing of ours is on
    /// the stack: <c>MyCompositeShapeProvider</c>'s serialized state is generator, seed and size, so
    /// the plan has to be recovered from the seed alone.</para>
    /// </summary>
    public static class RockPlanScope
    {
        [ThreadStatic] private static RockPlan _explicit;
        [ThreadStatic] private static bool _explicitSet;
        [ThreadStatic] private static int _seedInFlight;
        [ThreadStatic] private static bool _seedInFlightSet;

        private static readonly Dictionary<int, RockPlan> _bySeed = new Dictionary<int, RockPlan>();
        private static readonly HashSet<int> _unplanned = new HashSet<int>();
        private static readonly object _seedLock = new object();

        /// <summary>Bound on the seed map. Oldest-cleared: losing an entry costs one rock its plan
        /// until it is re-registered.</summary>
        public const int MaxSeedEntries = 16384;

        /// <summary>Scopes <paramref name="plan"/> over one shape construction. Pair with
        /// <see cref="Clear"/> in a finally.</summary>
        public static void Want(RockPlan plan) { _explicit = plan; _explicitSet = true; }

        public static void Clear() { _explicit = default(RockPlan); _explicitSet = false; }

        /// <summary>Records what a seed should produce. Safe to call repeatedly; the latest wins.</summary>
        public static void Register(int shapeSeed, RockPlan plan)
        {
            if (string.IsNullOrEmpty(plan.Ore)) return;
            lock (_seedLock)
            {
                if (_bySeed.Count >= MaxSeedEntries && !_bySeed.ContainsKey(shapeSeed)) _bySeed.Clear();
                _bySeed[shapeSeed] = plan;
            }
        }

        /// <summary>True when <paramref name="shapeSeed"/> is registered with this very plan, so any storage read
        /// since then was generated under it.</summary>
        public static bool IsRegistered(int shapeSeed, RockPlan plan)
        {
            RockPlan known;
            lock (_seedLock) { if (!_bySeed.TryGetValue(shapeSeed, out known)) return false; }
            return string.Equals(known.Ore, plan.Ore, StringComparison.Ordinal)
                && known.HasCount == plan.HasCount && known.Count == plan.Count
                && known.HasSize == plan.HasSize && known.Size == plan.Size;
        }

        public static int RegisteredSeeds { get { lock (_seedLock) { return _bySeed.Count; } } }

        /// <summary>The seed scope a generator entry opened, restored on exit.</summary>
        public struct SeedState
        {
            public int Seed;
            public bool Set;
        }

        public static SeedState EnterSeed(int seed)
        {
            var prior = new SeedState { Seed = _seedInFlight, Set = _seedInFlightSet };
            _seedInFlight = seed;
            _seedInFlightSet = true;
            if (!_explicitSet)
                lock (_seedLock)
                {
                    if (!_bySeed.ContainsKey(seed))
                    {
                        if (_unplanned.Count >= MaxSeedEntries) _unplanned.Clear();
                        _unplanned.Add(seed);
                    }
                }
            return prior;
        }

        /// <summary>True when a shape of <paramref name="shapeSeed"/> was generated with no plan in force and has
        /// not been given its ore since. A registration does not change that: it reaches later generations
        /// only, so a rock already standing still holds SE's own ore mix (FAC-745).</summary>
        public static bool GeneratedWithoutPlan(int shapeSeed)
        {
            lock (_seedLock) { return _unplanned.Contains(shapeSeed); }
        }

        /// <summary>Records that the standing rock of <paramref name="shapeSeed"/> has been dealt with.</summary>
        public static void ClearGeneratedWithoutPlan(int shapeSeed)
        {
            lock (_seedLock) { _unplanned.Remove(shapeSeed); }
        }

        public static void LeaveSeed(SeedState prior)
        {
            _seedInFlight = prior.Seed;
            _seedInFlightSet = prior.Set;
        }

        /// <summary>The plan in force: an explicit scope if one is open, otherwise the registration
        /// for the seed being generated. False for vanilla rock, which keeps every world setting.</summary>
        public static bool TryCurrent(out RockPlan plan)
        {
            if (_explicitSet) { plan = _explicit; return true; }
            plan = default(RockPlan);
            if (!_seedInFlightSet) return false;
            lock (_seedLock) { return _bySeed.TryGetValue(_seedInFlight, out plan); }
        }

        /// <summary>The ore in force, or null.</summary>
        public static string WantedOre()
        {
            RockPlan p;
            return TryCurrent(out p) ? p.Ore : null;
        }

        /// <summary>Stands in for SE's read of the world's <c>DepositsCountCoefficient</c>.</summary>
        public static float DepositCount(float world)
        {
            RockPlan p;
            return TryCurrent(out p) ? p.CountOr(world) : world;
        }

        /// <summary>Stands in for SE's read of the world's <c>DepositSizeDenominator</c>.</summary>
        public static float DepositSize(float world)
        {
            RockPlan p;
            return TryCurrent(out p) ? p.SizeOr(world) : world;
        }

        /// <summary>Passes every load of <paramref name="field"/> through <paramref name="filter"/>,
        /// a static <c>T filter(T)</c>: the value SE read stays on the stack and the filter decides
        /// whether to replace it. Labels and exception blocks stay on the original instruction.
        /// <paramref name="sites"/> is how many loads were wrapped.</summary>
        public static List<CodeInstruction> FilterFieldReads(IEnumerable<CodeInstruction> code,
                                                             FieldInfo field, MethodInfo filter, out int sites)
        {
            if (field == null) throw new ArgumentNullException("field");
            if (filter == null) throw new ArgumentNullException("filter");
            var list = new List<CodeInstruction>();
            sites = 0;
            foreach (CodeInstruction ci in code)
            {
                list.Add(ci);
                if (ci.opcode == OpCodes.Ldfld && Equals(ci.operand, field))
                {
                    list.Add(new CodeInstruction(OpCodes.Call, filter));
                    sites++;
                }
            }
            return list;
        }
    }
}
