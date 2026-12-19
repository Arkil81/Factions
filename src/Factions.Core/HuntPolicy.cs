using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Raiders pick on fleets first and attack a node only where they can win there
    /// (docs/fleet-doctrine-plan.md, slice 4, FAC-617). This class holds the node half: who counts as a
    /// hunter, the cooldown between its node raids, and the defender's guard response priced into
    /// nomination.
    ///
    /// <para><b>Why the response matters here.</b> <see cref="RaidReach.CanContest"/> weighs only the
    /// node's own defence; the dispatch gate adds the hulls the owner's other nodes would sail in
    /// (<see cref="FleetManager.ProjectedGuardResponse"/>). On production on 2026-12-06, SPRT's 72
    /// refusals met a median defence of 2.47M DPS, of which the response was 2.30M; its squadron beat
    /// the node's own defence in 65 of them. A hunter's nomination therefore prices the response
    /// too, through <see cref="GuardResponseCache"/>.</para>
    /// </summary>
    public static class HuntPolicy
    {
        /// <summary>Whether <paramref name="s"/> hunts fleets: an NPC faction whose personality carries
        /// <see cref="Traits.HuntsFleets"/>, while <see cref="FeatureSwitch.FleetHunts"/> is on.</summary>
        public static bool IsHunter(FactionState s)
        {
            if (s == null || s.IsPlayerFaction) return false;
            if (!Personalities.HuntsFleets(s.PersonalityId)) return false;
            return FeatureSwitch.IsOn(FeatureSwitch.FleetHunts);
        }

        /// <summary>Whether a hunter's last node raid is within
        /// <see cref="FactionTuning.HunterNodeRaidCooldownHours"/>: one still in flight, or one fought
        /// (an attacking <see cref="FightRecord"/> on a node) inside the window. A raid on a player site
        /// is not a node raid.</summary>
        public static bool InNodeRaidCooldown(FactionState s, DateTime nowUtc, FactionTuning t)
        {
            if (s == null || t == null || t.HunterNodeRaidCooldownHours <= 0) return false;
            for (int i = 0; i < s.PendingFleets.Count; i++)
            {
                PendingFleetAction f = s.PendingFleets[i];
                if (!IsNodeOffensive(f.Kind) || f.IsHunting) continue;
                if (string.IsNullOrEmpty(f.TargetNodeId) || !string.IsNullOrEmpty(f.TargetSiteId)) continue;
                return true;
            }
            DateTime since = nowUtc.AddHours(-t.HunterNodeRaidCooldownHours);
            for (int i = 0; i < s.Fights.Count; i++)
            {
                FightRecord r = s.Fights[i];
                if (r.Attacking && r.NodeId != null && r.Utc >= since) return true;
            }
            return false;
        }

        /// <summary>Whether a hunt commits on prey <paramref name="convoyVerdict"/> measured against the
        /// hunter (<see cref="PendingFleetResolver.ClassifyConvoy"/>: the prey's DPS over the hunter's).
        /// An opportunist robs only prey it outguns (<c>weaker</c>, which is robbed without a duel); a
        /// terror campaign's hunt (FAC-617 slice 4c, <paramref name="atParity"/>) also takes prey at
        /// duel parity (<c>equal</c>, which the convoy encounter settles with a duel). Prey that
        /// outguns the hunter (<c>stronger</c>) is never hunted.</summary>
        public static bool Commits(string convoyVerdict, bool atParity)
        {
            if (convoyVerdict == "weaker") return true;
            return atParity && convoyVerdict == "equal";
        }

        /// <summary>The least hunter DPS that <see cref="Commits"/> on prey of <paramref name="preyDps"/>;
        /// infinity when none does. Searched from the parity bound up. Provenance: FAC-702.</summary>
        public static double CommitDps(double preyDps, bool atParity, FactionTuning tuning)
        {
            if (tuning == null) return double.PositiveInfinity;
            double from = Math.Max(1.0, tuning.ConvoyEqualBandUpper > 0 ? preyDps / tuning.ConvoyEqualBandUpper : preyDps);
            return CombatStrength.LeastAdmittedDps(
                h => Commits(PendingFleetResolver.ClassifyConvoy(preyDps, h, tuning), atParity), from);
        }

        /// <summary>The least hunter DPS that takes prey of <paramref name="preyDps"/> without a fight: the prey
        /// classed <c>weaker</c>, which the convoy encounter robs with no duel and so no hunter hull lost. The
        /// hunt's least-loss strength, and a no-loss one since no duel is fought; for an opportunist it is also the commit bar. Provenance: FAC-702.</summary>
        public static double LeastLossDps(double preyDps, FactionTuning tuning)
        {
            return CommitDps(preyDps, false, tuning);
        }

        /// <summary>Whether <paramref name="objective"/> under <paramref name="focus"/> is a terror
        /// campaign that hunts before it raids nodes (FAC-617 slice 4c): the antagonist's own
        /// (<see cref="CampaignCause.Terror"/>), brain-issued, on a hunter.</summary>
        public static bool TerrorHunts(FactionState s, CampaignFocus focus, CampaignObjective objective)
        {
            if (focus == null || objective == null || focus.PlayerIssued) return false;
            if (objective.Kind != CampaignObjectiveKind.Terrorise || objective.Cause != CampaignCause.Terror) return false;
            return IsHunter(s);
        }

        /// <summary>Whether <paramref name="f"/> is a hunt still after its prey: flying to its meeting
        /// point or holding its ambush, not turned home and not on its way back. A live hunt is the
        /// claim on its prey and counts against <see cref="FactionTuning.HuntMaxConcurrent"/>.</summary>
        public static bool IsLiveHunt(PendingFleetAction f)
        {
            return f.IsHunting && !f.Resolved && !f.Intercepted && f.RetreatReason == null
                   && f.CurrentStopKind != FleetStopKind.Return;
        }

        /// <summary>The claim key of a prey fleet: owner and id, because a fleet id is unique only
        /// within its owner's roster.</summary>
        public static string PreyKey(string ownerTag, string fleetId)
        {
            return (ownerTag ?? "") + ":" + (fleetId ?? "");
        }

        /// <summary>Whether <paramref name="hunter"/> may hunt <paramref name="owner"/>'s carriers: an NPC
        /// faction it stands hostile to, with no pact, truce or open proposal -- the owner gates of
        /// <see cref="TerrorCampaigns.IsRaidable"/>. A player faction's fleets are never prey here.</summary>
        public static bool IsPreyOwner(FactionState hunter, FactionState owner, FactionTuning t, DateTime nowUtc)
        {
            if (hunter == null || owner == null || t == null) return false;
            if (owner.IsPlayerFaction || owner.Tag == null || owner.Tag == hunter.Tag) return false;
            if (owner.Tag == NeutralFaction.Tag) return false;
            if (hunter.RelationTo(owner.Tag) >= t.HostileRelationThreshold) return false;
            if (Diplomacy.InPactWith(hunter, owner.Tag)) return false;
            if (Diplomacy.UnderTruce(hunter, owner.Tag, nowUtc)) return false;
            if (hunter.Proposals.ContainsKey(owner.Tag)) return false;
            return true;
        }

        /// <summary>Whether a hunt against <paramref name="ownerTag"/> was committed inside
        /// <see cref="FactionTuning.HuntOwnerCooldownMinutes"/>.</summary>
        public static bool InOwnerCooldown(FactionState hunter, string ownerTag, DateTime nowUtc, FactionTuning t)
        {
            DateTime last;
            if (hunter == null || ownerTag == null || t == null || t.HuntOwnerCooldownMinutes <= 0) return false;
            return hunter.HuntOwnerStamps.TryGetValue(ownerTag, out last)
                   && (nowUtc - last).TotalMinutes < t.HuntOwnerCooldownMinutes;
        }

        /// <summary>Stamps a hunt committed against <paramref name="ownerTag"/>, dropping stamps whose
        /// cooldown has lapsed so the persisted map stays small.</summary>
        public static void StampOwner(FactionState hunter, string ownerTag, DateTime nowUtc, FactionTuning t)
        {
            if (hunter == null || ownerTag == null || t == null) return;
            if (hunter.HuntOwnerStamps.Count > 0)
            {
                List<string> stale = null;
                foreach (KeyValuePair<string, DateTime> kv in hunter.HuntOwnerStamps)
                    if ((nowUtc - kv.Value).TotalMinutes >= t.HuntOwnerCooldownMinutes)
                        (stale ?? (stale = new List<string>())).Add(kv.Key);
                if (stale != null) foreach (string k in stale) hunter.HuntOwnerStamps.Remove(k);
            }
            hunter.HuntOwnerStamps[ownerTag] = nowUtc;
        }

        private static bool IsNodeOffensive(ActionKind k)
        {
            return k == ActionKind.Raid || k == ActionKind.Retaliate || k == ActionKind.Conquer;
        }

        /// <summary>
        /// The guard response a node's owner would sail onto it, as weapon bands, priced once per owner
        /// and region within one think. <see cref="FleetManager.ProjectedGuardResponse"/> walks the
        /// owner's whole estate per target; nodes of one region share its geometry closely enough for
        /// a nomination filter, and the dispatch gate still prices the exact node. A node in no region
        /// is priced on its own.
        ///
        /// <para>For an NPC hunter (<paramref name="hunter"/> in the constructor) the response is what it and its
        /// pact partners have met defending the owner (<see cref="PartnerGuardMemory.ExpectedResponse(FactionState, IList{FactionState}, SpatialNode, DateTime, FactionTuning, List{string})"/>),
        /// with partners read from <see cref="WorldModel.TransitStates"/> where the host has set them; an
        /// unknown response prices as none here, and the dispatch gate sends a probe. Without a hunter, or for a
        /// player's, the owner's estate as before (FAC-696).</para>
        /// </summary>
        public sealed class GuardResponseCache
        {
            private readonly IWorldView _world;
            private readonly FactionTuning _t;
            private readonly Dictionary<string, Dictionary<NodeRegion, List<WeaponBand>>> _byOwner =
                new Dictionary<string, Dictionary<NodeRegion, List<WeaponBand>>>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<WeaponBand>> _byNode =
                new Dictionary<string, List<WeaponBand>>(StringComparer.Ordinal);

            private readonly FactionState _hunter;

            public GuardResponseCache(IWorldView world, FactionTuning t, FactionState hunter = null)
            {
                _world = world;
                _t = t;
                _hunter = hunter;
            }

            /// <summary>The response bands for <paramref name="target"/>; empty, never null.</summary>
            public List<WeaponBand> BandsFor(SpatialNode target)
            {
                if (target == null || string.IsNullOrEmpty(target.OwnerFactionTag) || _world == null || _t == null)
                    return new List<WeaponBand>();
                NodeRegion region = NodeRegion.Of(target);
                List<WeaponBand> bands;
                if (region.IsNone)
                {
                    if (!_byNode.TryGetValue(target.Id, out bands)) _byNode[target.Id] = bands = Price(target);
                    return bands;
                }
                Dictionary<NodeRegion, List<WeaponBand>> regions;
                if (!_byOwner.TryGetValue(target.OwnerFactionTag, out regions))
                    _byOwner[target.OwnerFactionTag] = regions = new Dictionary<NodeRegion, List<WeaponBand>>();
                if (!regions.TryGetValue(region, out bands)) regions[region] = bands = Price(target);
                return bands;
            }

            private List<WeaponBand> Price(SpatialNode target)
            {
                var bands = new List<WeaponBand>();
                List<string> hulls = _hunter != null && !_hunter.IsPlayerFaction
                    ? PartnerGuardMemory.ExpectedResponse(_hunter, (_world as WorldModel)?.TransitStates, target, _world.UtcNow, _t)
                    : FleetManager.ProjectedGuardResponse(_world, _t, target, null);
                for (int i = 0; i < hulls.Count; i++)
                    bands.AddRange(ShipPool.ConvoyWeaponBands(_world.PrefabCatalogue, hulls[i], 1));
                return bands;
            }
        }
    }
}
