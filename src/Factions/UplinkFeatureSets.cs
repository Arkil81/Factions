using Factions.Wire;

namespace Factions
{
    /// <summary>
    /// Which feature bits each kind of server offers a linked client, and how a Nexus agent and the
    /// authority combine their grants for one client. SE-free, so the grant a relayed client ends up
    /// with is testable without a cluster.
    /// </summary>
    internal static class UplinkFeatureSets
    {
        /// <summary>Features an agent serves from its own process: properties of the world whose
        /// physics this server runs. The authority withholds these from a remote client, because the
        /// client's physics are not its physics.
        ///
        /// <para>Feature rock is among them: <c>AgentHands</c> runs a feature-rock materialiser
        /// over the authority's snapshot, so the rock a relayed client stands beside is spawned, and
        /// named to it, by the agent it is connected to (FAC-693).</para></summary>
        public const WireFeatures AgentLocal = WireFeatures.GridSpeed    // munition speed rides the same bit
                                             | WireFeatures.BlockPause    // the paused blocks are this server's entities
                                             | WireFeatures.TrafficVoice  // the listener's radio is this server's ship
                                             | WireFeatures.NodeSpawn     // the respawn is handled, and the character placed, here
                                             | WireFeatures.CrewOrders    // the seat and its crew are this server's
                                             | WireFeatures.CombatOutcome  // the authority's fights, told to this server's viewers
                                             | WireFeatures.DesignVersions // the scanned grid is this server's
                                             | WireFeatures.DockSupply     // the docked ship is this server's
                                             | WireFeatures.SuitGear       // the terminal and the buyer's character are this server's
                                             | WireFeatures.ShipAssets     // the terminal, the hull and grid storage are this server's
                                             | WireFeatures.Restoration    // the welded ship and the terminal are this server's
                                             | WireFeatures.WingCommand    // the antenna, the target and the locks are this server's
                                             | WireFeatures.StoreShips     // the store block and its offers are this server's
                                             | WireFeatures.FeatureRock    // the rock is materialised by this server
                                             | WireFeatures.FeatureRockPlans; // and so are the plans of its drilled rock

        /// <summary>Features the authority does not grant a remote client: exactly the agent-local
        /// ones, which the client's own server grants instead.
        ///
        /// <para>Diplomacy is not among them: its readout and the leader check take the caller's
        /// identity from <c>LinkedViewers</c>, which knows a relayed caller.</para>
        ///
        /// <para>Node inventory is not among them: the authority decides a relayed player's transfer
        /// from their agent's position report and its own node stock, and the agent moves the goods
        /// through the block (<c>PlayerNodeTransferManager</c>).</para>
        ///
        /// <para>Blueprint publish is not among them: an agent registers no handler for its kinds, so
        /// the begin frame and every chunk are forwarded as client messages, and
        /// <c>PlayerBlueprintPublishManager</c> takes the caller's identity from <c>LinkedViewers</c>
        /// and answers through <c>UplinkManager.Send</c>, which routes home.</para></summary>
        public const WireFeatures RemoteWithheld = AgentLocal;

        /// <summary>What an agent advertises to a client on its own server. Its local features, plus
        /// the relayable ones it grants at once so the client keeps its link while the authority is
        /// slow; the authority's answer then replaces everything but the local set
        /// (<see cref="MergeRelayed"/>).</summary>
        public const WireFeatures AgentServed = WireFeatures.Scanner
                                              | WireFeatures.Map
                                              | WireFeatures.Assets
                                              | WireFeatures.NodeDetail
                                              | WireFeatures.Events
                                              | WireFeatures.News
                                              | WireFeatures.StandingOrders
                                              | WireFeatures.Campaigns
                                              | WireFeatures.FactionDemand
                                              | WireFeatures.Signature
                                              | WireFeatures.Market
                                              | WireFeatures.Expand
                                              | WireFeatures.Build
                                              | WireFeatures.FleetDoctrine
                                              | WireFeatures.Rosters
                                              | WireFeatures.RosterFit
                                              | WireFeatures.RosterSwap
                                              | WireFeatures.RosterReport
                                              | WireFeatures.Tactics
                                              | WireFeatures.PlayerShelf
                                              | AgentLocal;

        /// <summary>The grant a server gives a client it serves directly
        /// (<paramref name="relayed"/> false) or one an agent relayed to it (true), from what it
        /// <paramref name="advertised"/>, less what the client's protocol cannot take.</summary>
        public static WireFeatures Grant(WireFeatures advertised, bool relayed, int protocol)
        {
            WireFeatures features = advertised;
            if (relayed) features &= ~RemoteWithheld;
            return features & ~FactionsWire.WithheldFeatures(protocol);
        }

        /// <summary>Agent: the one grant a relayed client holds once the authority has answered —
        /// the agent's local features from its own grant, everything else as the authority granted
        /// it.</summary>
        public static WireFeatures MergeRelayed(WireFeatures agentGranted, WireFeatures authorityGranted, int protocol)
        {
            return ((agentGranted & AgentLocal) | authorityGranted) & ~FactionsWire.WithheldFeatures(protocol);
        }
    }
}
