using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>A capability upgrade a player faction has paid for and is waiting on, held on the
    /// station it is going into (<see cref="SpatialNode.PendingInstall"/>).</summary>
    public sealed class PendingInstall
    {
        public NodeCapabilityKind Capability;
        /// <summary>The level the capability reaches when this lands, not the level it is at.</summary>
        public int Level;
        /// <summary>The faction that paid for it — the node's owner when it started. A node held by
        /// anyone else when it falls due loses it.</summary>
        public string OwnerTag;
        public DateTime StartedUtc;
        public DateTime CompletesUtc;
        /// <summary>What it was charged when it started, for the lines written when it lands or is
        /// lost; nothing reads them back as a price.</summary>
        public long Credits;
        public long Parts;

        /// <summary>Whole seconds until it lands, never below 0.</summary>
        public long SecondsLeft(DateTime nowUtc)
        {
            double s = (CompletesUtc - nowUtc).TotalSeconds;
            return s <= 0 ? 0 : (long)Math.Ceiling(s);
        }
    }

    /// <summary>One install <see cref="PlayerInstalls.Advance"/> settled: landed, or lost with the
    /// station.</summary>
    public struct PlayerInstallEvent
    {
        public string NodeId;
        public PendingInstall Install;
        /// <summary>Null when it landed; otherwise why it was dropped: <c>owner</c> (the node changed
        /// hands), <c>station</c> (the node or its station is gone) or <c>dismantled</c> (the
        /// capability it builds on was removed or lowered while it ran).</summary>
        public string LostReason;
    }

    /// <summary>
    /// Timed station upgrades for player factions (docs/economy-territory.md, "Upgrades take time").
    ///
    /// <para><b>The rule.</b> Level L of a capability takes L × <see cref="FactionTuning.PlayerDevelopMinutesPerLevel"/>
    /// minutes, and a station runs one upgrade at a time: a second <c>develop</c> while one is running
    /// is refused (<see cref="DevelopStationResult.InstallInProgress"/>), not queued. A queue would
    /// have to hold its credits and parts for levels it has not reached, or charge them later against
    /// a gate that may no longer pass.</para>
    ///
    /// <para><b>Paid when it starts.</b> Credits and parts are taken by <see cref="Start"/>, once
    /// <see cref="DevelopStationValidator"/> has passed, so what the gate counted cannot be spent by
    /// something else in the meantime and the upgrade cannot fail when it falls due.</para>
    ///
    /// <para><b>Lost with the station, never refunded.</b> A station that changes hands, or loses its
    /// station, before the upgrade lands loses the upgrade and what was paid for it; the new owner
    /// gets nothing of it either. Checked by <see cref="Advance"/> rather than by every path that can
    /// move a node, so no capture, abandonment, insolvency shed or operator verb can miss it.</para>
    ///
    /// <para><b>Lost with the capability.</b> An upgrade whose capability is removed or lowered below
    /// the level it builds on while it runs is cancelled, the same way and for the same reason: landing
    /// sets the level outright, so it would otherwise install level N from nothing. Players have no
    /// dismantle verb; the removal comes from the brain's dismantle, the prototech sweep or an operator
    /// grant, and refusing those instead would leave a capability the sweep or the grant said to take
    /// away.</para>
    ///
    /// <para><b>Restarts.</b> The finish time is absolute and persisted, and the world clock is the
    /// wall clock, so an upgrade keeps counting while the server is down and lands on the first pass
    /// after boot if it fell due meanwhile.</para>
    ///
    /// <para>NPC factions never come here: the brain's Develop installs at once.</para>
    /// </summary>
    public static class PlayerInstalls
    {
        /// <summary>How long installing <paramref name="level"/> takes; zero when upgrades are
        /// instant.</summary>
        public static TimeSpan DurationFor(FactionTuning tuning, int level)
        {
            if (tuning == null || level < 1 || tuning.PlayerDevelopMinutesPerLevel <= 0) return TimeSpan.Zero;
            return TimeSpan.FromMinutes(tuning.PlayerDevelopMinutesPerLevel * level);
        }

        /// <summary>Charges one level of <paramref name="capability"/> at <paramref name="nodeId"/> —
        /// <paramref name="credits"/> and the install parts — and either installs it at once or starts
        /// the wait. The caller has run <see cref="DevelopStationValidator.Validate"/> and it returned
        /// <see cref="DevelopStationResult.Ok"/>. Returns the upgrade now under way, or null when it
        /// was installed at once (an NPC owner, or no install time configured).</summary>
        public static PendingInstall Start(WorldModel world, FactionTuning tuning, FactionState owner,
            string nodeId, NodeCapabilityKind capability, long credits, DateTime nowUtc, out long parts)
        {
            parts = 0;
            SpatialNode node;
            if (world == null || owner == null || string.IsNullOrEmpty(nodeId)
                || !world.Graph.Nodes.TryGetValue(nodeId, out node)) return null;

            world.Spend(owner.Tag, credits, MoneyCause.CapabilityDeveloped, nodeId);
            parts = InstallMaterials.Consume(world, tuning, owner.Tag, capability, nodeId);

            int level;
            node.Capabilities.TryGetValue(capability, out level);
            TimeSpan wait = owner.IsPlayerFaction ? DurationFor(tuning, level + 1) : TimeSpan.Zero;
            if (wait <= TimeSpan.Zero)
            {
                world.Develop(owner.Tag, nodeId, capability);
                return null;
            }

            var pending = new PendingInstall
            {
                Capability = capability,
                Level = level + 1,
                OwnerTag = node.OwnerFactionTag,
                StartedUtc = nowUtc,
                CompletesUtc = nowUtc + wait,
                Credits = credits,
                Parts = parts,
            };
            node.PendingInstall = pending;
            return pending;
        }

        /// <summary>The upgrade under way at <paramref name="node"/> for <paramref name="factionTag"/>,
        /// or null. One still sitting on a node someone else now holds is not theirs, and is about to
        /// be dropped.</summary>
        public static PendingInstall For(SpatialNode node, string factionTag)
        {
            if (node == null || node.PendingInstall == null || string.IsNullOrEmpty(factionTag)) return null;
            return string.Equals(node.PendingInstall.OwnerTag, factionTag, StringComparison.OrdinalIgnoreCase)
                ? node.PendingInstall : null;
        }

        /// <summary>Lands every upgrade that has fallen due and drops every one whose station changed
        /// hands or is gone, or whose capability was dismantled under it. Null when nothing settled, which is the usual case. O(nodes).
        ///
        /// <para>Landing sets the level to the one the upgrade was for rather than adding one, so an
        /// operator grant made while it was running cannot push the capability past its ceiling, and
        /// a pass that runs twice before a flush cannot add two.</para></summary>
        public static List<PlayerInstallEvent> Advance(WorldModel world, DateTime nowUtc)
        {
            if (world == null) return null;
            List<PlayerInstallEvent> settled = null;
            foreach (SpatialNode node in world.Graph.Nodes.Values)
            {
                PendingInstall p = node.PendingInstall;
                if (p == null) continue;
                int level;
                node.Capabilities.TryGetValue(p.Capability, out level);
                string lost = null;
                if (!string.Equals(node.OwnerFactionTag, p.OwnerTag, StringComparison.Ordinal)) lost = "owner";
                else if (node.StableStationId == 0) lost = "station";
                else if (level < p.Level - 1) lost = "dismantled";
                else if (nowUtc < p.CompletesUtc) continue;

                node.PendingInstall = null;
                if (lost == null && level < p.Level)
                    world.SetCapabilityLevel(p.OwnerTag, node.Id, p.Capability, p.Level);
                if (settled == null) settled = new List<PlayerInstallEvent>();
                settled.Add(new PlayerInstallEvent { NodeId = node.Id, Install = p, LostReason = lost });
            }
            return settled;
        }

        /// <summary>"Refinery level 3, 12 min left" — the chat form; the client words its own from
        /// the wire fields.</summary>
        public static string Describe(PendingInstall p, DateTime nowUtc)
        {
            if (p == null) return "";
            return p.Capability + " level " + p.Level + ", " + DescribeWait(p.SecondsLeft(nowUtc)) + " left";
        }

        /// <summary>"40 s", "12 min", "1 h 05 min", "2 d 3 h".</summary>
        public static string DescribeWait(long seconds)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            if (seconds < 60) return (seconds < 0 ? 0 : seconds).ToString(inv) + " s";
            long minutes = (seconds + 59) / 60;
            if (minutes < 60) return minutes.ToString(inv) + " min";
            if (minutes < 24 * 60) return (minutes / 60).ToString(inv) + " h " + (minutes % 60).ToString("00", inv) + " min";
            long hours = (minutes + 59) / 60;
            return (hours / 24).ToString(inv) + " d" + (hours % 24 > 0 ? " " + (hours % 24).ToString(inv) + " h" : "");
        }
    }
}
