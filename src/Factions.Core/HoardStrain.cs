using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Hoard strain: every other faction's standing toward a faction holding a large share of
    /// the world's money drops (docs/economy-territory.md, Hoarding). Computed once per diplomacy pass
    /// and handed to <see cref="Diplomacy.Drift"/>, which applies it as a bias on the standing, never as
    /// an act on the conduct ledger: when the share falls, the strain falls with it.
    ///
    /// <para>Player factions are strained like any other. Only the faction treasury counts.</para></summary>
    public static class HoardStrain
    {
        /// <summary>The strain a share of the world's money draws: 0 up to
        /// <see cref="FactionTuning.HoardStrainShareFloor"/>, rising linearly to
        /// <see cref="FactionTuning.HoardStrainMax"/> at <see cref="FactionTuning.HoardStrainShareFull"/>.</summary>
        public static double StrainFor(double share, FactionTuning t)
        {
            if (t == null || t.HoardStrainMax <= 0) return 0;
            double floor = t.HoardStrainShareFloor;
            double full = t.HoardStrainShareFull;
            if (share <= floor) return 0;
            if (full <= floor) return t.HoardStrainMax;
            return t.HoardStrainMax * MathUtil.Clamp01((share - floor) / (full - floor));
        }

        /// <summary>Each faction's share of the money held across <paramref name="roster"/>: its positive
        /// treasury over the sum of every positive treasury. A negative treasury counts as 0.</summary>
        public static Dictionary<string, double> Shares(IEnumerable<FactionState> roster, IWorldView world)
        {
            var shares = new Dictionary<string, double>(StringComparer.Ordinal);
            if (roster == null || world == null) return shares;
            var held = new Dictionary<string, long>(StringComparer.Ordinal);
            double total = 0;
            foreach (FactionState st in roster)
            {
                if (st == null || string.IsNullOrEmpty(st.Tag) || held.ContainsKey(st.Tag)) continue;
                long t = Math.Max(0L, world.GetTreasury(st.Tag));
                held[st.Tag] = t;
                total += t;
            }
            foreach (KeyValuePair<string, long> kv in held)
                shares[kv.Key] = total > 0 ? kv.Value / total : 0.0;
            return shares;
        }

        /// <summary>The strain each hoarder draws this pass, keyed by tag; factions under the floor are
        /// absent. Appends <c>HOARD_STRAIN</c> to <paramref name="log"/> for a faction whose strain moved by
        /// 0.01 or more since it was last logged.</summary>
        public static Dictionary<string, double> Evaluate(IList<FactionState> roster, IWorldView world,
            FactionTuning t, List<string> log)
        {
            var strain = new Dictionary<string, double>(StringComparer.Ordinal);
            if (roster == null) return strain;
            Dictionary<string, double> shares = Shares(roster, world);
            foreach (FactionState st in roster)
            {
                if (st == null || string.IsNullOrEmpty(st.Tag)) continue;
                double share;
                shares.TryGetValue(st.Tag, out share);
                double s = StrainFor(share, t);
                if (s > 0) strain[st.Tag] = s;
                if (Math.Abs(s - st.HoardStrainLogged) >= 0.01 || (s == 0 && st.HoardStrainLogged > 0))
                {
                    st.HoardStrainLogged = s;
                    if (log != null)
                        log.Add("HOARD_STRAIN " + st.Tag
                                + " share=" + share.ToString("0.000", CultureInfo.InvariantCulture)
                                + " strain=" + s.ToString("0.000", CultureInfo.InvariantCulture));
                }
            }
            return strain;
        }
    }
}
