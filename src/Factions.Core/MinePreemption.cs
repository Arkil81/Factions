using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// A deposit's owner taking a slot from a foreign Mine trip.
    ///
    /// <para><b>When.</b> A deposit takes <see cref="FactionTuning.MineMaxMinersPerDeposit"/> trips at
    /// once, whoever sent them. In the last round of its catchment walk the owner may send a trip to
    /// its own full deposit when the deposit holds a foreign trip, and only when a hull actually
    /// flies (<c>OperationsManager.WalkMineCatchment</c>); that dispatch asks for one cut
    /// (<see cref="Request"/>). An owner with no hull to send evicts nobody, and an owner asks for no
    /// more cuts than there are foreign trips at the deposit.</para>
    ///
    /// <para><b>The cut.</b> The next arrivals pass (<see cref="Apply"/>) takes the foreign trip
    /// dwelling there that is furthest through its dwell, so the one cut loses the least. Its target
    /// shrinks to the share of the dwell it has done and its dwell ends now, so the ordinary Mine stop
    /// resolves it in the same pass: it loads what it extracted, pays the owner's fee on that, and
    /// flies home. A foreign trip still on its way is not cut; it dwells over the cap.</para>
    ///
    /// <para>Owned by Core so the sim and the host cut identically. The host sets
    /// <see cref="WorldModel.MinePreemptionOn"/> from its runtime switch; off, requests are dropped.</para>
    /// </summary>
    public static class MinePreemption
    {
        /// <summary>Queues one cut at <paramref name="depositId"/> for <paramref name="ownerTag"/>.</summary>
        public static void Request(WorldModel world, string depositId, string ownerTag)
        {
            if (world == null || depositId == null || ownerTag == null) return;
            world.PendingMinePreemptions.Add(new KeyValuePair<string, string>(depositId, ownerTag));
        }

        /// <summary>Carries out every queued cut and clears the queue. Returns how many trips were
        /// cut. Call before arrivals are collected, so a cut dwell resolves in the same pass.</summary>
        public static int Apply(IList<FactionState> states, WorldModel world, IList<string> log)
        {
            if (world == null) return 0;
            List<KeyValuePair<string, string>> requests = world.PendingMinePreemptions;
            if (requests.Count == 0) return 0;
            if (!world.MinePreemptionOn || states == null)
            {
                requests.Clear();
                return 0;
            }

            DateTime now = world.UtcNow;
            int cut = 0;
            foreach (KeyValuePair<string, string> request in requests)
            {
                int bestSi = -1, bestFi = -1;
                double bestRatio = -1;
                for (int si = 0; si < states.Count; si++)
                {
                    FactionState st = states[si];
                    if (st == null || string.Equals(st.Tag, request.Value, StringComparison.OrdinalIgnoreCase)) continue;
                    for (int fi = 0; fi < st.PendingFleets.Count; fi++)
                    {
                        PendingFleetAction f = st.PendingFleets[fi];
                        if (f.Kind != ActionKind.Mine || f.Resolved || f.Intercepted) continue;
                        if (f.CurrentStopKind != FleetStopKind.Mine || f.MineTargetLiters <= 0) continue;
                        if (!string.Equals(f.TargetNodeId, request.Key, StringComparison.Ordinal)) continue;
                        if (f.EstimatedArrivalUtc <= now) continue;
                        double ratio = f.CompletionRatio(now);
                        if (ratio > bestRatio)
                        {
                            bestRatio = ratio;
                            bestSi = si;
                            bestFi = fi;
                        }
                    }
                }
                if (bestSi < 0) continue;

                FactionState miner = states[bestSi];
                PendingFleetAction fleet = miner.PendingFleets[bestFi];
                double share = Math.Max(0, Math.Min(1, bestRatio));
                fleet.MineTargetLiters = Math.Floor(fleet.MineTargetLiters * share);
                fleet.EstimatedArrivalUtc = now;
                miner.PendingFleets[bestFi] = fleet;
                cut++;

                if (log != null)
                    log.Add("MINE_PREEMPTED " + fleet.LogId + " " + fleet.ActorTag + " @ " + request.Key
                            + " owner=" + request.Value
                            + " ratio=" + share.ToString("0.00", CultureInfo.InvariantCulture));
                world.RecordEvent(FactionEventKind.MinePreempted, fleet.ActorTag, request.Value, request.Key, 0);
            }
            requests.Clear();
            return cut;
        }
    }
}
