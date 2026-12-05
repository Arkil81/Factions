using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Retired doctrine lines and Build standing orders in a brain file: dropped at load, logged
    /// once per line, never written back. Plus the one predicate every doctrine gate reads
    /// (<see cref="FactionLifecycle.DoctrineActive"/>).</summary>
    public class FleetDoctrinePersistenceTests
    {
        private static BrainDoc Save(FactionState st)
        {
            return FactionStore.ToBrainDoc(st, new SpatialGraph().OwnedBy(st.Tag), FactionStore.DefaultLogCap);
        }

        /// <summary>A brain written while doctrine lines existed: two lines (one paused), their counter,
        /// a Mine order and a retired <c>Kind: "Build"</c> goal.</summary>
        private static BrainDoc LegacyDoc()
        {
            return new BrainDoc
            {
                Tag = "ACME",
                IsPlayerFaction = true,
                DoctrineSeq = 2,
                FleetDoctrine = new List<DoctrineLineDoc>
                {
                    new DoctrineLineDoc { Id = "FD-001", PrefabId = "Eco_Ship_RhinoMiner", TargetCount = 50 },
                    new DoctrineLineDoc { Id = "FD-002", PrefabId = "Yari", TargetCount = 2, Paused = true },
                },
                StandingOrderSeq = 3,
                StandingOrders = new List<StandingOrderDoc>
                {
                    new StandingOrderDoc { Id = "SO-002", Kind = "Mine", HubNodeId = "Hub", PeriodSeconds = 60 },
                    new StandingOrderDoc
                    {
                        Id = "SO-003", Kind = "Build", PrefabId = "Ridill", Role = "Mine",
                        TargetCount = 4, MaxConcurrent = 2, ScopeNodeId = "N1", Priority = 5,
                        CreatedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    },
                },
            };
        }

        [Fact]
        public void LegacyLinesAndBuildOrders_AreDropped_AndEachIsLoggedOnce()
        {
            var log = new List<string>();

            FactionState st = FactionStore.ApplyBrainDoc(LegacyDoc(), new SpatialGraph(), null, log);

            // Nothing became a roster or a planned line: the lines are dropped, not converted.
            Assert.Empty(st.Rosters);
            Assert.Empty(st.PlannedDoctrine);
            StandingOrder kept = Assert.Single(st.StandingOrders);
            Assert.Equal(StandingOrderKind.Mine, kept.Kind);
            Assert.Equal("SO-002", kept.Id);

            Assert.Equal(3, log.FindAll(l => l.StartsWith("FLEET_LINE_DROPPED ", StringComparison.Ordinal)).Count);
            Assert.Contains("FLEET_LINE_DROPPED faction=ACME line=FD-001 prefab=Eco_Ship_RhinoMiner target=50", log);
            Assert.Contains("FLEET_LINE_DROPPED faction=ACME line=FD-002 prefab=Yari target=2 paused", log);
            Assert.Contains("FLEET_LINE_DROPPED faction=ACME line=SO-003 prefab=Ridill target=4", log);
        }

        [Fact]
        public void DroppedLines_AreNeverWrittenBack_SoASecondLoadDropsNothing()
        {
            FactionState st = FactionStore.ApplyBrainDoc(LegacyDoc(), new SpatialGraph(), null, new List<string>());

            BrainDoc flushed = Save(st);

            Assert.Null(flushed.FleetDoctrine);
            Assert.Equal(0, flushed.DoctrineSeq);
            Assert.Equal("Mine", Assert.Single(flushed.StandingOrders).Kind);
            var second = new List<string>();
            FactionStore.ApplyBrainDoc(flushed, new SpatialGraph(), null, second);
            Assert.DoesNotContain(second, l => l.StartsWith("FLEET_LINE_DROPPED ", StringComparison.Ordinal));
        }

        [Fact]
        public void A_faction_with_rosters_writes_no_doctrine_keys()
        {
            var st = new FactionState { Tag = "ACME", IsPlayerFaction = true };
            StandingOrderFixtures.AddKeep(st, "Ridill", 3);

            string json = JsonConvert.SerializeObject(Save(st));

            // "Keep JSON lean", asserted on the serialized text: a null field with the wrong
            // NullValueHandling would still write "FleetDoctrine": null.
            Assert.DoesNotContain("FleetDoctrine", json, StringComparison.Ordinal);
            Assert.DoesNotContain("DoctrineSeq", json, StringComparison.Ordinal);
            Assert.Contains("Rosters", json, StringComparison.Ordinal);
        }

        [Fact]
        public void AbsentDoctrineField_LoadsWithNothingDropped()
        {
            var log = new List<string>();
            FactionState st = FactionStore.ApplyBrainDoc(new BrainDoc { Tag = "ACME" }, new SpatialGraph(), null, log);

            Assert.Empty(st.PlannedDoctrine);
            Assert.Empty(log);
            Assert.False(FactionLifecycle.DoctrineActive(st));
        }

        [Fact]
        public void DoctrineActive_IsEveryPlayerFaction_WithOrWithoutRosters()
        {
            var npc = new FactionState { Tag = "NPC" };
            var playerNoRosters = new FactionState { Tag = "EXP", IsPlayerFaction = true };
            var playerWithRosters = new FactionState { Tag = "EXP", IsPlayerFaction = true };
            StandingOrderFixtures.AddKeep(playerWithRosters, "Ridill", 1);

            Assert.True(FactionLifecycle.DoctrineActive(playerWithRosters));
            Assert.True(FactionLifecycle.DoctrineActive(playerNoRosters));
            Assert.False(FactionLifecycle.DoctrineActive(npc));
        }
    }
}
