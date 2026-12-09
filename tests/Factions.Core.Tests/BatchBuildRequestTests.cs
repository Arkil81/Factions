using System;
using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;
using FactionsUI;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-642: the count on a build request — on the wire, in the chat verb's words, and in
    /// the dialog's confirm. The queueing itself is pinned in <see cref="ShipyardManagerTests"/>.</summary>
    public class BatchBuildRequestTests
    {
        // ---- wire --------------------------------------------------------------------------------

        [Fact]
        public void BuildRequest_RoundTripsTheCount()
        {
            byte[] data = FactionsWire.WriteBuildRequest("N12", "Hauler_A", 7);
            string nodeId, prefabId;
            int count;
            Assert.True(FactionsWire.TryReadBuildRequest(data, out nodeId, out prefabId, out count));
            Assert.Equal("N12", nodeId);
            Assert.Equal("Hauler_A", prefabId);
            Assert.Equal(7, count);
        }

        /// <summary>An older client writes the node and the design and stops. The count is the last
        /// four bytes of a new payload, so cutting them off is exactly the old format.</summary>
        [Fact]
        public void BuildRequest_FromAnOlderClient_ReadsAsOne()
        {
            byte[] current = FactionsWire.WriteBuildRequest("N12", "Hauler_A", 7);
            byte[] old = new byte[current.Length - 4];
            Array.Copy(current, old, old.Length);

            string nodeId, prefabId;
            int count;
            Assert.True(FactionsWire.TryReadBuildRequest(old, out nodeId, out prefabId, out count));
            Assert.Equal("N12", nodeId);
            Assert.Equal("Hauler_A", prefabId);
            Assert.Equal(0, count);
            Assert.Equal(1, ShipyardManager.ClampBuildCount(count, 50));
        }

        /// <summary>An older server reads with the two-string overload and must still find the node
        /// and the design in a payload that carries a count.</summary>
        [Fact]
        public void BuildRequest_WithACount_StillReadsOnTheOldOverload()
        {
            byte[] data = FactionsWire.WriteBuildRequest("N12", "Hauler_A", 30);
            string nodeId, prefabId;
            Assert.True(FactionsWire.TryReadBuildRequest(data, out nodeId, out prefabId));
            Assert.Equal("N12", nodeId);
            Assert.Equal("Hauler_A", prefabId);
        }

        [Fact]
        public void BuildRequest_DefaultCountIsOne()
        {
            string nodeId, prefabId;
            int count;
            Assert.True(FactionsWire.TryReadBuildRequest(FactionsWire.WriteBuildRequest("N1", "X"),
                out nodeId, out prefabId, out count));
            Assert.Equal(1, count);
        }

        [Fact]
        public void BuildOptions_CarryTheCap_AndAnOlderServerReadsAsUnsaid()
        {
            var prefabs = new List<WireBuildPrefab> { new WireBuildPrefab { PrefabId = "Hauler_A", Roles = new[] { "Trade" } } };
            byte[] data = FactionsWire.WriteBuildOptions("N1", new[] { "Trade" }, prefabs, 50);

            string nodeId;
            List<string> roles;
            List<WireBuildPrefab> read;
            int max;
            Assert.True(FactionsWire.TryReadBuildOptions(data, out nodeId, out roles, out read, out max));
            Assert.Equal(50, max);
            Assert.Single(read);

            byte[] old = new byte[data.Length - 4];
            Array.Copy(data, old, old.Length);
            Assert.True(FactionsWire.TryReadBuildOptions(old, out nodeId, out roles, out read, out max));
            Assert.Equal(0, max);
            Assert.Equal("Hauler_A", read[0].PrefabId);

            // And a client built before the cap reads the new payload on its own overload.
            Assert.True(FactionsWire.TryReadBuildOptions(data, out nodeId, out roles, out read));
            Assert.Equal("Hauler_A", read[0].PrefabId);
        }

        [Fact]
        public void BuildOptions_EmptyList_StillCarriesTheCap()
        {
            byte[] data = FactionsWire.WriteBuildOptions("N1", new string[0], new List<WireBuildPrefab>(), 12);
            string nodeId;
            List<string> roles;
            List<WireBuildPrefab> read;
            int max;
            Assert.True(FactionsWire.TryReadBuildOptions(data, out nodeId, out roles, out read, out max));
            Assert.Empty(read);
            Assert.Equal(12, max);
        }

        // ---- chat words --------------------------------------------------------------------------

        private static readonly HashSet<string> Designs =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Hauler_A", "2077", "Trade_Hauler" };
        private static readonly HashSet<string> Nodes = new HashSet<string> { "N005", "N12" };

        private static PlayerBuildArgs Parse(string a1, string a2 = null, string a3 = null)
        {
            return PlayerBuildArgs.Parse(a1, a2, a3, Designs.Contains, Nodes.Contains);
        }

        [Fact]
        public void Parse_OneWord_IsTheDesignAtTheNearestYard()
        {
            PlayerBuildArgs a = Parse("Hauler_A");
            Assert.Equal(PlayerBuildArgsError.None, a.Error);
            Assert.Null(a.NodeId);
            Assert.Equal("Hauler_A", a.PrefabId);
            Assert.Equal(0, a.Count);
        }

        [Fact]
        public void Parse_NodeAndDesign_IsUnchanged()
        {
            PlayerBuildArgs a = Parse("N12", "Hauler_A");
            Assert.Equal(PlayerBuildArgsError.None, a.Error);
            Assert.Equal("N12", a.NodeId);
            Assert.Equal("Hauler_A", a.PrefabId);
            Assert.Equal(0, a.Count);
        }

        [Fact]
        public void Parse_DesignAndDigits_IsACountAtTheNearestYard()
        {
            PlayerBuildArgs a = Parse("Hauler_A", "30");
            Assert.Equal(PlayerBuildArgsError.None, a.Error);
            Assert.Null(a.NodeId);
            Assert.Equal("Hauler_A", a.PrefabId);
            Assert.Equal(30, a.Count);
        }

        [Fact]
        public void Parse_NodeDesignCount()
        {
            PlayerBuildArgs a = Parse("N12", "Hauler_A", "5");
            Assert.Equal(PlayerBuildArgsError.None, a.Error);
            Assert.Equal("N12", a.NodeId);
            Assert.Equal("Hauler_A", a.PrefabId);
            Assert.Equal(5, a.Count);
        }

        /// <summary>A design named in digits keeps meaning the design: two words are node and design,
        /// exactly as before the count existed.</summary>
        [Fact]
        public void Parse_ADesignNamedInDigits_IsNotACount()
        {
            PlayerBuildArgs a = Parse("N12", "2077");
            Assert.Equal(PlayerBuildArgsError.None, a.Error);
            Assert.Equal("N12", a.NodeId);
            Assert.Equal("2077", a.PrefabId);
            Assert.Equal(0, a.Count);

            PlayerBuildArgs b = Parse("N12", "2077", "3");
            Assert.Equal("2077", b.PrefabId);
            Assert.Equal(3, b.Count);
        }

        [Fact]
        public void Parse_AStationThenACount_NamesNoDesign()
        {
            Assert.Equal(PlayerBuildArgsError.NodeWithoutDesign, Parse("N005", "7").Error);
        }

        [Fact]
        public void Parse_RetiredRoleForms_AreRefused()
        {
            Assert.Equal(PlayerBuildArgsError.RetiredRole, Parse("Trade", "Hauler_A").Error);
            Assert.Equal(PlayerBuildArgsError.RetiredRole, Parse("N12", "Trade", "Hauler_A").Error);
            Assert.Equal(PlayerBuildArgsError.RetiredRole, Parse("N12", "Raid", "5").Error);
        }

        [Fact]
        public void Parse_ThirdWordThatIsNotACount_IsUsage()
        {
            Assert.Equal(PlayerBuildArgsError.Usage, Parse("N12", "Hauler_A", "lots").Error);
            Assert.Equal(PlayerBuildArgsError.Usage, Parse("N12", "Hauler_A", "-3").Error);
            Assert.Equal(PlayerBuildArgsError.Usage, Parse(null).Error);
        }

        [Fact]
        public void Parse_ZeroAndHugeCounts_AreCountsTheClampSettles()
        {
            PlayerBuildArgs zero = Parse("Hauler_A", "0");
            Assert.Equal(PlayerBuildArgsError.None, zero.Error);
            Assert.Equal(0, zero.Count);
            Assert.Equal(1, ShipyardManager.ClampBuildCount(zero.Count, 50));

            PlayerBuildArgs huge = Parse("Hauler_A", "99999999999999999999");
            Assert.Equal(PlayerBuildArgsError.None, huge.Error);
            Assert.Equal(int.MaxValue, huge.Count);
            Assert.Equal(50, ShipyardManager.ClampBuildCount(huge.Count, 50));
        }

        // ---- the dialog's confirm ----------------------------------------------------------------

        [Fact]
        public void QueueBody_OneCopy_IsUnchanged()
        {
            string body = ConfirmText.QueueBody("Hauler", "N1", 1200, true);
            Assert.Contains("Queue one", body);
            Assert.Contains("Built once: nothing rebuilds it", body);
            Assert.Equal(body, ConfirmText.QueueBody("Hauler", "N1", 1200, true, 1));
        }

        [Fact]
        public void QueueBody_ABatch_StatesTheCountAndTheTotal()
        {
            string body = ConfirmText.QueueBody("Hauler", "N1", 1200, true, 5);
            Assert.Contains("Queue 5 x", body);
            Assert.Contains("6,000 in all", body);
            Assert.Contains("build in turn", body);
            Assert.Contains("nothing rebuilds them", body);
        }
    }
}
