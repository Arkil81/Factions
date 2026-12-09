using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The static definition table (docs/world-shocks.md, Architecture), shaped as
    /// <see cref="Personalities.All"/>: one <see cref="ShockDefinition"/> per kind the engine may choose.
    /// A <see cref="ShockKind"/> with no row is never considered.
    ///
    /// <para>Rows are added by channel family, each family in its own file implementing one of the
    /// partial methods below (<c>ShockDefinitions.Standing.cs</c> implements <see cref="AddStandingRows"/>,
    /// and so on). A family with no file contributes nothing.</para>
    /// </summary>
    public static partial class ShockDefinitions
    {
        private static readonly object Gate = new object();
        private static Dictionary<ShockKind, ShockDefinition> _byKind;
        private static List<ShockDefinition> _all;

        /// <summary><see cref="ShockChannel.StandingBias"/> shocks: incident, rapprochement, movement,
        /// realignment, alliance in the lap.</summary>
        static partial void AddStandingRows(List<ShockDefinition> rows);

        /// <summary><see cref="ShockChannel.OreYield"/> shocks: strike, bust, anomaly, breakthrough.</summary>
        static partial void AddOreRows(List<ShockDefinition> rows);

        /// <summary>Grants: the fleet and cash windfalls.</summary>
        static partial void AddGrantRows(List<ShockDefinition> rows);

        /// <summary><see cref="ShockChannel.DemandFactor"/> and <see cref="ShockChannel.BankReserve"/>
        /// shocks: commodity boom and glut, credit crunch, easy money.</summary>
        static partial void AddEconomicRows(List<ShockDefinition> rows);

        /// <summary><see cref="ShockChannel.TraitDelta"/>, <see cref="ShockChannel.TemperatureDelta"/>
        /// and <see cref="ShockChannel.HoldDecay"/> shocks: succession, unrest.</summary>
        static partial void AddPoliticalRows(List<ShockDefinition> rows);

        /// <summary><see cref="ShockChannel.MineRate"/>, <see cref="ShockChannel.FarmYield"/> and
        /// <see cref="ShockChannel.TransitHazard"/> shocks: solar storm, meteor shower, blight,
        /// trade-route disruption.</summary>
        static partial void AddNaturalRows(List<ShockDefinition> rows);

        /// <summary>Acts: secession, the defector, the permanent half of succession.</summary>
        static partial void AddActRows(List<ShockDefinition> rows);

        /// <summary>Every row, in kind order. The same list on every call.</summary>
        public static IList<ShockDefinition> All()
        {
            Build();
            return _all.AsReadOnly();
        }

        /// <summary>The row for <paramref name="kind"/>; null when the kind has none.</summary>
        public static ShockDefinition Get(ShockKind kind)
        {
            Build();
            ShockDefinition d;
            return _byKind.TryGetValue(kind, out d) ? d : null;
        }

        private static void Build()
        {
            if (_all != null) return;
            lock (Gate)
            {
                if (_all != null) return;
                var rows = new List<ShockDefinition>();
                AddStandingRows(rows);
                AddOreRows(rows);
                AddGrantRows(rows);
                AddEconomicRows(rows);
                AddPoliticalRows(rows);
                AddNaturalRows(rows);
                AddActRows(rows);
                var byKind = new Dictionary<ShockKind, ShockDefinition>();
                var all = new List<ShockDefinition>();
                foreach (ShockDefinition d in rows)
                {
                    if (d == null || d.Kind == ShockKind.None || byKind.ContainsKey(d.Kind)) continue;
                    byKind[d.Kind] = d;
                    all.Add(d);
                }
                all.Sort((a, b) => ((byte)a.Kind).CompareTo((byte)b.Kind));
                _byKind = byKind;
                _all = all;
            }
        }
    }
}
