using System;
using System.Collections.Generic;
using System.IO;
using Factions.Core;
using Factions.Wire;
using FactionsUI;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The remainder of the UI wire bundle: the campaigns snapshot's terms and hold reasons (KM-5,
    /// MAP-5), the yard a doctrine line builds at (PRD-9), the hull bill on build and doctrine hull
    /// rows (PRD-6), and the ores a Mine hub can reach (PRD-2) -- each message's round trip, the
    /// reading an older reader still gets, and the words the client makes of them.
    /// </summary>
    public class UiCampaignDoctrineOrderTests
    {
        /// <summary>Bytes a newer writer appends inside each framed record; 0 except in the
        /// newer-peer run (WireNewerPeerTests).</summary>
        private static int NewerTail
        {
            get { return WireFrame.SimulatedNewerFields == null ? 0 : WireFrame.SimulatedNewerFields.Length; }
        }

        // ---- campaigns snapshot ----------------------------------------------------------------

        private static List<WireCampaign> TwoCampaigns()
        {
            return new List<WireCampaign>
            {
                new WireCampaign { FocusId = "player:raid:N7", Kind = 0, TargetNodeId = "N7", TargetNodeName = "Kor Mine", PlayerIssued = true, Hold = 2 },
                new WireCampaign { FocusId = "player:defend:node:N1", Kind = 2, TargetNodeId = "N1", PlayerIssued = true, Hold = 4 },
            };
        }

        [Fact]
        public void CampaignsSnapshot_RoundTripsTheTermsAndEachHold()
        {
            var terms = new WireCampaignTerms { Treasury = 12345, DurationSeconds = 6 * 3600, DefendCostPerCircuit = 1500 };
            byte[] data = FactionsWire.WriteCampaignsSnapshot("EXP", 3, 1000, 2000, TwoCampaigns(), terms);

            string tag; int cap; long raid, conquer;
            List<WireCampaign> read;
            WireCampaignTerms readTerms;
            Assert.True(FactionsWire.TryReadCampaignsSnapshot(data, out tag, out cap, out raid, out conquer, out read, out readTerms));
            Assert.Equal("EXP", tag);
            Assert.Equal(1000L, raid);
            Assert.True(readTerms.Sent);
            Assert.Equal(12345L, readTerms.Treasury);
            Assert.Equal(6L * 3600, readTerms.DurationSeconds);
            Assert.Equal(1500L, readTerms.DefendCostPerCircuit);
            Assert.Equal(2, read.Count);
            Assert.Equal(2, read[0].Hold);
            Assert.Equal(4, read[1].Hold);
            Assert.Equal("Kor Mine", read[0].TargetNodeName);

            // The reader that predates the block still reads the list.
            List<WireCampaign> legacy;
            Assert.True(FactionsWire.TryReadCampaignsSnapshot(data, out tag, out cap, out raid, out conquer, out legacy));
            Assert.Equal(2, legacy.Count);
        }

        [Fact]
        public void CampaignsSnapshot_FromAServerWithoutTheBlock_ReadsNotSentAndNoHold()
        {
            byte[] full = FactionsWire.WriteCampaignsSnapshot("EXP", 3, 1000, 2000, TwoCampaigns(),
                new WireCampaignTerms { Treasury = 1, DurationSeconds = 1, DefendCostPerCircuit = 1 });
            // The appended block is 3 longs plus one byte per campaign, each a framed record (+1).
            byte[] old = new byte[full.Length - (3 * 8 + 2 * (1 + 1 + NewerTail))];
            Array.Copy(full, old, old.Length);

            string tag; int cap; long raid, conquer;
            List<WireCampaign> read;
            WireCampaignTerms terms;
            Assert.True(FactionsWire.TryReadCampaignsSnapshot(old, out tag, out cap, out raid, out conquer, out read, out terms));
            Assert.False(terms.Sent);
            Assert.Equal(0, read[0].Hold);
            Assert.Equal(0, read[1].Hold);
        }

        [Fact]
        public void WireHold_MirrorsCoreCampaignHold()
        {
            Assert.Equal(0, (byte)CampaignHold.None);
            Assert.Equal(1, (byte)CampaignHold.NoTarget);
            Assert.Equal(2, (byte)CampaignHold.Treasury);
            Assert.Equal(3, (byte)CampaignHold.Budget);
            Assert.Equal(4, (byte)CampaignHold.NoShips);
            foreach (CampaignHold h in Enum.GetValues(typeof(CampaignHold)))
                Assert.Equal(h == CampaignHold.None, CampaignText.HoldLine((byte)h, false, 0).Length == 0);
        }

        [Fact]
        public void HoldLine_SaysWhatIsMissing()
        {
            Assert.Equal("Held: the treasury holds less than one strike (1,000 cr).", CampaignText.HoldLine(2, false, 1000));
            Assert.Equal("Held: the treasury holds less than one circuit.", CampaignText.HoldLine(2, true, 0));
            Assert.Contains("spending limit for strikes", CampaignText.HoldLine(3, false, 0));
            Assert.Contains("patrol ship", CampaignText.HoldLine(4, true, 0));
            Assert.Contains("combat ship", CampaignText.HoldLine(4, false, 0));
            Assert.Equal("no ships", CampaignText.HoldShort(4));
            Assert.Equal("", CampaignText.HoldShort(0));
        }

        [Fact]
        public void StrikeAndDefendBodies_StateTheTreasuryAndTheDuration()
        {
            var terms = new WireCampaignTerms { Sent = true, Treasury = 500, DurationSeconds = 6 * 3600, DefendCostPerCircuit = 1500 };

            string strike = ConfirmText.StrikeBody(false, "Kor Mine", "[ABC]", 1000, true, terms);
            Assert.Contains("Cost: 1,000 cr from the faction account per strike", strike);
            Assert.Contains("it holds 500 cr, so none is sent until it covers one", strike);
            Assert.Contains("It stands for 6 h 00 min unless you cancel it.", strike);
            Assert.DoesNotContain("six hours", strike);

            string defend = ConfirmText.DefendBody("Home", terms);
            Assert.Contains("Cost: 1,500 cr from the faction account per circuit", defend);
            Assert.DoesNotContain("not sent to this window", defend);
            Assert.Contains("It stands for 6 h 00 min", defend);

            // An older server: the bodies read as they did.
            Assert.Contains("not sent to this window", ConfirmText.DefendBody("Home", default(WireCampaignTerms)));
            Assert.Contains("Campaigns window shows when",
                ConfirmText.StrikeBody(false, "X", "[ABC]", 1000, true, default(WireCampaignTerms)));
            // The price not known yet is never offered as a war at 0, terms or not.
            Assert.Contains("not known yet", ConfirmText.StrikeBody(false, "X", "[ABC]", 0, false, terms));
        }

        // ---- doctrine snapshot -----------------------------------------------------------------

        [Fact]
        public void FleetDoctrineSnapshot_RoundTripsEachLinesBuildYard()
        {
            var lines = new List<WireDoctrineLine>
            {
                new WireDoctrineLine { Id = "L1", PrefabId = "Hauler", Building = 3, BuildNodeId = "N2", BuildNodeName = "Kirkwood Yard", BuildYards = 2 },
                new WireDoctrineLine { Id = "L2", PrefabId = "Gunship" },
            };
            byte[] data = FactionsWire.WriteFleetDoctrineSnapshot("EXP", 8, 4, lines,
                new List<WireDoctrinePressureRow>(), new List<WireFleetCensusRow>());

            string tag; int cap, revision;
            List<WireDoctrineLine> read;
            List<WireDoctrinePressureRow> unlined;
            List<WireFleetCensusRow> census;
            List<WireHullRefitRow> refits;
            Assert.True(FactionsWire.TryReadFleetDoctrineSnapshot(data, out tag, out cap, out revision, out read,
                out unlined, out census, out refits));
            Assert.Equal("N2", read[0].BuildNodeId);
            Assert.Equal("Kirkwood Yard", read[0].BuildNodeName);
            Assert.Equal(2, read[0].BuildYards);
            Assert.Equal("", read[1].BuildNodeId);
            Assert.Equal(0, read[1].BuildYards);
            Assert.Empty(refits);

            // The block is the last thing written: cut it off and the lines read without a yard.
            // One framed record per line (+1 each).
            int block = 1 + (1 + 2) + (1 + "Kirkwood Yard".Length) + 4 + 1 + (1 + 1 + 4) + 2 * NewerTail;
            byte[] old = new byte[data.Length - block];
            Array.Copy(data, old, old.Length);
            Assert.True(FactionsWire.TryReadFleetDoctrineSnapshot(old, out tag, out cap, out revision, out read,
                out unlined, out census, out refits));
            Assert.Null(read[0].BuildNodeId);
            Assert.Equal(3, read[0].Building);
        }

        [Fact]
        public void BuildingAt_NamesTheYard_AndHowManyOthers()
        {
            Assert.Equal("building 2", CampaignText.BuildingAt(2, null, null, 0));
            Assert.Equal("building 2 at Kirkwood Yard", CampaignText.BuildingAt(2, "Kirkwood Yard", "N2", 1));
            Assert.Equal("building 3 at Kirkwood Yard and 1 other yard", CampaignText.BuildingAt(3, "Kirkwood Yard", "N2", 2));
            Assert.Equal("building 4 at unnamed node and 2 other yards", CampaignText.BuildingAt(4, "", "N2", 3));
        }

        // ---- hull bill -------------------------------------------------------------------------

        private static List<WireBuildPrefab> TwoHulls()
        {
            return new List<WireBuildPrefab>
            {
                new WireBuildPrefab
                {
                    PrefabId = "Hauler", Roles = new[] { "Trade" }, BomUnits = 1240, CanFlyFromHere = true,
                    Bill = new[]
                    {
                        new WireBillLine { Key = "Comp:Construction", Need = 240, Have = 500 },
                        new WireBillLine { Key = "Comp:SteelPlate", Need = 1000, Have = 600 },
                    },
                },
                new WireBuildPrefab { PrefabId = "Bare", Roles = new[] { "Trade" } },
            };
        }

        private static void AssertBills(List<WireBuildPrefab> read)
        {
            Assert.Equal(2, read[0].Bill.Length);
            Assert.Equal("Comp:SteelPlate", read[0].Bill[1].Key);
            Assert.Equal(1000L, read[0].Bill[1].Need);
            Assert.Equal(600L, read[0].Bill[1].Have);
            Assert.Empty(read[1].Bill);
        }

        [Fact]
        public void BuildOptions_RoundTripEachHullsBill()
        {
            byte[] data = FactionsWire.WriteBuildOptions("N1", new List<string> { "Trade" }, TwoHulls());
            string nodeId; List<string> roles; List<WireBuildPrefab> read;
            Assert.True(FactionsWire.TryReadBuildOptions(data, out nodeId, out roles, out read));
            AssertBills(read);

            // The bills are appended after the list: one framed record per hull holding a count and
            // one framed (key, need, have) per line.
            // The per-request cap (FAC-642) trails the bills as one int, so it goes with them.
            int block = 1 + 4 + 1 + (1 + "Comp:Construction".Length + 16) + 1 + (1 + "Comp:SteelPlate".Length + 16) + 1 + 4 + 4 * NewerTail
                        + 4;
            byte[] old = new byte[data.Length - block];
            Array.Copy(data, old, old.Length);
            Assert.True(FactionsWire.TryReadBuildOptions(old, out nodeId, out roles, out read));
            Assert.Null(read[0].Bill);
            Assert.Equal(1240L, read[0].BomUnits);
        }

        [Fact]
        public void FleetDoctrineOptions_RoundTripEachHullsBill()
        {
            byte[] data = FactionsWire.WriteFleetDoctrineOptions(new List<string> { "Trade" },
                new List<WireOrderOption> { new WireOrderOption { Id = "N1", Label = "Yard", Flags = 2 } }, TwoHulls());
            List<string> roles; List<WireOrderOption> scopes; List<WireBuildPrefab> read;
            Assert.True(FactionsWire.TryReadFleetDoctrineOptions(data, out roles, out scopes, out read));
            AssertBills(read);
            Assert.Null(scopes[0].Ores);
        }

        [Fact]
        public void QueueBody_ListsTheBill_ShortFirst()
        {
            string body = ConfirmText.QueueBody("Hauler", "Kepler (N1)", 1240, true, TwoHulls()[0].Bill, null);
            Assert.Contains("Needs 2 items, 1 short:", body);
            int steel = body.IndexOf("Steel Plate (component): 600 of 1,000, 400 short", StringComparison.Ordinal);
            int construction = body.IndexOf("Construction (component): 500 of 240, covered", StringComparison.Ordinal);
            Assert.True(steel >= 0 && construction > steel, body);
            Assert.Contains("collects what is short as it arrives", body);
            // No bill: the body without one.
            Assert.Equal(ConfirmText.QueueBody("Hauler", "N1", 1240, true), ConfirmText.QueueBody("Hauler", "N1", 1240, true, null, null));
        }

        // ---- mine hub ores ---------------------------------------------------------------------

        [Fact]
        public void StandingOrderOptions_RoundTripEachHubsOres()
        {
            var nodes = new List<WireOrderOption>
            {
                new WireOrderOption
                {
                    Id = "N246", Label = "Rockhaven", Flags = 1,
                    Ores = new[] { new WireCatchmentOre { Key = "Ore:Iron", Deposits = 3 }, new WireCatchmentOre { Key = "Ore:Nickel", Deposits = 1 } },
                },
                new WireOrderOption { Id = "N600", Label = "Kirkwood Yard", Flags = 2 },
            };
            byte[] data = FactionsWire.WriteStandingOrderOptions(nodes);

            List<WireOrderOption> read;
            Assert.True(FactionsWire.TryReadStandingOrderOptions(data, out read));
            Assert.Equal(2, read[0].Ores.Length);
            Assert.Equal("Ore:Iron", read[0].Ores[0].Key);
            Assert.Equal(3, read[0].Ores[0].Deposits);
            Assert.Empty(read[1].Ores);

            // One framed record per hub holding a count and one framed (key, deposits) per ore.
            byte[] old = new byte[data.Length - (1 + 4 + 1 + (1 + 8 + 4) + 1 + (1 + 10 + 4) + 1 + 4 + 4 * NewerTail)];
            Array.Copy(data, old, old.Length);
            Assert.True(FactionsWire.TryReadStandingOrderOptions(old, out read));
            Assert.Null(read[0].Ores);
            Assert.Equal(1, read[0].Flags);
        }

        [Fact]
        public void OresInReach_AndAddOre_BuildTheWeightList()
        {
            var ores = new[]
            {
                new WireCatchmentOre { Key = "Ore:Iron", Deposits = 3 },
                new WireCatchmentOre { Key = "Ore:Nickel", Deposits = 1 },
            };
            Assert.Equal("In reach: Iron (3 deposits), Nickel (1 deposit)", CampaignText.OresInReach(ores));
            Assert.Equal("In reach: Iron (3 deposits) and 1 more", CampaignText.OresInReach(ores, max: 1));
            Assert.Equal("", CampaignText.OresInReach(null));

            Assert.Equal("Iron:1", CampaignText.AddOre("", "Iron"));
            Assert.Equal("Iron:50, Nickel:1", CampaignText.AddOre("Iron:50", "Nickel"));
            Assert.Equal("Iron:50", CampaignText.AddOre("Iron:50", "iron"));
        }
    }
}
