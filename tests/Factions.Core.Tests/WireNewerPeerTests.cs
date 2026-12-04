using System;
using Factions.Wire;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Every wire round trip again, written as a peer one protocol newer would write it: each framed
    /// record carries fields this build does not know (<see cref="WireFrame.SimulatedNewerFields"/>).
    /// A reader that misplaces the next record, or refuses the payload, fails here and not in a
    /// player's session (FAC-587).
    /// </summary>
    public abstract class NewerPeerScope : IDisposable
    {
        /// <summary>An int, a string and a bool a newer writer might append.</summary>
        internal static readonly byte[] Tail = { 0x2A, 0, 0, 0, 3, (byte)'n', (byte)'e', (byte)'w', 1 };

        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class BlockPauseWireTests_FromANewerPeer : BlockPauseWireTests, IDisposable
    {
        public BlockPauseWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class CrewOrderWireTests_FromANewerPeer : CrewOrderWireTests, IDisposable
    {
        public CrewOrderWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class DiplomacyWireTests_FromANewerPeer : DiplomacyWireTests, IDisposable
    {
        public DiplomacyWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class DockSupplyWireTests_FromANewerPeer : DockSupplyWireTests, IDisposable
    {
        public DockSupplyWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class FactionsWireTests_FromANewerPeer : FactionsWireTests, IDisposable
    {
        public FactionsWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class MarketWireTests_FromANewerPeer : MarketWireTests, IDisposable
    {
        public MarketWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class NexusRelayWireTests_FromANewerPeer : NexusRelayWireTests, IDisposable
    {
        public NexusRelayWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class NodeSpawnWireTests_FromANewerPeer : NodeSpawnWireTests, IDisposable
    {
        public NodeSpawnWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class RestorationWireTests_FromANewerPeer : RestorationWireTests, IDisposable
    {
        public RestorationWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class TrafficCalloutTests_FromANewerPeer : TrafficCalloutTests, IDisposable
    {
        public TrafficCalloutTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class UiCampaignDoctrineOrderTests_FromANewerPeer : UiCampaignDoctrineOrderTests, IDisposable
    {
        public UiCampaignDoctrineOrderTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }

    public sealed class StoreShipsWireTests_FromANewerPeer : StoreShipsWireTests, IDisposable
    {
        public StoreShipsWireTests_FromANewerPeer() { WireFrame.SimulatedNewerFields = NewerPeerScope.Tail; }
        public void Dispose() { WireFrame.SimulatedNewerFields = null; }
    }
}
