using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Shared pieces the definition rows are written with.</summary>
    public static partial class ShockDefinitions
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>An affinity vector indexed by <see cref="StagnationIndicator"/>.</summary>
        private static double[] Aff(double churn = 0, double conc = 0, double mobility = 0, double standing = 0,
                                    double entropy = 0, double bank = 0, double price = 0)
        {
            var a = new double[StagnationIndicators.Count];
            a[(int)StagnationIndicator.BorderChurn] = churn;
            a[(int)StagnationIndicator.Concentration] = conc;
            a[(int)StagnationIndicator.Mobility] = mobility;
            a[(int)StagnationIndicator.Standing] = standing;
            a[(int)StagnationIndicator.Entropy] = entropy;
            a[(int)StagnationIndicator.BankDwell] = bank;
            a[(int)StagnationIndicator.PriceVolatility] = price;
            return a;
        }

        private static string F3(double v) { return v.ToString("0.000", Inv); }

        private static string Cause(params string[] keyValues)
        {
            return string.Join(",", keyValues);
        }

        /// <summary>The factions bordering <paramref name="target"/> that may be named as a further
        /// party, ordinal order.</summary>
        private static List<string> BorderPartners(ShockFacts f, string target)
        {
            var list = new List<string>();
            foreach (string b in f.Borders(target))
                if (b != target && f.IsPartner(b)) list.Add(b);
            return list;
        }
    }
}
