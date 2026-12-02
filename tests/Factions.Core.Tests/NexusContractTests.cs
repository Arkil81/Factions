using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Guard bounties on a Nexus agent: the authority prices them, settles them once, and tells
    /// the agent how each ended.</summary>
    public class NexusContractTests
    {
        private const byte Day = 4;
        private const byte Main = 2;
        private static readonly DateTime T0 = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

        private static List<NexusHeldBounty> Holding(params object[] contractFleet)
        {
            var list = new List<NexusHeldBounty>();
            for (int i = 0; i < contractFleet.Length; i += 2)
                list.Add(new NexusHeldBounty { Contract = (long)contractFleet[i], Fleet = (string)contractFleet[i + 1], Faction = "METC" });
            return list;
        }

        private static Func<string, bool> Pending(params string[] fleets)
        {
            var set = new HashSet<string>(fleets);
            return set.Contains;
        }

        [Fact]
        public void AKillWhileHeldSettlesOnceAndIsToldUntilTheAgentDropsIt()
        {
            var ledger = new NexusBountyLedger();
            Assert.Empty(ledger.Report(Day, Holding(11L, "F1"), Pending("F1"), T0));
            Assert.Null(ledger.OutcomesFor(Day));

            List<NexusBountySettlement> settled = ledger.Destroyed("F1", T0.AddSeconds(5));
            Assert.Single(settled);
            Assert.Equal("METC", settled[0].Faction);
            Assert.Equal(Day, settled[0].Home);
            Assert.Equal(11L, settled[0].Contract);

            // The fleet leaves the pending list the next tick; the agent still lists the contract.
            Assert.Empty(ledger.Report(Day, Holding(11L, "F1"), Pending(), T0.AddSeconds(6)));
            List<NexusBountyOutcome> told = ledger.OutcomesFor(Day);
            Assert.Single(told);
            Assert.True(told[0].Killed);
            Assert.Empty(ledger.Destroyed("F1", T0.AddSeconds(7)));

            Assert.Empty(ledger.Report(Day, null, Pending(), T0.AddSeconds(8)));
            Assert.Null(ledger.OutcomesFor(Day));
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void AFleetThatResolvesWithoutAKillFailsTheBountyAndPaysNothing()
        {
            var ledger = new NexusBountyLedger();
            ledger.Report(Day, Holding(11L, "F1"), Pending("F1"), T0);
            Assert.Empty(ledger.Report(Day, Holding(11L, "F1"), Pending(), T0.AddSeconds(1)));
            List<NexusBountyOutcome> told = ledger.OutcomesFor(Day);
            Assert.Single(told);
            Assert.False(told[0].Killed);
        }

        [Fact]
        public void AKillBeforeTheFirstListingIsStillPaid()
        {
            var ledger = new NexusBountyLedger();
            Assert.Empty(ledger.Destroyed("F1", T0));
            List<NexusBountySettlement> settled = ledger.Report(Day, Holding(11L, "F1"), Pending(), T0.AddSeconds(1));
            Assert.Single(settled);
            Assert.True(ledger.OutcomesFor(Day)[0].Killed);
        }

        [Fact]
        public void AKillOlderThanTheMemoryFailsInstead()
        {
            var ledger = new NexusBountyLedger();
            ledger.Destroyed("F1", T0);
            DateTime late = T0 + NexusBountyLedger.KillMemory + TimeSpan.FromSeconds(1);
            Assert.Empty(ledger.Report(Day, Holding(11L, "F1"), Pending(), late));
            Assert.False(ledger.OutcomesFor(Day)[0].Killed);
        }

        [Fact]
        public void EachAgentIsSettledAndToldOnlyAboutItsOwnContracts()
        {
            var ledger = new NexusBountyLedger();
            ledger.Report(Day, Holding(11L, "F1"), Pending("F1", "F2"), T0);
            ledger.Report(Main, Holding(11L, "F2"), Pending("F1", "F2"), T0);
            List<NexusBountySettlement> settled = ledger.Destroyed("F2", T0.AddSeconds(1));
            Assert.Single(settled);
            Assert.Equal(Main, settled[0].Home);
            Assert.Null(ledger.OutcomesFor(Day));
            Assert.Single(ledger.OutcomesFor(Main));
        }

        [Fact]
        public void ARestartedAgentListsNothingAndItsOutcomesAreDropped()
        {
            var ledger = new NexusBountyLedger();
            ledger.Report(Day, Holding(11L, "F1", 12L, "F2"), Pending("F1", "F2"), T0);
            ledger.Destroyed("F1", T0.AddSeconds(1));
            ledger.Report(Day, new List<NexusHeldBounty>(), Pending("F2"), T0.AddSeconds(2));
            Assert.Null(ledger.OutcomesFor(Day));
            Assert.Equal(0, ledger.Count);
        }

        [Fact]
        public void TheOfferIsTheFleetsPositionInMetresAndTheGuardCostWithItsPremium()
        {
            var tuning = new FactionTuning { GuardCost = 100000, ContractRewardPremiumMax = 0.5, HoldMaintenanceThreshold = 0.8 };
            var threat = new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "SPRT", FleetId = "a1b2c3", TargetNodeId = "N7",
                OriginPosKm = new Vec3(10, -20, 30), TargetPosKm = new Vec3(10, -20, 30),
                DepartedUtc = T0.AddMinutes(-1), EstimatedArrivalUtc = T0.AddMinutes(5),
            };
            var node = new SpatialNode { Id = "N7", HoldStrength = 0.4 };

            NexusBountyOffer offer = NexusBountyOffer.For("N7", threat, node, tuning, T0);
            Assert.Equal("N7", offer.Node);
            Assert.Equal("a1b2c3", offer.Fleet);
            Assert.Equal("SPRT", offer.Raider);
            Assert.Equal(10000.0, offer.X, 6);
            Assert.Equal(-20000.0, offer.Y, 6);
            Assert.Equal(30000.0, offer.Z, 6);
            // Hold 0.4 of a 0.8 threshold is urgency 0.5: 100000 x (1 + 0.5 x 0.5).
            Assert.Equal(125000L, offer.Reward);

            Assert.Equal(100000L, NexusBountyOffer.For("N7", threat, null, tuning, T0).Reward);
            threat.FleetId = null;
            Assert.Null(NexusBountyOffer.For("N7", threat, node, tuning, T0));
        }

        [Fact]
        public void HoldUrgencyIsZeroAtTheThresholdAndOneAtZeroHold()
        {
            Assert.Equal(0.0, ContractEconomy.HoldUrgency(0.8, 0.9));
            Assert.Equal(0.0, ContractEconomy.HoldUrgency(0.8, 0.8));
            Assert.Equal(1.0, ContractEconomy.HoldUrgency(0.8, 0.0));
            Assert.Equal(0.0, ContractEconomy.HoldUrgency(0.0, 0.0));
        }

        [Fact]
        public void TheReportAndTheReplyCarryBounties()
        {
            NexusAgentReport report;
            Assert.True(NexusAgentReport.TryDecode(new NexusAgentReport { Session = "s", Bounties = Holding(11L, "F1") }.Encode(), out report));
            Assert.Single(report.Bounties);
            Assert.Equal(11L, report.Bounties[0].Contract);
            Assert.Equal("F1", report.Bounties[0].Fleet);
            Assert.Equal("METC", report.Bounties[0].Faction);
            Assert.False(report.IsEmpty);

            NexusStationReply reply;
            Assert.True(NexusStationReply.TryDecode(new NexusStationReply
            {
                Bounties = new List<NexusBountyOffer>
                {
                    new NexusBountyOffer { Node = "N7", Fleet = "F1", Raider = "SPRT", X = 1.5, Y = -2, Z = 3, Reward = 125000 },
                },
                BountyOutcomes = new List<NexusBountyOutcome> { new NexusBountyOutcome { Contract = 11, Killed = true } },
            }.Encode(), out reply));
            Assert.Equal("SPRT", reply.Bounties[0].Raider);
            Assert.Equal(1.5, reply.Bounties[0].X);
            Assert.Equal(125000L, reply.Bounties[0].Reward);
            Assert.True(reply.BountyOutcomes[0].Killed);
            Assert.False(reply.IsEmpty);
        }

        [Fact]
        public void ARepairIsOfferedOnlyWhenTheOwnerCanPayAndCarriesTheUrgencyPremium()
        {
            var tuning = new FactionTuning { ReinforceCost = 200000, ContractRewardPremiumMax = 0.5, HoldMaintenanceThreshold = 0.8 };
            var node = new SpatialNode { Id = "N7", HoldStrength = 0.4 };

            NexusRepairOffer offer = NexusRepairOffer.For("N7", "METC", 200000, node, tuning);
            Assert.Equal("N7", offer.Node);
            Assert.Equal("METC", offer.Faction);
            // Hold 0.4 of a 0.8 threshold is urgency 0.5: 200000 x (1 + 0.5 x 0.5).
            Assert.Equal(250000L, offer.Reward);

            Assert.Null(NexusRepairOffer.For("N7", "METC", 199999, node, tuning));
            Assert.Null(NexusRepairOffer.For("N7", null, 900000, node, tuning));
            Assert.Equal(200000L, NexusRepairOffer.For("N7", "METC", 900000, null, tuning).Reward);
        }

        [Fact]
        public void ARepairCompletionIsBookedOnceAcrossReSendsAndAgainAfterAnAgentRestart()
        {
            var outbox = new NexusOutbox<NexusContractEvent>();
            outbox.Add(new NexusContractEvent { Kind = NexusContractEventKind.RepairFinished, Contract = 11, Node = "N7", Faction = "METC" });
            var inbox = new NexusInbox<NexusContractEvent>();

            NexusAgentReport report;
            Assert.True(NexusAgentReport.TryDecode(new NexusAgentReport { Session = "s1", ContractEvents = outbox.Pending() }.Encode(), out report));
            Assert.False(report.IsEmpty);
            long through;
            List<NexusContractEvent> fresh = inbox.Accept(Day, report.Session, report.ContractEvents, out through);
            Assert.Single(fresh);
            Assert.Equal(NexusContractEventKind.RepairFinished, fresh[0].Kind);
            Assert.Equal("N7", fresh[0].Node);
            Assert.Equal("METC", fresh[0].Faction);
            Assert.Equal(11L, fresh[0].Contract);

            // The ack was lost: the same event comes again and is not booked twice.
            Assert.Empty(inbox.Accept(Day, "s1", outbox.Pending(), out through));
            outbox.Ack(through);
            Assert.Null(outbox.Pending());

            // A restarted agent numbers from 1 again under a new session.
            var restarted = new NexusOutbox<NexusContractEvent>();
            restarted.Add(new NexusContractEvent { Kind = NexusContractEventKind.RepairFinished, Contract = 12, Node = "N7", Faction = "METC" });
            Assert.Single(inbox.Accept(Day, "s2", restarted.Pending(), out through));
        }

        [Fact]
        public void TheReplyCarriesRepairOffersAndTheContractAck()
        {
            NexusStationReply reply;
            Assert.True(NexusStationReply.TryDecode(new NexusStationReply
            {
                Repairs = new List<NexusRepairOffer> { new NexusRepairOffer { Node = "N7", Faction = "METC", Reward = 250000 } },
                ContractsThrough = 3,
            }.Encode(), out reply));
            Assert.Equal("METC", reply.Repairs[0].Faction);
            Assert.Equal(250000L, reply.Repairs[0].Reward);
            Assert.Equal(3L, reply.ContractsThrough);
            Assert.False(reply.IsEmpty);
            Assert.False(new NexusStationReply { ContractsThrough = 1 }.IsEmpty);
        }

        [Fact]
        public void AcquisitionOffersAreTheNodesOwnItemDemandsLargestFirstAndPriced()
        {
            var demands = new List<DemandEntry>
            {
                new DemandEntry { Kind = "Item:Ingot:Iron", NodeId = "N7", Quantity = 500 },
                new DemandEntry { Kind = "Item:Comp:SteelPlate", NodeId = "n7", Quantity = 900 },
                new DemandEntry { Kind = "Item:Ingot:Gold", NodeId = "N8", Quantity = 5000 },
                new DemandEntry { Kind = "Ship:Trade", NodeId = "N7", Quantity = 0 },
                new DemandEntry { Kind = "Item:Ore:Ice", NodeId = "N7", Quantity = 0 },
            };
            List<NexusAcquisitionOffer> offers = NexusAcquisitionOffer.For("N7", "METC", demands,
                key => key == "Ingot:Iron" ? 10 : 0, (key, units) => units / 100.0, 2);

            Assert.Equal(2, offers.Count);
            Assert.Equal("Comp:SteelPlate", offers[0].Item);
            Assert.Equal(900L, offers[0].Quantity);
            Assert.Equal(0L, offers[0].BasePrice);
            Assert.Equal(9.0, offers[0].Scarcity);
            Assert.Equal("Ingot:Iron", offers[1].Item);
            Assert.Equal(10L, offers[1].BasePrice);
            Assert.All(offers, o => { Assert.Equal("N7", o.Node); Assert.Equal("METC", o.Faction); });

            // A zero-quantity demand is asked for as one unit, as the authority's own path does.
            Assert.Equal(1L, NexusAcquisitionOffer.For("N7", "METC", demands, null, null, 8)[2].Quantity);
            Assert.Null(NexusAcquisitionOffer.For("N9", "METC", demands, null, null, 8));
        }

        [Fact]
        public void TheAgentsSliceSubtractsUnacknowledgedPromisesBeforeTheShare()
        {
            Assert.Equal(400L, NexusContractBudget.Slice(1000, 200, 0.5));
            Assert.Equal(0L, NexusContractBudget.Slice(1000, 1500, 0.5));
            Assert.Equal(800L, NexusContractBudget.Slice(1000, 200, 1.0));
            Assert.Equal(long.MaxValue, NexusContractBudget.Slice(long.MaxValue, 5000, 0.5));
            // A slice that rounds to nothing is the whole remainder, as on the authority.
            Assert.Equal(1L, NexusContractBudget.Slice(1, 0, 0.5));
        }

        [Fact]
        public void ADeliveryPairIsClaimedOnceAndReleasedOnlyWhenNoAgentHoldsIt()
        {
            var claims = new NexusDeliveryClaims();
            var held = new NexusHeldDelivery { Contract = 1, Faction = "METC", Node = "N7", Item = "SteelPlate" };
            var claimed = new List<NexusHeldDelivery>();
            var released = new List<NexusHeldDelivery>();

            claims.Report(Day, new List<NexusHeldDelivery> { held }, claimed, released);
            Assert.Single(claimed);
            Assert.Empty(released);

            claimed.Clear();
            claims.Report(Main, new List<NexusHeldDelivery> { new NexusHeldDelivery { Contract = 9, Faction = "METC", Node = "N7", Item = "SteelPlate" } }, claimed, released);
            claims.Report(Day, new List<NexusHeldDelivery> { held }, claimed, released);
            Assert.Empty(claimed);

            claims.Report(Day, null, claimed, released);
            Assert.Empty(released);
            Assert.Equal(1, claims.Count);

            claims.Report(Main, null, claimed, released);
            Assert.Single(released);
            Assert.Equal("N7", released[0].Node);
            Assert.Equal(0, claims.Count);
        }

        [Fact]
        public void AcquisitionEventsAndOffersRoundTrip()
        {
            NexusAgentReport report;
            Assert.True(NexusAgentReport.TryDecode(new NexusAgentReport
            {
                ContractEvents = new List<NexusContractEvent>
                {
                    new NexusContractEvent { Seq = 1, Kind = NexusContractEventKind.AcquisitionPosted, Contract = 5, Node = "N7", Faction = "METC", Reward = 42000 },
                    new NexusContractEvent { Seq = 2, Kind = NexusContractEventKind.AcquisitionFinished, Contract = 5, Node = "N7", Faction = "METC", Item = "SteelPlate", Quantity = 900 },
                },
                Deliveries = new List<NexusHeldDelivery> { new NexusHeldDelivery { Contract = 5, Faction = "METC", Node = "N7", Item = "SteelPlate" } },
            }.Encode(), out report));
            Assert.Equal(42000L, report.ContractEvents[0].Reward);
            Assert.Equal(NexusContractEventKind.AcquisitionFinished, report.ContractEvents[1].Kind);
            Assert.Equal(900L, report.ContractEvents[1].Quantity);
            Assert.Equal("SteelPlate", report.Deliveries[0].Item);
            Assert.False(new NexusAgentReport { Deliveries = report.Deliveries }.IsEmpty);

            NexusStationReply reply;
            Assert.True(NexusStationReply.TryDecode(new NexusStationReply
            {
                Acquisitions = new List<NexusAcquisitionOffer> { new NexusAcquisitionOffer { Node = "N7", Faction = "METC", Item = "Ingot:Iron", Quantity = 500, BasePrice = 10, Scarcity = 1.5 } },
                ContractBudgets = new List<NexusContractBudget> { new NexusContractBudget { Faction = "METC", Remaining = long.MaxValue } },
            }.Encode(), out reply));
            Assert.Equal(1.5, reply.Acquisitions[0].Scarcity);
            Assert.Equal(long.MaxValue, reply.ContractBudgets[0].Remaining);
            Assert.False(reply.IsEmpty);
        }

        private static WorldModel HaulWorld(out SpatialNode source, out SpatialNode near, out SpatialNode far)
        {
            var world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            source = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "Src");
            near = world.Graph.Add(new Vec3(30, 40, 0), 1.0, "Near");
            far = world.Graph.Add(new Vec3(900, 0, 0), 1.0, "Far");
            foreach (SpatialNode n in new[] { source, near, far }) { n.OwnerFactionTag = "F"; n.HoldStrength = 1.0; }
            near.StableStationId = 501;
            far.StableStationId = 502;
            source.Inventory["Explosives"] = 30;
            foreach (string need in new[] { "Far", "Near" })
                world.Demand.Post(new DemandEntry
                {
                    FactionTag = "F", Kind = "Item:Explosives", NodeId = need, Quantity = need == "Far" ? 80 : 50,
                    ExpiresUtc = world.UtcNow.AddMinutes(5),
                });
            return world;
        }

        [Fact]
        public void AHaulIsOfferedOnlyToADropOffTheFilterAcceptsAndCarriesItsTravelTerms()
        {
            SpatialNode source, near, far;
            WorldModel world = HaulWorld(out source, out near, out far);
            world.Tuning.HaulContractRewardPerKm = 50;
            world.Tuning.HaulContractMinTimeoutMinutes = 15;
            List<DemandEntry> demands = world.Demand.SnapshotItemDemands("F");
            demands.Sort((a, b) => b.Quantity.CompareTo(a.Quantity));

            NexusHaulOffer any = NexusHaulOffer.For("F", "Src", demands, null, world, key => 7);
            Assert.Equal("Far", any.Need);

            NexusHaulOffer offer = NexusHaulOffer.For("F", "Src", demands, n => n == "Near", world, key => 7);
            Assert.Equal("Src", offer.Node);
            Assert.Equal("Near", offer.Need);
            Assert.Equal(501L, offer.NeedStation);
            Assert.Equal("Explosives", offer.Item);
            Assert.Equal(30L, offer.Quantity);
            Assert.Equal(7L, offer.BasePrice);
            Assert.Equal(50.0, offer.DistanceKm, 6);
            Assert.Equal(2500L, offer.KmPremium);
            Assert.True(offer.TimeoutSeconds >= 15 * 60);

            Assert.Null(NexusHaulOffer.For("F", "Src", demands, n => false, world, null));
        }

        [Fact]
        public void AHaulIsNotOfferedToANodeWithNoStationToDeliverTo()
        {
            SpatialNode source, near, far;
            WorldModel world = HaulWorld(out source, out near, out far);
            near.StableStationId = 0;
            List<DemandEntry> demands = world.Demand.SnapshotItemDemands("F");
            Assert.Null(NexusHaulOffer.For("F", "Src", demands, n => n == "Near", world, null));
        }

        [Fact]
        public void TheReplyCarriesHaulOffers()
        {
            NexusStationReply reply;
            Assert.True(NexusStationReply.TryDecode(new NexusStationReply
            {
                Hauls = new List<NexusHaulOffer>
                {
                    new NexusHaulOffer { Node = "Src", Faction = "F", Need = "Near", NeedStation = 501, Item = "Explosives", Quantity = 30, KmPremium = 2500, TimeoutSeconds = 900 },
                },
            }.Encode(), out reply));
            Assert.Equal(501L, reply.Hauls[0].NeedStation);
            Assert.Equal(2500L, reply.Hauls[0].KmPremium);
            Assert.Equal(900L, reply.Hauls[0].TimeoutSeconds);
            Assert.False(reply.IsEmpty);
        }

        [Fact]
        public void APendingFleetIsFoundByIdOnAnyFaction()
        {
            var a = new FactionState { Tag = "SPRT" };
            a.PendingFleets.Add(new PendingFleetAction { FleetId = "F1", ActorTag = "SPRT" });
            var states = new List<FactionState> { new FactionState { Tag = "METC" }, a };
            Assert.True(PendingFleetResolver.HasPendingFleet(states, "F1"));
            Assert.False(PendingFleetResolver.HasPendingFleet(states, "F2"));
            Assert.False(PendingFleetResolver.HasPendingFleet(states, null));
        }
    }
}
