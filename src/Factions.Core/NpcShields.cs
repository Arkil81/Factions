using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Block integrity of a prefab, as the boot scan read it: the whole prefab, and the grid with
    /// the most blocks, which is the grid an NPC shield goes on.</summary>
    public struct HullIntegrity
    {
        public double Total;
        public double LargestGrid;
        public int LargestGridBlocks;
        public bool LargestGridSmall;
    }

    /// <summary>A catalogue that knows <see cref="HullIntegrity"/>. Separate from
    /// <see cref="IPrefabCatalogue"/> so a catalogue without it needs nothing; such a catalogue's hulls
    /// carry no shield in the duel.</summary>
    public interface IHullIntegrityCatalogue
    {
        bool TryHullIntegrity(string prefabId, out HullIntegrity integrity);
    }

    /// <summary>
    /// NE Shields' NPC shields in the duel's units (FAC-678). The duel gives a side a capacity pool equal
    /// to its DPS and no hull integrity, so a shield enters as the share of its hull's integrity it soaks:
    /// a hull with DPS <c>d</c> whose shield soaks a fraction <c>f</c> of its integrity brings a shield
    /// pool of <c>d x f</c>, spent before its capacity.
    ///
    /// <para><b>The mod's rules, as read from v1.3.7.</b> Max HP is the shielded grid's block integrity / 100
    /// (large) or / 20 (small), times the NPC HP multiplier. A hit costs <c>damage x heat x surcharge</c>,
    /// where heat is overheat / capacity before the hit, overheat rises by the damage up to the capacity, and
    /// the surcharge is 1 + overheat above the base capacity / base. So a cold shield soaks more than its
    /// HP: about HP + base/2 at the default capacity. Overheat decay between hits (90/s by default) is left
    /// out, which slightly under-counts a shield under slow fire.</para>
    /// </summary>
    public static class NpcShields
    {
        /// <summary>A shield's max HP on a grid of <paramref name="integrity"/>.</summary>
        public static double MaxHp(double integrity, bool small, double multiplier)
        {
            if (integrity <= 0 || multiplier <= 0) return 0;
            return integrity / (small ? 20.0 : 100.0) * multiplier;
        }

        /// <summary>Raw damage a cold shield of <paramref name="hp"/> absorbs before it breaks, with base
        /// overheat capacity <paramref name="baseCapacity"/> and this grid's <paramref name="capacity"/>.</summary>
        public static double Soak(double hp, double baseCapacity, double capacity)
        {
            if (hp <= 0) return 0;
            if (baseCapacity <= 0 || capacity <= 0) return hp;
            if (capacity < baseCapacity) capacity = baseCapacity;
            // Overheat 0..base: cost per unit = overheat / capacity.
            double lostToBase = baseCapacity * baseCapacity / (2.0 * capacity);
            if (hp <= lostToBase) return Math.Sqrt(2.0 * capacity * hp);
            // Overheat base..capacity: cost per unit = (overheat / capacity) x (overheat / base).
            double lostToCap = (capacity * capacity * capacity - baseCapacity * baseCapacity * baseCapacity)
                               / (3.0 * capacity * baseCapacity);
            if (hp <= lostToBase + lostToCap)
                return Math.Pow(baseCapacity * baseCapacity * baseCapacity
                                + 3.0 * capacity * baseCapacity * (hp - lostToBase), 1.0 / 3.0);
            // At capacity: cost per unit = capacity / base.
            return capacity + (hp - lostToBase - lostToCap) * baseCapacity / capacity;
        }

        /// <summary>The share of <paramref name="h"/>'s whole integrity its NPC shield soaks; 0 when the
        /// largest grid is under the mod's minimum block count.</summary>
        public static double HullFraction(NeShieldsConfig c, HullIntegrity h)
        {
            if (c == null || h.Total <= 0 || h.LargestGrid <= 0 || h.LargestGridBlocks < c.NpcShieldMinBlocks) return 0;
            double hp = MaxHp(h.LargestGrid, h.LargestGridSmall, c.EffectiveHpMultiplier);
            double soak = Soak(hp, c.OverheatCapacity, c.OverheatCapacityFor(h.LargestGridBlocks));
            return soak / h.Total;
        }

        /// <summary><see cref="HullFraction"/> of one prefab; 0 when the catalogue cannot say.</summary>
        public static double PrefabFraction(NeShieldsConfig c, IPrefabCatalogue cat, string prefabId)
        {
            var ic = cat as IHullIntegrityCatalogue;
            HullIntegrity h;
            if (c == null || ic == null || string.IsNullOrEmpty(prefabId) || !ic.TryHullIntegrity(prefabId, out h)) return 0;
            return HullFraction(c, h);
        }

        /// <summary>The fraction for a set of hulls, weighted by each hull's catalogue DPS, since the pool it
        /// scales is DPS. 0 for an unarmed set.</summary>
        public static double FleetFraction(NeShieldsConfig c, IPrefabCatalogue cat, IList<string> hulls)
        {
            if (c == null || cat == null || hulls == null) return 0;
            double dps = 0, weighted = 0;
            for (int i = 0; i < hulls.Count; i++)
            {
                double d = ShipPool.TotalDps(cat.WeaponBands(hulls[i]));
                if (d <= 0) continue;
                dps += d;
                weighted += d * PrefabFraction(c, cat, hulls[i]);
            }
            return dps > 0 ? weighted / dps : 0;
        }

        /// <summary>Whether the mod shields <paramref name="faction"/>'s grids: NPC shields on, an NPC
        /// faction (not a player faction), not excluded by tag.</summary>
        public static bool Shields(NeShieldsConfig c, FactionState faction)
        {
            if (c == null || !c.NpcShieldsEnabled || faction == null || faction.IsPlayerFaction) return false;
            foreach (string tag in c.ExcludedTags)
                if (tag == faction.Tag) return false;
            return true;
        }

        /// <summary>The shield pool a side of <paramref name="capacity"/> brings when its hulls soak
        /// <paramref name="fraction"/>: scaled by the NPC shield chance, an expected value when it is below 1.</summary>
        /// <summary>A side's shield pool as a share of its duel capacity: each hull's pool (its DPS x its soak
        /// share x the chance) when <paramref name="owner"/> is shielded, plus the station's when
        /// <paramref name="station"/> brings a flat floor and <paramref name="stationOwner"/> is shielded, over
        /// the hulls' DPS plus the station's DPS and floor. The share the commit gates scale a side's DPS by,
        /// so they price the pools <c>PendingFleetResolver.ShieldsFor</c> gives the duel.</summary>
        public static double SideFraction(NeShieldsConfig c, IPrefabCatalogue cat, IList<string> hulls,
            FactionState owner, SpatialNode station, long stationFlat, FactionState stationOwner)
        {
            if (c == null || !c.NpcShieldsEnabled || cat == null) return 0;
            double capacity = 0, pool = 0;
            bool hullsShielded = Shields(c, owner);
            if (hulls != null)
                for (int i = 0; i < hulls.Count; i++)
                {
                    double d = ShipPool.TotalDps(cat.WeaponBands(hulls[i]));
                    if (d <= 0) continue;
                    capacity += d;
                    if (hullsShielded) pool += Pool(c, d, PrefabFraction(c, cat, hulls[i]));
                }
            if (station != null)
            {
                double s = ShipPool.TotalDps(station.StationWeapons) + stationFlat;
                capacity += s;
                if (stationFlat > 0 && Shields(c, stationOwner))
                    pool += Pool(c, s, PrefabFraction(c, cat, station.StationPrefabId));
            }
            return capacity > 0 ? pool / capacity : 0;
        }

        public static double Pool(NeShieldsConfig c, double capacity, double fraction)
        {
            if (c == null || capacity <= 0 || fraction <= 0) return 0;
            return capacity * fraction * c.EffectiveChance;
        }
    }

    /// <summary>Each side's shield left in a duel, spent before its capacity. The duel lowers these in place,
    /// so a fight fought in segments carries what is left from one to the next.</summary>
    public sealed class DuelShields
    {
        public double Attacker;
        public double Defender;
        public bool Any { get { return Attacker > 0 || Defender > 0; } }
    }
}
