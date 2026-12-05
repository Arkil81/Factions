using System;
using System.Collections.Generic;
using Factions.Core;

namespace Factions.Core.Tests
{
    /// <summary>Shared construction helpers for <see cref="StandingOrder"/> across the test suite.
    /// Exists because the pre-FAC-008 idiom (<c>st.MineAutoOrders[hub] = new MineAutoOrder { ... }</c>)
    /// was a dictionary assignment a test could look back up by hub; the list allows several orders
    /// per hub now, so a fixture has to keep the order it created.</summary>
    internal static class StandingOrderFixtures
    {
        internal static StandingOrder AddMineOrder(FactionState st, string hubNodeId, double periodSeconds,
            DateTime nextScanUtc, Dictionary<string, double> oreWeights = null, int priority = 0)
        {
            var order = new StandingOrder
            {
                Id = st.MintStandingOrderId(),
                Kind = StandingOrderKind.Mine,
                Priority = priority,
                HubNodeId = hubNodeId,
                PeriodSeconds = periodSeconds,
                NextScanUtc = nextScanUtc,
                OreWeights = oreWeights,
            };
            st.StandingOrders.Add(order);
            return order;
        }

        /// <summary>A Keep roster on <paramref name="st"/> naming <paramref name="count"/> of
        /// <paramref name="prefabId"/>, with the plan refreshed, so the shipyard evaluator builds toward it.
        /// Returns the planned line for the hull, or null when <paramref name="paused"/> (0 squadrons plans
        /// nothing). A player's planned lines merge per hull across rosters.</summary>
        internal static DoctrineLine AddKeep(FactionState st, string prefabId, int count,
            int maxConcurrent = 1, int priority = 0, bool paused = false)
        {
            if (!st.IsPlayerFaction)
                throw new ArgumentException("Rosters plan lines for a player faction only; an NPC plans from tuning.");
            FleetRoster roster = AddRoster(st, RosterDuty.Keep, prefabId, count, paused ? 0 : 1, priority);
            roster.Slots[0].Concurrent = maxConcurrent;
            FleetPlanner.Refresh(st, null, null);
            foreach (DoctrineLine line in st.PlannedDoctrine)
                if (string.Equals(line.PrefabId, prefabId, StringComparison.Ordinal)) return line;
            return null;
        }

        /// <summary>A roster of <paramref name="duty"/> with one slot of <paramref name="count"/> ×
        /// <paramref name="prefabId"/>, ids R-001, R-002... in order of addition, and the plan refreshed.</summary>
        internal static FleetRoster AddRoster(FactionState st, string duty, string prefabId, int count,
            int squadrons = 1, int priority = 0)
        {
            var roster = new FleetRoster
            {
                Id = "R-" + (st.Rosters.Count + 1).ToString("000"),
                Duty = duty,
                Squadrons = squadrons,
                Priority = priority,
            };
            roster.Slots.Add(new FleetRosterSlot { PrefabId = prefabId, Count = count });
            st.Rosters.Add(roster);
            FleetPlanner.Refresh(st, null, null);
            return roster;
        }
    }
}
