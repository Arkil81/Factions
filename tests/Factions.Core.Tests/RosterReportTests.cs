using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Wire;
using FactionsUI.Fleet;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A roster's report on the wire, and the words the client writes from it (FAC-750).</summary>
    public sealed class RosterReportTests
    {
        private static string Name(string key) { return UiText.Item(key); }

        private static string Amount(string key, long units) { return key.StartsWith("Gas:") ? units / 1000 + " kL" : units.ToString(); }

        private static WireRosterItem Item(string key, long units, long keep = 0) => new WireRosterItem { Key = key, Units = units, Keep = keep };

        private static WireRosterReport Report()
        {
            var trip = new WireRosterTrip
            {
                HourUtcTicks = 638000000000000000, Work = "Mining", Result = "Ship lost", Bad = true, NodeId = "N7", Place = "Kestrel",
                OtherTag = "UNGD", Trips = 3, Ships = 4, Lost = 1, Items = new[] { Item("Ore:Iron", 9000), Item("Ore:Stone", 40) },
                Value = 1200, Cost = 30, GasLitres = 5000, ReactorKg = 7, Rounds = 11, Fights = 2, Won = 1,
            };
            var total = new WireRosterTrip { Work = "Mining", Trips = 3 };
            return new WireRosterReport
            {
                RosterId = "R-005", WithHistory = true, Ok = true, Hours = 48,
                Status = new[] { new WireRosterStatusLine { Text = "Nothing to mine.", Warning = true }, new WireRosterStatusLine { Text = "2 ships parked." } },
                Fuel = new[] { Item("Gas:Hydrogen", 1_500_000, 2_000_000) }, Totals = new[] { total }, Rows = new[] { trip },
            };
        }

        [Fact]
        public void AReport_AndItsRequest_RoundTrip()
        {
            string id;
            bool history;
            Assert.True(FactionsWire.TryReadRosterReportRequest(FactionsWire.WriteRosterReportRequest("R-005", true), out id, out history));
            Assert.Equal(("R-005", true), (id, history));

            WireRosterReport back;
            Assert.True(FactionsWire.TryReadRosterReport(FactionsWire.WriteRosterReport(Report()), out back));
            Assert.Equal(("R-005", true, true, "", 48), (back.RosterId, back.WithHistory, back.Ok, back.Refusal, back.Hours));
            Assert.Equal("Nothing to mine.|2 ships parked.", string.Join("|", back.Status.Select(l => l.Text)));
            Assert.Equal(new[] { true, false }, back.Status.Select(l => l.Warning));
            Assert.Equal(("Gas:Hydrogen", 1_500_000L, 2_000_000L), (back.Fuel[0].Key, back.Fuel[0].Units, back.Fuel[0].Keep));
            Assert.Equal(("Mining", 3, 0L), (Assert.Single(back.Totals).Work, back.Totals[0].Trips, back.Totals[0].HourUtcTicks));
            WireRosterTrip t = Assert.Single(back.Rows);
            Assert.Equal((638000000000000000, "Mining", "Ship lost", true), (t.HourUtcTicks, t.Work, t.Result, t.Bad));
            Assert.Equal(("N7", "Kestrel", "UNGD"), (t.NodeId, t.Place, t.OtherTag));
            Assert.Equal((3, 4, 1, 1200L, 30L), (t.Trips, t.Ships, t.Lost, t.Value, t.Cost));
            Assert.Equal((5000L, 7L, 11L, 2, 1), (t.GasLitres, t.ReactorKg, t.Rounds, t.Fights, t.Won));
            Assert.Equal("Ore:Iron 9000, Ore:Stone 40", string.Join(", ", t.Items.Select(i => i.Key + " " + i.Units)));

            Assert.True(FactionsWire.TryReadRosterReport(
                FactionsWire.WriteRosterReport(new WireRosterReport { RosterId = "R-009", Refusal = "That roster is gone." }), out back));
            Assert.False(back.Ok);
            Assert.Empty(back.Rows);
        }

        /// <summary>The history of a roster at its row bound fits the codec's.</summary>
        [Fact]
        public void TheRowBound_FitsTheWire()
        {
            Assert.True(TestSupport.Tuning().RosterHistoryRows <= FactionsWire.MaxRosterTrips);
        }

        /// <summary>A player on an agent shard: the agent keeps the feature alive while the authority answers, and the
        /// authority grants it to a relayed client.</summary>
        [Fact]
        public void APlayerOnAnAgentShard_IsOfferedReports()
        {
            int protocol = FactionsWire.ProtocolVersion;
            Assert.True((UplinkFeatureSets.Grant(UplinkFeatureSets.AgentServed, false, protocol) & WireFeatures.RosterReport) != 0);
            Assert.True((UplinkFeatureSets.Grant(WireFeatures.RosterReport, true, protocol) & WireFeatures.RosterReport) != 0);
        }

        [Fact]
        public void Fuel_WantsAttentionUnderWhatDeparturesTake()
        {
            WireRosterReport r = Report();
            FieldText low = RosterReportText.Fuel(r, "Halcyon", Name, Amount);
            Assert.Equal(("Hydrogen 1500 kL", Tone.Attention), (low.Value, low.Tone));
            Assert.Equal("Held at Halcyon for departing ships:\nHydrogen 1500 kL held, 2000 kL wanted for the next departures", low.Tip);

            r.Fuel = new[] { Item("Gas:Hydrogen", 3_000_000, 2_000_000) };
            Assert.Equal(Tone.Good, RosterReportText.Fuel(r, "Halcyon", Name, Amount).Tone);
            r.Fuel = null;
            Assert.Equal("not counted", RosterReportText.Fuel(r, "Halcyon", Name, Amount).Value);
        }

        [Fact]
        public void ATripsCells_ReadAsWritten()
        {
            WireRosterTrip t = Report().Rows[0];
            Assert.Equal("Kestrel  [UNGD]", RosterReportText.Where(t));
            Assert.Equal("4, 1 lost", RosterReportText.Ships(t).Value);
            Assert.Equal("5 kL, 7 kg", RosterReportText.FuelUsed(t, Amount).Value);
            Assert.Equal("1 of 2 won", RosterReportText.Fights(t).Value);
            Assert.Equal("Iron (ore) 9000, Stone (ore) 40", RosterReportText.Goods(t, Name, Amount).Value);
            t.Items = t.Items.Concat(new[] { Item("Ore:Gold", 3) }).ToArray();
            Assert.Equal("Iron (ore) 9000, Stone (ore) 40, +1 more", RosterReportText.Goods(t, Name, Amount).Value);
            Assert.Equal("", RosterReportText.Where(new WireRosterTrip()));

            DateTime now = new DateTime(2026, 12, 31, 18, 5, 0);
            Assert.Equal("14:00", RosterReportText.When(now.Date.AddHours(14), now));
            Assert.Equal("Wed 14:00", RosterReportText.When(now.Date.AddHours(-10), now));
        }

        [Fact]
        public void TheIdleLine_TellsNoAnswerFromNoTrips()
        {
            Assert.Equal("Waiting for the server...", RosterReportText.Idle(null));
            WireRosterReport r = Report();
            r.Rows = new WireRosterTrip[0];
            Assert.Equal("No trip of this roster has ended in the last 48 hours.", RosterReportText.Idle(r));
            Assert.Equal("That roster is gone.", RosterReportText.Idle(new WireRosterReport { Refusal = "That roster is gone." }));
        }
    }
}
