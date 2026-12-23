using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One withdrawable holding: a prefab a node has spare hulls of, and how many.</summary>
    public struct ShipAssetOffer
    {
        public string PrefabId;
        public int Count;
    }

    /// <summary>
    /// The two rules behind the Services Terminal's ship-asset surface: which of a node's hulls a
    /// player may take out, and which of a hull's cargo keys the node will take in.
    ///
    /// <para>Both are here rather than in the host for the reason <see cref="ServiceSettlement"/>
    /// gives: the host side is SE entity work with no offline harness, so the arithmetic is the part
    /// that can be pinned, and it is the part that does not live in the manager.</para>
    ///
    /// <para>Provenance: FAC-283.</para>
    /// </summary>
    public static class ShipAssetRules
    {
        /// <summary>Inventory-key prefixes a hull may bring into a node's stock. Deliberately the
        /// ones the node's own economy consumes — ore feeds refining, ingots feed assembly,
        /// components feed builds, seeds let a farm grow a crop its body does not. Anything else
        /// (ammunition, tools, bottles, a bare-subtype key) would land as a channel nothing draws
        /// down, so it refuses the send instead of quietly becoming stock that never moves.</summary>
        public static readonly string[] AcceptedCargoPrefixes = { "Ore:", "Ingot:", "Comp:", InventoryKeyMapper.SeedPrefix };

        /// <summary>The swappable core of Modular Powercore Batteries (Workshop 3622757513). Its key is a
        /// bare subtype: SE types it as a gas container. Provenance: FAC-732.</summary>
        public const string PowerCoreKey = "PowerCoreModule";

        /// <summary>Whether a key is a battery frame's power core.</summary>
        public static bool IsPowerCoreKey(string invKey)
        {
            return string.Equals(invKey, PowerCoreKey, StringComparison.Ordinal);
        }

        /// <summary>What the player is told once a withdrawn hull is in storage. The client starts the
        /// retrieval itself and replaces the pull instruction, which it finds at the end of the
        /// message (<c>ConfirmText.WithdrawLandedText</c>), so nothing may follow it.</summary>
        public static string WithdrawnMessage(string prefabId, string holder)
        {
            return prefabId + " is in storage at " + holder
                 + ". Its holds, reactors and guns are empty. Pull it to bring it here.";
        }

        /// <summary>Hulls of one prefab a node may hand over: stock less the copies a store listing
        /// has already claimed, floored at zero. Never negative even though the invariant on
        /// <see cref="SpatialNode.ListedForSale"/> says it cannot exceed stock — a floor here is one
        /// line, and a negative row on the wire would read as a debt the player could withdraw.</summary>
        public static int WithdrawableCount(int stock, int listed)
        {
            int spare = stock - (listed > 0 ? listed : 0);
            return spare > 0 ? spare : 0;
        }

        /// <summary>Whether vanilla's Deploy will accept a stored grid held <paramref name="distanceM"/>
        /// metres from the terminal pulling it, under the world's <c>GridStorageMaxDistance</c>
        /// (<paramref name="maxDistanceM"/>; zero or less is unlimited). The same squared comparison
        /// vanilla's retrieval and deploy checks make, so a withdrawal is refused up front rather than
        /// converted into a personal stored grid that Deploy then turns away.</summary>
        public static bool WithinStorageReach(double distanceM, double maxDistanceM)
        {
            if (maxDistanceM <= 0.0) return true;
            return distanceM * distanceM <= maxDistanceM * maxDistanceM;
        }

        /// <summary>The world settings vanilla's delayed retrieval reads
        /// (<c>MyGridsStorageSessionComponent.EnqueueOrder</c>, <c>GetExpeditePrice</c>). Plain
        /// numbers so the formula below runs without a session.</summary>
        public struct RetrievalSettings
        {
            public float MinMinutes;
            public float MinutesPerPcu;
            public float MinutesPerKm;
            public float TimeMultiplier;
            public float MaxMinutes;
            public float ExpediteCostPerSecond;
        }

        /// <summary>Vanilla's countdown for a delayed retrieval of a grid of <paramref name="pcu"/> PCU
        /// stored <paramref name="distanceKm"/> km from the terminal, in whole seconds:
        /// <c>clamp((min + perPcu*pcu + perKm*km) * multiplier, 0, max) * 60</c>. A multiplier of zero
        /// or less is vanilla's instant retrieval, 0 s. Provenance: FAC-575 (SVC-7).</summary>
        public static long RetrievalSeconds(RetrievalSettings s, int pcu, double distanceKm)
        {
            if (s.TimeMultiplier <= 0f) return 0;
            float km = (float)Math.Max(0.0, distanceKm);
            float minutes = (s.MinMinutes + s.MinutesPerPcu * Math.Max(0, pcu) + s.MinutesPerKm * km) * s.TimeMultiplier;
            if (minutes > s.MaxMinutes) minutes = s.MaxMinutes;
            if (minutes < 0f) minutes = 0f;
            return (long)(minutes * 60f);
        }

        /// <summary>How far outside a station's grids a stored grid's <c>StorageEntityPosition</c> may
        /// lie and still count as stored at that station. A grid stored by one of the station's own
        /// terminals sits on the grid (distance 0); a hull withdrawn from a node is filed at the
        /// node's position, which is the SE station's seed point and lies within a prefab's pivot
        /// offset of its grids.</summary>
        public const double SameStationToleranceM = 250.0;

        /// <summary>Whether a stored grid whose storage position is <paramref name="distanceToStationM"/>
        /// metres outside the pulling terminal's station grids was stored at that station. Such a pull
        /// is retrieved at once instead of through vanilla's countdown.</summary>
        public static bool IsStoredAtStation(double distanceToStationM)
        {
            return distanceToStationM >= 0.0 && distanceToStationM <= SameStationToleranceM;
        }

        /// <summary>The countdown a Factions station's terminal runs for a grid stored
        /// <paramref name="distanceKm"/> km away: zero when it was stored at this station
        /// (<paramref name="storedHere"/>), vanilla's <see cref="RetrievalSeconds(RetrievalSettings, int, double)"/>
        /// otherwise.</summary>
        public static long RetrievalSeconds(RetrievalSettings s, int pcu, double distanceKm, bool storedHere)
        {
            return storedHere ? 0 : RetrievalSeconds(s, pcu, distanceKm);
        }

        /// <summary>What vanilla's Expedite charges to skip a countdown of <paramref name="seconds"/>:
        /// <c>seconds * GridStorageExpediteCostPerSecond</c>, truncated. Zero for no countdown.</summary>
        public static long ExpediteCredits(RetrievalSettings s, long seconds)
        {
            if (seconds <= 0 || s.ExpediteCostPerSecond <= 0f) return 0;
            return (long)(seconds * s.ExpediteCostPerSecond);
        }

        /// <summary>Every prefab at one node with at least one hull spare, in the stock's own
        /// enumeration order.
        ///
        /// <para>The empty prefab id is skipped rather than reported as an anonymous row: it is the
        /// free-build marker, there is no prefab behind it, and nothing could be spawned from a
        /// withdrawal of one. <see cref="Factions.Core"/> has no other use for that key either — the
        /// node window names it "(free build)" for the same reason.</para></summary>
        public static List<ShipAssetOffer> WithdrawableAt(
            IDictionary<string, int> shipStock, IDictionary<string, int> listedForSale)
        {
            var offers = new List<ShipAssetOffer>();
            if (shipStock == null) return offers;

            foreach (KeyValuePair<string, int> pair in shipStock)
            {
                if (string.IsNullOrEmpty(pair.Key)) continue;
                int listed = 0;
                if (listedForSale != null) listedForSale.TryGetValue(pair.Key, out listed);
                int count = WithdrawableCount(pair.Value, listed);
                if (count <= 0) continue;
                offers.Add(new ShipAssetOffer { PrefabId = pair.Key, Count = count });
            }
            return offers;
        }

        /// <summary>Whether a cargo key may be credited to a node.</summary>
        public static bool IsAcceptedCargoKey(string invKey)
        {
            if (string.IsNullOrEmpty(invKey)) return false;
            if (IsPowerCoreKey(invKey)) return true;
            for (int i = 0; i < AcceptedCargoPrefixes.Length; i++)
                if (invKey.StartsWith(AcceptedCargoPrefixes[i], StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>
        /// Sorts a hull's cargo census into what the node will take and what refuses the send.
        ///
        /// <para>Gas is skipped silently rather than refused: a gas key names a tank's contents, not
        /// an item, and no player can unload one to get past a refusal. Everything else that
        /// <see cref="IsAcceptedCargoKey"/> turns down is named back to the player, who can empty it and retry —
        /// which is why the refusal carries keys rather than a count.</para>
        /// </summary>
        /// <param name="census">Inventory key -> units, unsummed and unordered.</param>
        /// <param name="accepted">Filled with the summed acceptable entries. Untouched entries are
        /// left as they were, so a caller may reuse a dictionary.</param>
        /// <param name="refusedKeys">Filled with the offending keys, ordinal-sorted and
        /// deduplicated, so a refusal message reads the same way twice.</param>
        /// <returns>True when nothing was refused and the send may proceed.</returns>
        public static bool FilterCargo(
            IEnumerable<KeyValuePair<string, long>> census,
            IDictionary<string, long> accepted,
            IList<string> refusedKeys)
        {
            if (census == null) return true;

            var refused = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, long> entry in census)
            {
                if (string.IsNullOrEmpty(entry.Key) || entry.Value <= 0) continue;
                if (InventoryKeyMapper.IsGasKey(entry.Key)) continue;

                if (!IsAcceptedCargoKey(entry.Key))
                {
                    if (seen.Add(entry.Key)) refused.Add(entry.Key);
                    continue;
                }
                if (accepted == null) continue;
                long cur;
                accepted.TryGetValue(entry.Key, out cur);
                accepted[entry.Key] = cur + entry.Value;
            }

            if (refused.Count == 0) return true;

            refused.Sort(StringComparer.Ordinal);
            if (refusedKeys != null)
                for (int i = 0; i < refused.Count; i++) refusedKeys.Add(refused[i]);
            return false;
        }
    }
}
