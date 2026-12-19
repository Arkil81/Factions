using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// A player faction giving up a node (<see cref="PlayerNodeAbandonment"/>, the words in
    /// <see cref="NodeAbandonText"/> and <c>NodeAbandonReport</c>). The commit is the brain's
    /// Withdraw, so the hull flights themselves are <see cref="NodeLossEvacuationTests"/>' to pin;
    /// this pins that the player path reaches it, refuses what it must, and that looking changes nothing.
    /// See docs/economy-territory.md, "Abandoning a node".
    /// </summary>
    public class PlayerNodeAbandonmentTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

        private static WorldModel World()
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            w.PrefabCatalogue = new ArmedYard.ArmedCatalogue().Add("Gunship", 400, "Large");
            var recipes = new ArmedYard.CostRecipes();
            recipes.CostByPrefab["Gunship"] = 400;
            w.Recipes = recipes;
            return w;
        }

        private static SpatialNode Node(WorldModel w, string id, double x, string owner)
        {
            SpatialNode n = w.Graph.Add(new Vec3(x, 0, 0), 1.0, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 1.0;
            return n;
        }

        /// <summary>EXP holds GONE (founded, stocked, two capabilities, a queued build, three
        /// Gunships) and KEEP at 10 km; NPC holds THEIRS.</summary>
        private static WorldModel Estate(out FactionState exp, out SpatialNode gone, out SpatialNode keep,
                                         out SpatialNode theirs)
        {
            WorldModel w = World();
            exp = new FactionState { Tag = "EXP", IsPlayerFaction = true };
            gone = Node(w, "N700", 0, "EXP");
            gone.StableStationId = 4242;
            gone.DisplayName = "Ironhold";
            gone.Inventory["Iron"] = 800;
            gone.Inventory["SteelPlate"] = 300;
            gone.Inventory["Nickel"] = 40;
            gone.Inventory["Cobalt"] = 10;
            gone.ReservedInventory["SteelPlate"] = 50;
            gone.Capabilities[NodeCapabilityKind.Shipyard] = 1;
            gone.Capabilities[NodeCapabilityKind.Refinery] = 2;
            gone.BuildQueue.Add(new BuildQueueEntry { Id = "Patrol:001", Role = "Patrol", PrefabId = "Gunship" });
            gone.ShipStock["Gunship"] = 3;
            keep = Node(w, "N701", 10, "EXP");
            theirs = Node(w, "N702", 20, "NPC");
            theirs.ShipStock["Gunship"] = 2;
            theirs.Inventory["Iron"] = 99;
            return w;
        }

        [Fact]
        public void Commit_OwnedNode_GoesToUnkn_HullsFly_StockCapabilitiesAndQueueStay_NeverBoughtBack()
        {
            FactionState exp; SpatialNode gone, keep, theirs;
            WorldModel w = Estate(out exp, out gone, out keep, out theirs);
            gone.AbandonedByTag = "EXP";   // a stale stamp must not survive a deliberate abandon

            NodeAbandonPlan plan = PlayerNodeAbandonment.Commit(w, exp, "N700");

            Assert.True(plan.Ok);
            Assert.Equal(NeutralFaction.Tag, gone.OwnerFactionTag);
            Assert.Null(gone.AbandonedByTag);
            Assert.Equal(0.0, gone.HoldStrength);
            // The hulls are flying to KEEP, not sitting on the derelict.
            Assert.Empty(gone.ShipStock);
            PendingFleetAction fleet = Assert.Single(exp.PendingFleets);
            Assert.Equal(HullRelocation.EvacuateRole, fleet.RelocationRole);
            Assert.Equal("N701", fleet.TargetNodeId);
            Assert.Equal(3, fleet.ConvoySize);
            ShipEvacuation evac = Assert.Single(w.ShipEvacuations);
            Assert.Equal("N700", evac.FromNodeId);
            Assert.Equal("N701", evac.ToNodeId);
            // What stays is the next owner's.
            Assert.Equal(800L, gone.Inventory["Iron"]);
            Assert.Equal(300L, gone.Inventory["SteelPlate"]);
            Assert.Equal(50L, gone.ReservedInventory["SteelPlate"]);
            Assert.Equal(2, gone.Capabilities[NodeCapabilityKind.Refinery]);
            Assert.Equal(1, gone.Capabilities[NodeCapabilityKind.Shipyard]);
            Assert.Single(gone.BuildQueue);
            // The plan is what the node held the moment before.
            Assert.Equal(3, plan.Hulls);
            Assert.Equal(1200L, plan.StockUnits);
            Assert.Equal(1, plan.Builds);
            Assert.Equal(2, plan.Capabilities.Count);
            Assert.Equal(1, plan.OtherNodes);
            Assert.Equal("EXP", keep.OwnerFactionTag);
        }

        [Fact]
        public void Commit_NodeOfAnotherFaction_IsRefused_AndNothingChanges()
        {
            FactionState exp; SpatialNode gone, keep, theirs;
            WorldModel w = Estate(out exp, out gone, out keep, out theirs);

            NodeAbandonPlan plan = PlayerNodeAbandonment.Commit(w, exp, "N702");

            Assert.False(plan.Ok);
            Assert.Equal("N702 is not your faction's node.", plan.Refusal);
            Assert.Equal("NPC", theirs.OwnerFactionTag);
            Assert.Equal(2, theirs.ShipStock["Gunship"]);
            Assert.Equal(99L, theirs.Inventory["Iron"]);
            Assert.Empty(w.ShipEvacuations);
            Assert.Empty(exp.PendingFleets);
        }

        [Fact]
        public void Commit_UnknownNode_AndDerelict_AreRefused()
        {
            FactionState exp; SpatialNode gone, keep, theirs;
            WorldModel w = Estate(out exp, out gone, out keep, out theirs);
            SpatialNode derelict = Node(w, "N703", 30, NeutralFaction.Tag);

            Assert.Equal("There is no node N999.", PlayerNodeAbandonment.Commit(w, exp, "N999").Refusal);
            Assert.Equal("N703 is not your faction's node.", PlayerNodeAbandonment.Commit(w, exp, "N703").Refusal);
            Assert.Equal("Name the node to abandon.", PlayerNodeAbandonment.Commit(w, exp, "").Refusal);
            Assert.Equal(NeutralFaction.Tag, derelict.OwnerFactionTag);
            Assert.Empty(w.ShipEvacuations);
        }

        [Fact]
        public void Plan_ChangesNothing_AndCountsWhatWouldLeaveAndStay()
        {
            FactionState exp; SpatialNode gone, keep, theirs;
            WorldModel w = Estate(out exp, out gone, out keep, out theirs);

            NodeAbandonPlan plan = PlayerNodeAbandonment.Plan(w, exp, "n700");   // typed by hand

            Assert.True(plan.Ok);
            Assert.Same(gone, plan.Node);
            Assert.Equal("EXP", gone.OwnerFactionTag);
            Assert.Equal(3, gone.ShipStock["Gunship"]);
            Assert.Empty(w.ShipEvacuations);
            Assert.Empty(exp.PendingFleets);
            Assert.Equal(1.0, gone.HoldStrength);

            Assert.Equal(1200L, plan.StockUnits);
            // Routable and earmarked stock are one line per key, largest first.
            Assert.Equal(new[] { "Iron", "SteelPlate", "Nickel", "Cobalt" }, plan.Stock.Select(s => s.Key).ToArray());
            Assert.Equal(350L, plan.Stock[1].Value);
            Assert.Equal(new[] { NodeCapabilityKind.Refinery, NodeCapabilityKind.Shipyard }.OrderBy(c => (int)c).ToArray(),
                         plan.Capabilities.Select(c => c.Key).ToArray());
        }

        [Fact]
        public void Preview_SaysWhatLeavesAndWhatStays()
        {
            FactionState exp; SpatialNode gone, keep, theirs;
            WorldModel w = Estate(out exp, out gone, out keep, out theirs);

            string text = NodeAbandonText.Preview(NodeAbandonReport.FactsOf(PlayerNodeAbandonment.Plan(w, exp, "N700")));

            string[] lines = text.Split('\n');
            Assert.Equal("Abandon Ironhold (N700)?", lines[0]);
            Assert.Equal("It goes to UNKN as a derelict anyone may claim, and its station is renamed.", lines[1]);
            Assert.Equal("3 ships parked here fly to your nearest node they can reach. One that can reach none of your nodes stays with it.", lines[2]);
            Assert.Equal("Left for the next owner: 1,200 stock units (Iron 800, Steel Plate 350, Nickel 40, ...); "
                         + "its capabilities Refinery 2, Shipyard; 1 queued build.", lines[3]);
            Assert.StartsWith("To keep the stock, take it first", lines[4]);
            Assert.StartsWith("Nothing is paid back.", lines[5]);
        }

        [Fact]
        public void Preview_OfTheLastNode_SaysTheShipsCannotLeave()
        {
            FactionState exp; SpatialNode gone, keep, theirs;
            WorldModel w = Estate(out exp, out gone, out keep, out theirs);
            keep.OwnerFactionTag = "NPC";

            NodeAbandonFacts facts = NodeAbandonReport.FactsOf(PlayerNodeAbandonment.Plan(w, exp, "N700"));

            Assert.Equal(0, facts.OtherNodes);
            Assert.Contains("3 ships parked here cannot leave: your faction holds no other node, so they stay with it.",
                            NodeAbandonText.Consequences(facts));
        }

        /// <summary>The station window words its confirm from its own snapshot; for the same node it
        /// must say exactly what the chat preview says.</summary>
        [Fact]
        public void StationWindowConfirm_SaysWhatTheChatPreviewSays()
        {
            FactionState exp; SpatialNode gone, keep, theirs;
            WorldModel w = Estate(out exp, out gone, out keep, out theirs);
            var detail = new WireNodeDetail
            {
                Exists = true, Owned = true, Id = "N700", DisplayName = "Ironhold", HasStation = true,
                OwnedNodes = 2,
                Ships = new[] { new WireNodeShip { PrefabId = "Gunship", Ready = 3, ListedForSale = 1 } },
                Stock = new[]
                {
                    new WireNodeStockItem { Key = "Cobalt", Quantity = 10 },
                    new WireNodeStockItem { Key = "Iron", Quantity = 800 },
                    new WireNodeStockItem { Key = "Nickel", Quantity = 40 },
                    new WireNodeStockItem { Key = "SteelPlate", Quantity = 300, Reserved = 50 },
                    new WireNodeStockItem { Key = "Gold", Quantity = 0, Wanted = 20 },
                },
                Capabilities = new[]
                {
                    new WireAssetCapability { Cap = "Shipyard", Level = 1 },
                    new WireAssetCapability { Cap = "Refinery", Level = 2 },
                },
                Builds = new[] { new WireNodeBuild() },
            };

            string chat = NodeAbandonText.Preview(NodeAbandonReport.FactsOf(PlayerNodeAbandonment.Plan(w, exp, "N700")));
            string window = NodeAbandonText.Preview(NodeAbandonText.FromDetail(detail));

            Assert.Equal(chat, window);
        }

        [Fact]
        public void StationWindowConfirm_FromAServerWithNoNodeCount_DoesNotGuessWhereTheShipsGo()
        {
            var detail = new WireNodeDetail
            {
                Id = "N700", Owned = true,
                Ships = new[] { new WireNodeShip { PrefabId = "Gunship", Ready = 2 } },
            };

            NodeAbandonFacts facts = NodeAbandonText.FromDetail(detail);

            Assert.Equal(-1, facts.OtherNodes);
            Assert.Contains("2 ships parked here fly to your nearest node they can reach. One that can reach none of your nodes stays with it.",
                            NodeAbandonText.Consequences(facts));
        }

        [Fact]
        public void Report_SumsTheEvacuationsOffTheNode_AndWritesTheLogLine()
        {
            FactionState exp; SpatialNode gone, keep, theirs;
            WorldModel w = Estate(out exp, out gone, out keep, out theirs);
            gone.DamagedHulls.Add(new DamagedHull { PrefabId = "Gunship", Integrity = 0.5, QueuedUtc = T0 });

            NodeAbandonPlan plan = PlayerNodeAbandonment.Commit(w, exp, "N700");
            var evacuations = new List<ShipEvacuation>(w.ShipEvacuations)
            {
                // Another node's evacuation drained in the same pass is not this node's.
                new ShipEvacuation { FactionTag = "EXP", FromNodeId = "N999", ToNodeId = "N701", Count = 7 },
            };
            NodeAbandonOutcome outcome = NodeAbandonReport.Outcome("N700", evacuations);

            Assert.Equal(4, outcome.Flown);
            Assert.Equal(0, outcome.Stranded);
            Assert.Equal(new[] { "N701" }, outcome.Destinations);
            Assert.Equal("NODE_ABANDONED_BY_PLAYER EXP node=N700 hulls=4 flown=4 stranded=0 stock_left=1200 caps=2 builds=1",
                         NodeAbandonReport.LogLine("EXP", plan, outcome));
            Assert.Equal("Ironhold (N700) is abandoned: it is UNKN's now, a derelict anyone may claim.\n"
                         + "4 ships are flying to N701.\n"
                         + "Left on it: 1,200 stock units, 2 capabilities, 1 queued build.",
                         NodeAbandonReport.Reply(plan, outcome));
        }

        [Fact]
        public void Wire_AbandonIsCommand21_AndTheNodeCountRidesAtTheSnapshotsEnd()
        {
            Assert.Equal(21, (int)WireNodeCommand.Abandon);

            var sent = new WireNodeDetail { Exists = true, Owned = true, Id = "N700", ForeignFeeLimit = 0.8, OwnedNodes = 5 };
            byte[] newer = WireFrame.SimulatedNewerFields;
            byte[] data;
            WireFrame.SimulatedNewerFields = null;
            try { data = FactionsWire.WriteNodeDetailSnapshot(sent); }
            finally { WireFrame.SimulatedNewerFields = newer; }

            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(data, out read));
            Assert.Equal(5, read.OwnedNodes);
            Assert.Equal(0.8, read.ForeignFeeLimit);

            // A server from before the field ends the message four bytes sooner: no count, which the
            // window reads as "cannot abandon here", and the field before it is untouched. The
            // install fields appended after it (an empty name, a level, a finish time: 13 bytes) go
            // with it.
            byte[] older = data.Take(data.Length - 4 - 13).ToArray();
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(older, out read));
            Assert.Equal(0, read.OwnedNodes);
            Assert.Equal(0.8, read.ForeignFeeLimit);
        }
    }
}
