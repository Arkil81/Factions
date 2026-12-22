using System;
using System.Collections.Generic;
using Factions.Core;
using Sandbox.Definitions;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using VRage.Game.ModAPI;
using VRageMath;

namespace Factions
{
    /// <summary>Everything one request needs after it has been authorised. Built once per
    /// request; no field on it is taken from the client.</summary>
    public sealed class TerminalContext
    {
        public IMyPlayer Player;
        public long IdentityId;
        public MyIdentity Identity;
        public FactionState Faction;
        public MyCubeBlock Block;
        public SpatialNode Node;
    }

    /// <summary>
    /// The authorisation gates behind every Services Terminal surface: the owner's gate
    /// (<see cref="TryAuthorise"/>) for ship assets (<see cref="PlayerShipAssetsManager"/>) and
    /// station refit (<see cref="PlayerStationRefitManager"/>), and the customer's gate
    /// (<see cref="TryAuthoriseCustomer"/>) for refuel and rearm (<see cref="DockSupplyManager"/>).
    ///
    /// <para>The client sends an entity id and nothing else that matters. This resolves the sender's
    /// SteamID to an identity, that identity to an SE faction, that faction to a
    /// <see cref="FactionState"/> that must be a player faction, the entity id to a Services Terminal
    /// block, its grid to an SE station, and that station to a node this faction owns — and refuses
    /// with a reason at any step. A client-side hide is not a gate; this is.</para>
    ///
    /// <para>Shared rather than duplicated because the two surfaces must never disagree about who may
    /// act at a station: one of them scans a design, the other rebuilds the grid the first one
    /// scanned, and both are standing at the same block when they do it.</para>
    /// </summary>
    /// <summary>
    /// The nodes and factions a terminal gate reads, from whichever server holds them: the runtime's
    /// on a standalone server or the Nexus authority, the authority's snapshot on a Nexus agent
    /// (<see cref="FactionsPlugin.AgentTerminalWorld"/>). The block, the player and the distance are
    /// always this server's own.
    /// </summary>
    public sealed class TerminalWorld
    {
        public SpatialGraph Graph;
        /// <summary>The registered faction with this tag, or null.</summary>
        public Func<string, FactionState> FindFaction;
        /// <summary>Whether the owner of a node refuses this customer its store.</summary>
        public Func<long, string, StoreAccessDecision> Judge;

        public static TerminalWorld Of(FactionRuntime runtime)
        {
            if (runtime == null || runtime.World == null || runtime.World.Graph == null) return null;
            return new TerminalWorld
            {
                Graph = runtime.World.Graph,
                FindFaction = runtime.FindFaction,
                Judge = (identityId, ownerTag) => StoreRefusal.Judge(runtime, identityId, ownerTag),
            };
        }
    }

    /// <summary>A player allowed to read one store block's offers; see
    /// <see cref="TerminalAccess.TryAuthoriseStoreViewer"/>.</summary>
    public sealed class StoreViewer
    {
        public IMyPlayer Player;
        public long IdentityId;
        public Sandbox.Game.Entities.Blocks.MyStoreBlock Block;
        /// <summary>The SE station the store stands on; null for a player's store.</summary>
        public MyFactionStation Station;
        /// <summary>The Factions node for <see cref="Station"/>; null at a vanilla NPC station.</summary>
        public SpatialNode Node;
    }

    public static class TerminalAccess
    {
        /// <summary>
        /// Resolves and checks everything a request needs, from the sender's SteamID down. The
        /// terminal entity id is the only thing the client contributes and it is verified, not
        /// believed: the block has to exist, be a Services Terminal, stand on an SE station that is
        /// one of this brain's nodes, that node has to be owned by the caller's own player faction,
        /// and the caller has to be standing near it.
        /// </summary>
        public static bool TryAuthorise(FactionRuntime runtime, ulong steamId, long terminalEntityId,
            out TerminalContext ctx, out string refusal)
        {
            return TryAuthorise(TerminalWorld.Of(runtime), steamId, terminalEntityId, out ctx, out refusal);
        }

        /// <summary>As above, against either server's view of the nodes (<see cref="TerminalWorld"/>).</summary>
        public static bool TryAuthorise(TerminalWorld world, ulong steamId, long terminalEntityId,
            out TerminalContext ctx, out string refusal)
        {
            ctx = null;

            if (world == null || world.Graph == null
                || MySession.Static == null || MySession.Static.Factions == null)
            {
                refusal = "Factions is not ready on this server.";
                return false;
            }

            IMyPlayer player = OnlinePlayer(steamId);
            if (player == null || player.Identity == null)
            {
                refusal = "Could not identify you on this server.";
                return false;
            }
            long identityId = player.IdentityId;

            MyFaction seFaction = MySession.Static.Factions.GetPlayerFaction(identityId);
            FactionState faction = seFaction != null ? world.FindFaction(seFaction.Tag) : null;
            if (faction == null || !faction.IsPlayerFaction)
            {
                refusal = "Your faction is not registered with Factions yet.";
                return false;
            }

            MyCubeBlock block;
            if (!MyEntities.TryGetEntityById<MyCubeBlock>(terminalEntityId, out block, false)
                || block == null || block.MarkedForClose || !IsServicesTerminal(block))
            {
                refusal = "That is not a Services Terminal.";
                return false;
            }

            double reachM = Commands.PlayerCommandHelpers.NearbyRadiusKm * 1000.0;
            if (Vector3D.Distance(player.GetPosition(), block.PositionComp.GetPosition()) > reachM)
            {
                refusal = "You are too far from that terminal.";
                return false;
            }

            long stationId = block.CubeGrid != null
                ? StationIdOfGrid(block.CubeGrid.EntityId)
                : 0;
            SpatialNode node = stationId != 0 ? FindNodeByStation(world.Graph, stationId) : null;
            if (node == null)
            {
                refusal = "This station is not one of your faction's.";
                return false;
            }
            if (!string.Equals(node.OwnerFactionTag, faction.Tag, StringComparison.OrdinalIgnoreCase))
            {
                refusal = "This station belongs to " + OwnerLabel(node) + ", not to [" + faction.Tag + "].";
                return false;
            }

            ctx = new TerminalContext
            {
                Player = player,
                IdentityId = identityId,
                Identity = MySession.Static.Players.TryGetIdentity(identityId),
                Faction = faction,
                Block = block,
                Node = node,
            };
            refusal = null;
            return true;
        }

        /// <summary>
        /// The customer's gate, for the surfaces that sell rather than administer: refuel and
        /// rearm. Resolves the same player, block, distance and node as <see cref="TryAuthorise"/>,
        /// but the node may belong to any faction and the caller need not be in one — a station
        /// selling fuel sells it to whoever may use its terminal.
        ///
        /// <para>"May use" is vanilla's own rule, re-checked here because the client-side one is not
        /// a gate: <c>MyUseObjectServicesTerminal</c> opens the screen for a player whose relation
        /// to the block's owner is friendly, or when the block carries an <c>AnyoneCanUse</c>
        /// component that says so. A request from anyone else is refused.</para>
        ///
        /// <para><see cref="TerminalContext.Faction"/> is the caller's own registered faction when
        /// there is one and null otherwise; it is not the station's owner.</para>
        ///
        /// <para>A customer the owner will not trade with is refused here, with the reason, after the
        /// node is resolved: <see cref="StoreRefusal.Judge"/>, docs/diplomacy-plan.md rule 2. The
        /// refusal string is what the terminal shows, so this path sends no chat message.</para>
        /// </summary>
        public static bool TryAuthoriseCustomer(FactionRuntime runtime, ulong steamId, long terminalEntityId,
            out TerminalContext ctx, out string refusal)
        {
            return TryAuthoriseCustomer(TerminalWorld.Of(runtime), steamId, terminalEntityId, out ctx, out refusal);
        }

        /// <summary>As above, against either server's view of the nodes (<see cref="TerminalWorld"/>).</summary>
        public static bool TryAuthoriseCustomer(TerminalWorld world, ulong steamId, long terminalEntityId,
            out TerminalContext ctx, out string refusal)
        {
            ctx = null;

            if (world == null || world.Graph == null
                || MySession.Static == null || MySession.Static.Factions == null)
            {
                refusal = "Factions is not ready on this server.";
                return false;
            }

            IMyPlayer player = OnlinePlayer(steamId);
            if (player == null || player.Identity == null)
            {
                refusal = "Could not identify you on this server.";
                return false;
            }
            long identityId = player.IdentityId;

            MyCubeBlock block;
            if (!MyEntities.TryGetEntityById<MyCubeBlock>(terminalEntityId, out block, false)
                || block == null || block.MarkedForClose || !IsServicesTerminal(block))
            {
                refusal = "That is not a Services Terminal.";
                return false;
            }

            double reachM = Commands.PlayerCommandHelpers.NearbyRadiusKm * 1000.0;
            if (Vector3D.Distance(player.GetPosition(), block.PositionComp.GetPosition()) > reachM)
            {
                refusal = "You are too far from that terminal.";
                return false;
            }

            return TryServe(world, player, identityId, block, out ctx, out refusal);
        }

        /// <summary>How close a chat command has to be to the terminal or store it buys at.</summary>
        internal const double CounterReachM = 1000.0;

        /// <summary>The customer's gate for a chat command, which names no block: the nearest station
        /// within <see cref="CounterReachM"/>, at its Services Terminal, or at its store when it has none.
        /// Otherwise as <see cref="TryAuthoriseCustomer"/>. <see cref="TerminalContext.Player"/> is null.</summary>
        public static bool TryAuthoriseNearby(TerminalWorld world, long identityId, Vector3D position,
            out TerminalContext ctx, out string refusal)
        {
            ctx = null;
            if (world == null || world.Graph == null || MySession.Static == null || MySession.Static.Factions == null)
            {
                refusal = "Factions is not ready on this server.";
                return false;
            }
            MyCubeBlock counter = null;
            double best = CounterReachM;
            foreach (KeyValuePair<long, MyFaction> f in MySession.Static.Factions)
            {
                foreach (IMyFactionStation station in f.Value.Stations)
                {
                    MyCubeGrid grid;
                    if (station.StationEntityId == 0 || !MyEntities.TryGetEntityById<MyCubeGrid>(station.StationEntityId, out grid, false)
                        || grid == null || grid.MarkedForClose
                        || grid.PositionComp.WorldAABB.Distance(position) > CounterReachM) continue;
                    MyCubeBlock store = null, terminal = null;
                    foreach (MyCubeBlock b in grid.GetFatBlocks())
                    {
                        if (IsServicesTerminal(b)) { terminal = b; break; }
                        if (store == null && b is Sandbox.Game.Entities.Blocks.MyStoreBlock) store = b;
                    }
                    MyCubeBlock block = terminal ?? store;
                    if (block == null) continue;
                    double d = Vector3D.Distance(position, block.PositionComp.GetPosition());
                    if (d <= best) { best = d; counter = block; }
                }
            }
            if (counter == null)
            {
                refusal = "You need to be at a station for that, within " + CounterReachM.ToString("0") + " m of its store or Services Terminal.";
                return false;
            }
            return TryServe(world, null, identityId, counter, out ctx, out refusal);
        }

        /// <summary>Whether the block's owner serves this customer, and the node it sells for.</summary>
        private static bool TryServe(TerminalWorld world, IMyPlayer player, long identityId, MyCubeBlock block,
            out TerminalContext ctx, out string refusal)
        {
            ctx = null;
            var asStore = block as Sandbox.Game.Entities.Blocks.MyStoreBlock;
            if (!MayUseBlock(block, identityId) && (asStore == null || !asStore.AnyoneCanUse))
            {
                refusal = "This station's owner does not serve you.";
                return false;
            }

            long stationId = block.CubeGrid != null
                ? StationIdOfGrid(block.CubeGrid.EntityId)
                : 0;
            SpatialNode node = stationId != 0 ? FindNodeByStation(world.Graph, stationId) : null;
            if (node == null || string.IsNullOrEmpty(node.OwnerFactionTag)
                || NeutralFaction.IsClaimable(node.OwnerFactionTag))
            {
                refusal = "This station has no stock to sell.";
                return false;
            }

            StoreAccessDecision bar = world.Judge(identityId, node.OwnerFactionTag);
            if (bar.Refused)
            {
                StoreRefusal.Trace("dock", node, identityId, bar);
                refusal = bar.Message + ".";
                return false;
            }

            MyFaction seFaction = MySession.Static.Factions.GetPlayerFaction(identityId);
            ctx = new TerminalContext
            {
                Player = player,
                IdentityId = identityId,
                Identity = MySession.Static.Players.TryGetIdentity(identityId),
                Faction = seFaction != null ? world.FindFaction(seFaction.Tag) : null,
                Block = block,
                Node = node,
            };
            refusal = null;
            return true;
        }

        /// <summary>
        /// The gate for reading a store block's grid offers, for the store's Ships tab. Any store
        /// block: a Factions node's, a vanilla NPC station's, or a player's, which sells no ships and
        /// so answers with an empty list. Checks the player, the distance, and vanilla's own access
        /// rule for the store (<c>MyStoreBlock.HasAccess</c>: friendly to the owner, anyone may use,
        /// or player access). At a Factions node the owner's refusal to trade applies too, as at the
        /// store's own Buy tab.
        /// </summary>
        public static bool TryAuthoriseStoreViewer(TerminalWorld world, ulong steamId, long storeBlockId,
            out StoreViewer viewer, out string refusal)
        {
            viewer = null;
            if (MySession.Static == null || MySession.Static.Factions == null)
            {
                refusal = "Factions is not ready on this server.";
                return false;
            }

            IMyPlayer player = OnlinePlayer(steamId);
            if (player == null || player.Identity == null)
            {
                refusal = "Could not identify you on this server.";
                return false;
            }
            long identityId = player.IdentityId;

            Sandbox.Game.Entities.Blocks.MyStoreBlock block;
            if (!MyEntities.TryGetEntityById<Sandbox.Game.Entities.Blocks.MyStoreBlock>(storeBlockId, out block, false)
                || block == null || block.MarkedForClose)
            {
                refusal = "That is not a store.";
                return false;
            }

            double reachM = Commands.PlayerCommandHelpers.NearbyRadiusKm * 1000.0;
            if (Vector3D.Distance(player.GetPosition(), block.PositionComp.GetPosition()) > reachM)
            {
                refusal = "You are too far from that store.";
                return false;
            }

            // A store block's AnyoneCanUse is its own property; MayUseBlock reads the component a
            // Services Terminal carries and a store block does not.
            if (!block.AnyoneCanUse && !MayUseBlock(block, identityId) && !block.HasPlayerAccess(identityId))
            {
                refusal = "This store's owner does not serve you.";
                return false;
            }

            MyFactionStation station = block.CubeGrid != null
                ? MySession.Static.Factions.GetStationByGridId(block.CubeGrid.EntityId) as MyFactionStation
                : null;
            SpatialNode node = station != null && world != null ? FindNodeByStation(world.Graph, station.Id) : null;
            if (node != null && world.Judge != null && !string.IsNullOrEmpty(node.OwnerFactionTag)
                && !NeutralFaction.IsClaimable(node.OwnerFactionTag))
            {
                StoreAccessDecision bar = world.Judge(identityId, node.OwnerFactionTag);
                if (bar.Refused)
                {
                    StoreRefusal.Trace("ships", node, identityId, bar);
                    refusal = bar.Message + ".";
                    return false;
                }
            }

            viewer = new StoreViewer
            {
                Player = player,
                IdentityId = identityId,
                Block = block,
                Station = station,
                Node = node,
            };
            refusal = null;
            return true;
        }

        /// <summary>Whether <paramref name="terminalEntityId"/> is a Services Terminal on a station
        /// Factions runs: an SE station that is a node with an owner other than the claimable
        /// neutral faction — the node <see cref="TryAuthoriseCustomer"/> sells from. At such a
        /// station the Repair tab is Restore's (<see cref="RestorationService"/>).</summary>
        public static bool IsFactionsStationTerminal(SpatialGraph graph, long terminalEntityId)
        {
            if (graph == null || MySession.Static == null || MySession.Static.Factions == null) return false;
            MyCubeBlock block;
            if (!MyEntities.TryGetEntityById<MyCubeBlock>(terminalEntityId, out block, false)
                || block == null || block.MarkedForClose || !IsServicesTerminal(block) || block.CubeGrid == null) return false;
            return IsFactionsStationGrid(graph, block.CubeGrid.EntityId);
        }

        /// <summary>As <see cref="IsFactionsStationTerminal"/>, for the station grid itself.</summary>
        public static bool IsFactionsStationGrid(FactionRuntime runtime, long stationGridEntityId)
        {
            return runtime != null && runtime.World != null && IsFactionsStationGrid(runtime.World.Graph, stationGridEntityId);
        }

        /// <summary>As above, over any server's graph: the runtime's, or a Nexus agent's snapshot.</summary>
        public static bool IsFactionsStationGrid(SpatialGraph graph, long stationGridEntityId)
        {
            if (graph == null || MySession.Static == null || MySession.Static.Factions == null) return false;
            long stationId = StationIdOfGrid(stationGridEntityId);
            SpatialNode node = stationId != 0 ? FindNodeByStation(graph, stationId) : null;
            return node != null && !string.IsNullOrEmpty(node.OwnerFactionTag) && !NeutralFaction.IsClaimable(node.OwnerFactionTag);
        }

        /// <summary>Vanilla's use test for a Services Terminal, minus the admin override (which is a
        /// client-side session flag the server does not hold per player).</summary>
        private static bool MayUseBlock(MyCubeBlock block, long identityId)
        {
            var functional = block as MyFunctionalBlock;
            if (functional == null) return false;
            if (VRage.Game.MyRelationsBetweenPlayerAndBlockExtensions.IsFriendly(
                    functional.GetUserRelationToOwner(identityId))) return true;
            Sandbox.ModAPI.IMyAccessAnyoneCanUse anyone;
            return functional.Components.TryGet<Sandbox.ModAPI.IMyAccessAnyoneCanUse>(out anyone)
                   && anyone != null && anyone.AnyoneCanUse;
        }

        internal static string OwnerLabel(SpatialNode node)
        {
            return string.IsNullOrEmpty(node.OwnerFactionTag) || NeutralFaction.IsClaimable(node.OwnerFactionTag)
                ? "nobody" : "[" + node.OwnerFactionTag + "]";
        }

        /// <summary>The vanilla Services Terminal block, by its own subtype. Deliberately a name
        /// test rather than a component test: the two service components a modded terminal might
        /// carry are not what makes this feature legitimate — standing on a station this faction
        /// owns is — and a name is the one thing a block of that definition always has.</summary>
        private static bool IsServicesTerminal(MyCubeBlock block)
        {
            MyCubeBlockDefinition def = block.BlockDefinition;
            return def != null
                && string.Equals(def.Id.SubtypeName, "ServicesTerminal", StringComparison.OrdinalIgnoreCase);
        }

        private static long StationIdOfGrid(long gridEntityId)
        {
            IMyFactionStation station = MySession.Static.Factions.GetStationByGridId(gridEntityId);
            return station != null ? station.Id : 0;
        }

        internal static SpatialNode FindNodeByStation(FactionRuntime runtime, long stationId)
        {
            return FindNodeByStation(runtime.World.Graph, stationId);
        }

        internal static SpatialNode FindNodeByStation(SpatialGraph graph, long stationId)
        {
            if (graph == null) return null;
            foreach (SpatialNode n in graph.Nodes.Values)
                if (n.StableStationId == stationId) return n;
            return null;
        }

        private static IMyPlayer OnlinePlayer(ulong steamId)
        {
            if (MySession.Static == null || MySession.Static.Players == null) return null;
            foreach (MyPlayer player in MySession.Static.Players.GetOnlinePlayers())
            {
                if (player == null || player.IsBot || player.Identity == null) continue;
                if (player.Id.SteamId == steamId) return player;
            }
            return null;
        }
    }
}
