using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>How many of a roster's parked ships its home station can arm right now
    /// (<see cref="RosterArmament.Evaluate"/>).</summary>
    public struct RosterArmamentReading
    {
        /// <summary>False when there is nothing to read: munitions off, no home station the faction
        /// owns, or no parked ship that carries hauled ammunition.</summary>
        public bool Applies;
        /// <summary>The roster's ships parked, whose guns load from magazines.</summary>
        public int Ships;
        /// <summary>How many of <see cref="Ships"/> the home station's stock gives a full load for one
        /// fight — what an attack on an unscouted target takes — taken in roster order.</summary>
        public int Armable;
        /// <summary>The magazine furthest short of arming every ship; null when none is.</summary>
        public string ShortKey;
        /// <summary>Magazines of <see cref="ShortKey"/> arming every ship takes, and how many the
        /// station holds.</summary>
        public long Needed;
        public long Held;
    }

    /// <summary>
    /// A roster's launchable loadout: how many of its parked ships its home station can arm from
    /// stock right now, and which magazine holds the rest back. Read-only; the station's stock is not
    /// touched.
    ///
    /// <para>A roster names no target, so each ship is counted at the full load for one fight
    /// (<see cref="FleetMunitions.FullLoad"/> with one duel): what an attack on a target its faction
    /// has not scouted takes per fight, and the unit the standing reserve holds per parked hull
    /// (<see cref="FleetMunitions.CombatReserve"/>). An attack on a scouted target takes less
    /// (<see cref="FleetMunitions.TargetLoad"/>, one magazine per gun at least), so more ships fly
    /// armed against it than this counts; a siege of several fights takes a load per fight.</para>
    /// </summary>
    public static class RosterArmament
    {
        public static RosterArmamentReading Evaluate(FactionState owner, FleetRoster roster, WorldModel world,
                                                     FactionTuning tuning)
        {
            var reading = new RosterArmamentReading();
            if (owner == null || roster == null || world == null || tuning == null) return reading;
            if (tuning.MunitionDrawMode < MunitionDrawModes.Draw || RosterDuty.HoldsNoHulls(roster.Duty)) return reading;
            SpatialNode home;
            if (string.IsNullOrEmpty(roster.HomeNodeId) || !world.Graph.Nodes.TryGetValue(roster.HomeNodeId, out home)
                || home == null || !string.Equals(home.OwnerFactionTag, owner.Tag, StringComparison.Ordinal))
                return reading;

            // Parked members by design, in the roster's slot order and then any other design held.
            var order = new List<string>();
            var parked = new Dictionary<string, int>(StringComparer.Ordinal);
            if (roster.Slots != null)
                foreach (FleetRosterSlot slot in roster.Slots)
                    if (slot != null && slot.PrefabId != null && !parked.ContainsKey(slot.PrefabId))
                    {
                        parked[slot.PrefabId] = 0;
                        order.Add(slot.PrefabId);
                    }
            foreach (Hull h in owner.Hulls)
            {
                if (h == null || h.State != HullState.Parked || h.PrefabId == null
                    || !string.Equals(h.RosterId, roster.Id, StringComparison.Ordinal)) continue;
                int n;
                if (!parked.TryGetValue(h.PrefabId, out n)) order.Add(h.PrefabId);
                parked[h.PrefabId] = n + 1;
            }

            var available = new Dictionary<string, long>(StringComparer.Ordinal);
            var total = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (string prefab in order)
            {
                int count = parked[prefab];
                if (count <= 0) continue;
                Dictionary<string, long> perShip = FleetMunitions.FullLoad(world.PrefabCatalogue, new[] { prefab }, tuning);
                if (perShip.Count == 0) continue;
                reading.Ships += count;

                long canArm = count;
                foreach (KeyValuePair<string, long> need in perShip)
                {
                    if (need.Value <= 0) continue;
                    long have;
                    if (!available.TryGetValue(need.Key, out have))
                    {
                        home.Inventory.TryGetValue(need.Key, out have);
                        if (have < 0) have = 0;
                        available[need.Key] = have;
                    }
                    canArm = Math.Min(canArm, have / need.Value);
                    long sum;
                    total.TryGetValue(need.Key, out sum);
                    total[need.Key] = sum + need.Value * count;
                }
                foreach (KeyValuePair<string, long> need in perShip)
                    if (need.Value > 0) available[need.Key] -= need.Value * canArm;
                reading.Armable += (int)canArm;
            }
            if (reading.Ships == 0) return reading;
            reading.Applies = true;

            long worst = 0;
            foreach (KeyValuePair<string, long> need in total)
            {
                long have;
                home.Inventory.TryGetValue(need.Key, out have);
                if (have < 0) have = 0;
                long gap = need.Value - have;
                if (gap <= worst) continue;
                worst = gap;
                reading.ShortKey = need.Key;
                reading.Needed = need.Value;
                reading.Held = have;
            }
            return reading;
        }

        /// <summary>The reading as the roster list shows it: <c>armable=270/700</c>, then
        /// <c>short=NATO_25x184mm:15050/24500</c> (held/needed) when a magazine holds ships back.
        /// Empty when it does not apply.</summary>
        public static string Describe(RosterArmamentReading reading)
        {
            if (!reading.Applies) return "";
            var sb = new StringBuilder();
            sb.Append(" armable=").Append(reading.Armable.ToString(CultureInfo.InvariantCulture))
              .Append('/').Append(reading.Ships.ToString(CultureInfo.InvariantCulture));
            if (reading.ShortKey != null)
                sb.Append(" short=").Append(reading.ShortKey).Append(':')
                  .Append(reading.Held.ToString(CultureInfo.InvariantCulture)).Append('/')
                  .Append(reading.Needed.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }
}
