using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Covers <see cref="MachineSupplies"/>: a mod's answers read back, the load drawn for its
    /// machines, and that load going through a station's stock record here and on an agent.
    /// </summary>
    public class MachineSuppliesTests
    {
        private const string Nato = "NATO_25x184mm";
        private const string Uranium = "Ingot:Uranium";
        private const string Hydrogen = "Gas:Hydrogen";
        private static readonly DateTime T0 = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

        private static WorldModel World()
        {
            WorldModel w = TestSupport.World();
            w.Tuning.MunitionDrawMode = MunitionDrawModes.Draw;
            return w;
        }

        private static SpatialNode Station(WorldModel w, long uranium, long hydrogen)
        {
            SpatialNode n = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "N1");
            n.OwnerFactionTag = "RVN";
            n.StableStationId = 5;
            n.Inventory[Nato] = 100;
            if (uranium > 0) n.Inventory[Uranium] = uranium;
            if (hydrogen > 0) n.Inventory[Hydrogen] = hydrogen;
            return n;
        }

        private static long Stock(SpatialNode n, string key)
        {
            long have;
            return n.Inventory.TryGetValue(key, out have) ? have : 0;
        }

        private static Dictionary<string, long> L(params object[] pairs)
        {
            var d = new Dictionary<string, long>(StringComparer.Ordinal);
            for (int i = 0; i < pairs.Length; i += 2) d[(string)pairs[i]] = Convert.ToInt64(pairs[i + 1]);
            return d;
        }

        [Theory]
        [InlineData("Ingot/Uranium", Uranium)]
        [InlineData("GasProperties/Hydrogen", Hydrogen)]
        public void Keys_GoBothWays(string itemId, string stockKey)
        {
            Assert.Equal(stockKey, MachineSupplies.ToStockKey(itemId));
            Assert.Equal(itemId, MachineSupplies.ToItemId(stockKey));
        }

        [Theory]
        [InlineData("AmmoMagazine/NATO_25x184mm")]
        [InlineData("Ore/Uranium")]
        [InlineData("Ingot/")]
        [InlineData("Uranium")]
        [InlineData(null)]
        public void ToStockKey_RefusesWhatIsNotASupply(string itemId)
        {
            Assert.Null(MachineSupplies.ToStockKey(itemId));
        }

        [Fact]
        public void Quantities_TakesAnyNumberType_AndDropsTheUnusable()
        {
            var answer = new Dictionary<string, object>
            {
                { "needs", new Dictionary<string, object> { { "Ingot/Uranium", 3.5f }, { "GasProperties/Hydrogen", 200 },
                    { "GasProperties/Deuterium", double.NaN }, { "Component/SteelPlate", 5.0 } } },
                { "left", new Dictionary<string, double> { { "GasProperties/Hydrogen", 80.0 } } },
                { "perHour", "not a map" },
            };

            Dictionary<string, double> needs = MachineSupplies.Quantities(answer, "needs");

            Assert.Equal(2, needs.Count);
            Assert.Equal(3.5, needs[Uranium]);
            Assert.Equal(200, needs[Hydrogen]);
            Assert.Equal(80, MachineSupplies.Quantities(answer, "left")[Hydrogen]);
            Assert.Empty(MachineSupplies.Quantities(answer, "perHour"));
            Assert.Empty(MachineSupplies.Quantities(answer, "absent"));
        }

        [Fact]
        public void Load_CoversTwoTopUps_ForAnItem_AndOnlyTheNeedForAGas()
        {
            var needs = new Dictionary<string, double> { { Uranium, 1.0 }, { Hydrogen, 500.0 } };
            var perHour = new Dictionary<string, double> { { Uranium, 90.0 }, { Hydrogen, 60000.0 } };

            Dictionary<string, long> load = MachineSupplies.Load(needs, perHour, 60);

            Assert.Equal(3, load[Uranium]);
            Assert.Equal(500, load[Hydrogen]);
        }

        [Fact]
        public void Load_KeepsTheLargerNeed()
        {
            Dictionary<string, long> load = MachineSupplies.Load(new Dictionary<string, double> { { Uranium, 40.0 } },
                new Dictionary<string, double> { { Uranium, 6.0 } }, 60);

            Assert.Equal(40, load[Uranium]);
        }

        [Fact]
        public void With_LeavesGasOutOfATopUp()
        {
            Dictionary<string, long> supplies = L(Uranium, 3, Hydrogen, 500);

            Assert.Equal(L(Nato, 40, Uranium, 3, Hydrogen, 500), MachineSupplies.With(L(Nato, 40), supplies, false));
            Assert.Equal(L(Nato, 40, Uranium, 3), MachineSupplies.With(L(Nato, 40), supplies, true));
        }

        [Fact]
        public void AVisit_DrawsBurnsAndReturns_AndNoFigureCountsItAsMagazines()
        {
            WorldModel w = World();
            SpatialNode n = Station(w, 10, 1000);
            Dictionary<string, long> target = MachineSupplies.With(L(Nato, 40), L(Uranium, 4, Hydrogen, 600), false);

            StationMunitions.Draw(w, n, target, null);
            Assert.Equal(6, Stock(n, Uranium));
            Assert.Equal(400, Stock(n, Hydrogen));
            Assert.Equal(40, StationMunitions.Aboard(n));

            long spent;
            long credited = StationMunitions.Credit(w, n, L(Nato, 30, Uranium, 3, Hydrogen, 100), out spent);

            Assert.Equal(10, spent);
            Assert.Equal(30, credited);
            Assert.Equal(9, Stock(n, Uranium));
            Assert.Equal(500, Stock(n, Hydrogen));
        }

        [Fact]
        public void PostShortfall_AsksForMissingFuel_NotForGasOrMagazines()
        {
            WorldModel w = World();
            w.Tuning.FuelShortfallDemandMinutes = 60;
            SpatialNode n = Station(w, 1, 0);
            Dictionary<string, long> target = L(Nato, 400, Uranium, 5, Hydrogen, 600);

            Dictionary<string, long> drawn = StationMunitions.Draw(w, n, target, null);
            int posted = MachineSupplies.PostShortfall(w, n, target, null, drawn);

            Assert.Equal(1, posted);
            DemandEntry row;
            Assert.True(w.Demand.TryGet("RVN", DemandRegister.ItemKind(Uranium), "N1", null, out row));
            Assert.Equal(5, row.Quantity);
            Assert.False(w.Demand.TryGet("RVN", DemandRegister.ItemKind(Hydrogen), "N1", null, out row));
            Assert.Equal(0, MachineSupplies.PostShortfall(w, n, L(Uranium, 1), null, L(Uranium, 1)));
        }

        [Fact]
        public void AnAgentsStation_IsGrantedItsSupplies_AndToppedUpWithoutGas()
        {
            WorldModel w = World();
            SpatialNode n = Station(w, 10, 1000);
            var ledger = new NexusStationLedger();
            var s = new NexusStationState { Node = "N1", Stand = 1, AmmoCap = L(Nato, 40), AmmoSeen = L(), Supplies = L(Uranium, 4, Hydrogen, 600) };
            NexusStationTally tally;

            NexusStationGrant first = ledger.Apply(4, "s1", new[] { s }, w, true, true, TimeSpan.FromSeconds(30), T0, out tally).Grants[0];
            Assert.Equal(L(Nato, 40, Uranium, 4, Hydrogen, 600), first.Ammo);
            Assert.Equal(40, tally.AmmoDrawn);

            s.AmmoThrough = first.AmmoGrant;
            s.AmmoSeen = L(Nato, 40, Uranium, 3, Hydrogen, 200);
            NexusStationGrant topUp = ledger.Apply(4, "s1", new[] { s }, w, true, true, TimeSpan.FromSeconds(30), T0.AddSeconds(31), out tally).Grants[0];

            Assert.Equal(L(Uranium, 1), topUp.Ammo);
            Assert.Equal(5, Stock(n, Uranium));
            Assert.Equal(400, Stock(n, Hydrogen));
        }

        [Fact]
        public void SuppliesTravelInTheAgentsReport()
        {
            var report = new NexusAgentReport { Session = "s1", Stations = new List<NexusStationState> {
                new NexusStationState { Node = "N1", Stand = 1, Supplies = L(Uranium, 4) } } };

            NexusAgentReport back;
            Assert.True(NexusAgentReport.TryDecode(report.Encode(), out back));
            Assert.Equal(4, back.Stations[0].Supplies[Uranium]);
        }
    }
}
