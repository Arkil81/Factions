using System;

namespace Factions.Core
{
    /// <summary>
    /// The revanchism drive (operator, 2026-12-17): an NPC weights its target choice towards stations a player
    /// took from it, and less towards stations a player took from a pact partner. A weight added to a target's
    /// score where the grudge and seize boosts are added (<c>FactionBrain.AddRaids</c>, its retaliation pass,
    /// <c>AddConquers</c>, and <c>RankCampaignCandidates</c>, which orders the nodes a campaign attacks), never a
    /// filter: the target gates that drop a node no squadron could pass drop a retake the same way, so an
    /// unwinnable retake costs no other attack its place.
    ///
    /// <para><b>Memory.</b> <see cref="SpatialNode.RetakeBy"/>: set when a player's capture is absorbed onto its
    /// ledger, persisted, and cleared by every change of hands, so the grievance lasts exactly as long as the
    /// player holds the station and ends when it is retaken, abandoned, sold or lost to anyone else. The 24 h
    /// <see cref="FactionState.StationTakes"/> ledger is the station limit's and is not read here. Nothing about the
    /// limit, the active-war answer, or the retake grace exemption changes.</para>
    /// <para>Provenance: FAC-695.</para>
    /// </summary>
    public static class Revanchism
    {
        /// <summary><see cref="FactionTuning.RevanchismQualityBoost"/> when a player took <paramref name="n"/> from
        /// <paramref name="s"/>, <see cref="FactionTuning.RevanchismPartnerQualityBoost"/> when it took it from one
        /// of <paramref name="s"/>'s pact partners, else 0. Always 0 for a player faction.</summary>
        public static double QualityBoost(FactionState s, SpatialNode n, FactionTuning t)
        {
            if (s == null || n == null || t == null || s.IsPlayerFaction || string.IsNullOrEmpty(n.RetakeBy)) return 0;
            if (string.Equals(n.RetakeBy, s.Tag, StringComparison.Ordinal)) return Math.Max(0, t.RevanchismQualityBoost);
            if (s.PactWith.Contains(n.RetakeBy)) return Math.Max(0, t.RevanchismPartnerQualityBoost);
            return 0;
        }
    }
}
