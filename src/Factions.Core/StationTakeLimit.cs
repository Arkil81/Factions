using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>One change of hands by force between a player faction and an NPC, on the player's ledger
    /// (<see cref="FactionState.StationTakes"/>).</summary>
    public struct StationTake
    {
        public DateTime Utc;
        public string NodeId;
        /// <summary>The NPC on the other side.</summary>
        public string OtherTag;
        /// <summary>True: the player took the node from the NPC. False: an NPC took or destroyed one of the
        /// player's.</summary>
        public bool ByPlayer;
    }

    /// <summary>A node taken by force, waiting for <see cref="StationTakeLimit.Absorb"/> to put it on the
    /// player's ledger (<see cref="WorldModel.PendingCaptures"/>).</summary>
    public struct NodeCapture
    {
        public DateTime Utc;
        public string NodeId;
        public string TakerTag;
        public string VictimTag;
        /// <summary>The node went to abandoned ground (hold driven to zero under attack), not to the taker.</summary>
        public bool Destroyed;
    }

    /// <summary>
    /// The station limit (operator, 2026-12-16): in any rolling
    /// <see cref="FactionTuning.NpcCaptureWindowMinutes"/>, NPC factions together may take from one player
    /// faction at most as many stations as that player took from NPCs in the same window, and always at
    /// least <see cref="FactionTuning.NpcCaptureFloor"/>. Only captures are limited; raids go on.
    ///
    /// <para><b>What counts as a take.</b> A Conquer that captures (<see cref="WorldModel.Conquer"/>) and a
    /// node whose hold an NPC attack drove to zero, which goes to abandoned ground
    /// (<see cref="WorldModel.DecayInfluence"/>): the station is lost to the attack either way, so a
    /// destruction counts and is limited like a capture. Abandonment the player chose, insolvency, decay
    /// with no attack standing, and a defection (<c>Shocks</c>) are not takes. A player's capture by siege
    /// or Conquer counts toward its allowance.</para>
    ///
    /// <para><b>Overshoot.</b> A Conquer is refused at dispatch when the takes in the window plus the NPC
    /// Conquers already flying at that player reach the allowance (<see cref="NodeRaidGuard"/>,
    /// <c>capture_limit</c>), and the capture itself is checked again at resolution, after every earlier
    /// capture is on the ledger. A Conquer that arrives with the limit spent strips the node as a raid does
    /// and does not take it; a node at zero hold under such an attack stays with its owner at
    /// <see cref="FactionTuning.NpcCaptureHeldHold"/>.</para>
    ///
    /// <para>The ledger is on the player's state and persisted; it survives a restart.</para>
    /// </summary>
    public static class StationTakeLimit
    {
        public const int Cap = 256;

        /// <summary>Moves <see cref="WorldModel.PendingCaptures"/> onto the player ledgers, and opens a
        /// node a player took from an NPC to that NPC's retake (<see cref="SpatialNode.RetakeBy"/>). Each take
        /// is written as <c>STATION_TAKE</c> with the ledger after it (<see cref="Describe"/>): the line the
        /// station limit and the retake are judged by on a server where debug traces are off.</summary>
        public static void Absorb(WorldModel world, IList<FactionState> states, FactionTuning t)
        {
            if (world == null || world.PendingCaptures.Count == 0) return;
            if (states == null) return;
            foreach (NodeCapture c in world.PendingCaptures)
            {
                FactionState taker = Find(states, c.TakerTag), victim = Find(states, c.VictimTag);
                // A faction that lost a node knows it did, and to whom: it stops being its own, so without
                // this the loser's next look at it is whatever its sensors happen to sweep (FAC-696).
                SpatialNode lost;
                if (victim != null && victim.Knowledge != null && c.NodeId != null
                    && world.Graph.Nodes.TryGetValue(c.NodeId, out lost))
                {
                    // And what it had parked there, which stays with the node and is now the taker's: its own ships,
                    // so it knows them at Armament.
                    double had = world.PrefabCatalogue != null ? CombatStrength.OfNodeDefence(lost, world.PrefabCatalogue, t) : 0;
                    if (had > 0)
                        victim.Knowledge.Touch(lost, world.UtcNow, IntelTier.Armament, NodeStage.None, IntelGrade.StaleAfter(t),
                            new DefenceReading { Band = NodeDefence.Band(had, lost, t), Dps = (float)had });
                    else
                        victim.Knowledge.Touch(lost, world.UtcNow);
                }
                if (taker == null || victim == null || c.VictimTag == NeutralFaction.Tag) continue;
                if (victim.IsPlayerFaction && !taker.IsPlayerFaction)
                {
                    Add(victim, new StationTake { Utc = c.Utc, NodeId = c.NodeId, OtherTag = taker.Tag, ByPlayer = false }, c.Utc, t);
                    world.DeferLine("STATION_TAKE " + victim.Tag + " node=" + c.NodeId + " by=" + taker.Tag
                        + " destroyed=" + (c.Destroyed ? "1" : "0") + " " + Describe(victim, world.UtcNow, t));
                }
                else if (taker.IsPlayerFaction && !victim.IsPlayerFaction)
                {
                    Add(taker, new StationTake { Utc = c.Utc, NodeId = c.NodeId, OtherTag = victim.Tag, ByPlayer = true }, c.Utc, t);
                    SpatialNode n = null;
                    if (!c.Destroyed && c.NodeId != null && world.Graph.Nodes.TryGetValue(c.NodeId, out n)
                        && n.OwnerFactionTag == taker.Tag)
                        n.RetakeBy = victim.Tag;
                    world.DeferLine("STATION_TAKE " + taker.Tag + " node=" + c.NodeId + " from=" + victim.Tag
                        + " destroyed=" + (c.Destroyed ? "1" : "0")
                        + " retake_by=" + (n != null && n.RetakeBy == victim.Tag ? victim.Tag : "none")
                        + " " + Describe(taker, world.UtcNow, t));
                }
            }
            world.PendingCaptures.Clear();
        }

        private static void Add(FactionState player, StationTake take, DateTime nowUtc, FactionTuning t)
        {
            Prune(player, nowUtc, t);
            player.StationTakes.Add(take);
            if (player.StationTakes.Count > Cap) player.StationTakes.RemoveRange(0, player.StationTakes.Count - Cap);
        }

        public static void Prune(FactionState player, DateTime nowUtc, FactionTuning t)
        {
            if (player == null || t == null || t.NpcCaptureWindowMinutes <= 0) return;
            DateTime since = nowUtc.AddMinutes(-t.NpcCaptureWindowMinutes);
            player.StationTakes.RemoveAll(s => s.Utc < since);
        }

        /// <summary>Stations the player took from NPCs, and NPCs took from it, inside the window.</summary>
        public static void Count(FactionState player, DateTime nowUtc, FactionTuning t, out int byPlayer, out int byNpcs)
        {
            byPlayer = 0; byNpcs = 0;
            if (player == null || t == null) return;
            DateTime since = nowUtc.AddMinutes(-t.NpcCaptureWindowMinutes);
            foreach (StationTake s in player.StationTakes)
            {
                if (s.Utc < since) continue;
                if (s.ByPlayer) byPlayer++; else byNpcs++;
            }
        }

        /// <summary><c>max(NpcCaptureFloor, stations the player took from NPCs in the window)</c>.</summary>
        public static int Allowance(FactionState player, DateTime nowUtc, FactionTuning t)
        {
            int byPlayer, byNpcs;
            Count(player, nowUtc, t, out byPlayer, out byNpcs);
            return Math.Max(t != null ? t.NpcCaptureFloor : 1, byPlayer);
        }

        /// <summary>True when an NPC may take one more of <paramref name="player"/>'s stations now, with
        /// <paramref name="inFlight"/> NPC Conquers already flying at it. Always true for an NPC owner, with
        /// the window off, or for a player attacker.</summary>
        public static bool MayTake(WorldModel world, IList<FactionState> states, FactionState attacker,
                                   FactionState player, int inFlight, FactionTuning t)
        {
            return MayTake(world, states, attacker, player, inFlight, world != null ? world.UtcNow : default(DateTime), t);
        }

        /// <summary><see cref="MayTake(WorldModel, IList{FactionState}, FactionState, FactionState, int, FactionTuning)"/>
        /// at <paramref name="nowUtc"/>, for a caller without the world (pending captures not absorbed).</summary>
        public static bool MayTake(WorldModel world, IList<FactionState> states, FactionState attacker,
                                   FactionState player, int inFlight, DateTime nowUtc, FactionTuning t)
        {
            if (attacker == null || player == null || t == null) return true;
            if (attacker.IsPlayerFaction || !player.IsPlayerFaction || t.NpcCaptureWindowMinutes <= 0) return true;
            Absorb(world, states, t);
            DateTime now = nowUtc;
            int byPlayer, byNpcs;
            Count(player, now, t, out byPlayer, out byNpcs);
            return byNpcs + inFlight < Math.Max(t.NpcCaptureFloor, byPlayer);
        }

        /// <summary>NPC Conquers flying at <paramref name="playerTag"/>'s nodes, unresolved.</summary>
        public static int ConquersInFlight(string playerTag, IList<FactionState> states)
        {
            int n = 0;
            if (states == null || playerTag == null) return 0;
            foreach (FactionState s in states)
            {
                if (s == null || s.IsPlayerFaction || s.Tag == playerTag) continue;
                foreach (PendingFleetAction f in s.PendingFleets)
                    if (!f.Resolved && !f.Intercepted && f.Kind == ActionKind.Conquer && f.TargetSiteId == null
                        && string.Equals(f.TargetTag, playerTag, StringComparison.Ordinal)) n++;
            }
            return n;
        }

        public static string Describe(FactionState player, DateTime nowUtc, FactionTuning t)
        {
            int byPlayer, byNpcs;
            Count(player, nowUtc, t, out byPlayer, out byNpcs);
            var inv = CultureInfo.InvariantCulture;
            return "taken=" + byNpcs.ToString(inv) + " allowance=" + Math.Max(t.NpcCaptureFloor, byPlayer).ToString(inv)
                + " playerTook=" + byPlayer.ToString(inv);
        }

        private static FactionState Find(IList<FactionState> states, string tag)
        {
            if (tag == null) return null;
            for (int i = 0; i < states.Count; i++)
                if (states[i] != null && states[i].Tag == tag) return states[i];
            return null;
        }
    }
}
