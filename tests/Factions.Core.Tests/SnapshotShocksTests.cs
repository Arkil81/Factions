using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Factions.Api;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// <c>/api/shocks</c> reads <c>shocks.json</c> from the shared data directory through Core's own
    /// <see cref="FactionStore.LoadShocks"/>. The file is written here by <see cref="FactionStore.SaveShocks"/>,
    /// the host's writer, so these tests also pin that the two sides agree about the layout.
    /// </summary>
    public class SnapshotShocksTests : IDisposable
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

        private readonly string _root;
        private readonly string _dataDir;
        private readonly string _instanceDir;

        public SnapshotShocksTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "shocks-api-" + Guid.NewGuid().ToString("N"));
            _dataDir = Path.Combine(_root, "awl-shared", "Factions");
            _instanceDir = Path.Combine(_root, "Instance", "Factions");
            Directory.CreateDirectory(_dataDir);
            Directory.CreateDirectory(_instanceDir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch (IOException) { }
        }

        private static ShockProjectionDoc Projection()
        {
            return new ShockProjectionDoc
            {
                Modifiers = new List<ShockProjectedModifierDoc>
                {
                    new ShockProjectedModifierDoc
                    {
                        Channel = ShockChannel.OreYield,
                        Scope = ShockScopeDoc.From(ShockScope.Faction("IMPR")),
                        Peak = 1.6,
                    },
                    new ShockProjectedModifierDoc
                    {
                        Channel = ShockChannel.StandingBias,
                        Scope = ShockScopeDoc.From(ShockScope.Pair("IMPR", "UVCO")),
                        Peak = -0.2,
                    },
                },
                Nodes = 4,
                OrePerHour = 120.5,
                Crossings = 1,
                Breaker = "floor",
                BreakerUtc = Now.AddHours(30),
            };
        }

        [Fact]
        public void NoShocksFile_IsADryEngineWithAnEmptyWindow_NotAnError()
        {
            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                ShocksSnapshotDto shocks = svc.GetShocks(Now);

                Assert.False(shocks.FilePresent);
                Assert.Null(shocks.ReadError);
                Assert.Equal("dry", shocks.Mode);
                Assert.True(shocks.Dry);
                Assert.False(shocks.GrantsArmed);
                Assert.False(shocks.ActsArmed);
                Assert.Null(shocks.Latest);
                Assert.Empty(shocks.Samples);
                Assert.Empty(shocks.Active);
                Assert.Empty(shocks.History);
                Assert.Null(shocks.StartedUtc);

                // Every declared indicator is listed, unread.
                Assert.Equal(StagnationIndicators.Count, shocks.Indicators.Count);
                Assert.All(shocks.Indicators, i => Assert.Null(i.Stillness));

                // The shipped tuning: 72 h of 30 min beats.
                Assert.Equal(0.6, shocks.Tuning.TriggerIndex);
                Assert.Equal(72.0, shocks.Tuning.WindowHours);
                Assert.Equal(30.0, shocks.Tuning.BeatMinutes, 6);
                Assert.Equal(144, shocks.Tuning.SampleCap);
            }
        }

        [Fact]
        public void Window_IsServedOldestFirst_AndTheNewestSampleBecomesTheIndicatorTable()
        {
            new FactionStore(_dataDir).SaveShocks(new ShocksDoc
            {
                Version = 1,
                Mode = ShockMode.Dry,
                Seed = 77,
                Tension = 0.42,
                StartedUtc = Now.AddHours(-2),
                Samples = new List<ShockSampleDoc>
                {
                    new ShockSampleDoc { Utc = Now.AddHours(-1), S = 0.5, T = 0.1, Churn = 0.9, Nodes = 40, Factions = 12 },
                    new ShockSampleDoc { Utc = Now.AddMinutes(-30), S = 0.71, T = 0.05, Churn = 1.0, Conc = 0.3,
                                         Entropy = 0.8, Bank = 0.25, Changes = 0, Nodes = 41, Moved = 0.001, Factions = 12 },
                },
                ShareMarks = new List<ShockShareMarkDoc> { new ShockShareMarkDoc { Utc = Now.AddHours(-2) } },
                Tallies = new Dictionary<string, Dictionary<string, double>>
                {
                    { "IMPR", new Dictionary<string, double> { { "Idle", 3.0 } } },
                },
            });

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                ShocksSnapshotDto shocks = svc.GetShocks(Now);

                Assert.True(shocks.FilePresent);
                Assert.Null(shocks.ReadError);
                Assert.Equal(77, shocks.Seed);
                Assert.Equal(0.42, shocks.Tension);
                Assert.Equal(Now.AddHours(-2), shocks.StartedUtc);
                Assert.Null(shocks.ArmedUtc);
                Assert.Equal(1, shocks.ShareMarks);
                Assert.Equal(1, shocks.TalliedFactions);

                Assert.Equal(new[] { Now.AddHours(-1), Now.AddMinutes(-30) }, shocks.Samples.Select(x => x.Utc).ToArray());
                Assert.NotNull(shocks.Latest);
                Assert.Equal(0.71, shocks.Latest.S);
                Assert.Equal(0, shocks.Latest.Changes);
                Assert.Equal(41, shocks.Latest.Nodes);

                ShockIndicatorDto churn = shocks.Indicators.Single(i => i.Key == "churn");
                Assert.Equal("BorderChurn", churn.Name);
                Assert.Equal(1.0, churn.Stillness);
                Assert.Equal(StagnationIndicators.Weight(StagnationIndicator.BorderChurn), churn.Weight);
                Assert.Null(shocks.Indicators.Single(i => i.Key == "mobility").Stillness);
                Assert.Null(shocks.Indicators.Single(i => i.Key == "price").Stillness);
                Assert.Equal(0.25, shocks.Indicators.Single(i => i.Key == "bank").Stillness);
            }
        }

        [Fact]
        public void Projection_CarriesEveryFamilysFields_AndTheActs()
        {
            new FactionStore(_dataDir).SaveShocks(new ShocksDoc
            {
                Version = 1,
                Active = new List<ShockActiveDoc>
                {
                    new ShockActiveDoc
                    {
                        Id = 1, Kind = ShockKind.Secession, Subjects = new[] { "IMPR" }, Phase = ShockPhase.Plateau,
                        BrewUtc = Now.AddHours(-2), OnsetUtc = Now.AddHours(-1), EndUtc = Now.AddDays(1), Dry = true,
                        Projection = new ShockProjectionDoc
                        {
                            ReferenceShift = -40, TargetShift = 250000, MinePerHour = 12.5, Convoys = 2, FoodPerHour = -3.25,
                            Node = "N-7", Resolved = "relief", Trait = "aggression", TraitDelta = -0.1, HoldLossPerDay = 0.05,
                            Seceding = 2, ActNodes = new List<string> { "N-1", "N-2" }, ActTo = "UNKN",
                        },
                    },
                    new ShockActiveDoc
                    {
                        Id = 2, Kind = ShockKind.Succession, Subjects = new[] { "UVCO" }, Phase = ShockPhase.Plateau,
                        BrewUtc = Now.AddHours(-2), OnsetUtc = Now.AddHours(-1), EndUtc = Now.AddDays(1), Dry = true,
                        Projection = new ShockProjectionDoc { Trait = "mercantilism", TraitDelta = 0.2, SettleValue = 0.85 },
                    },
                },
            });

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                ShocksSnapshotDto shocks = svc.GetShocks(Now);
                ShockProjectionDto p = shocks.Active.Single(a => a.Id == 1).Projection;
                Assert.Equal(-40, p.ReferenceShift);
                Assert.Equal(250000, p.TargetShift);
                Assert.Equal(12.5, p.MinePerHour);
                Assert.Equal(2, p.Convoys);
                Assert.Equal(-3.25, p.FoodPerHour);
                Assert.Equal("N-7", p.Node);
                Assert.Equal("relief", p.Resolved);
                Assert.Equal("aggression", p.Trait);
                Assert.Equal(-0.1, p.TraitDelta);
                Assert.Equal(0.05, p.HoldLossPerDay);
                Assert.Equal(2, p.Seceding);
                Assert.Equal(new[] { "N-1", "N-2" }, p.ActNodes);
                Assert.Equal("UNKN", p.ActTo);
                Assert.Null(p.SettleValue);

                ShockProjectionDto s = shocks.Active.Single(a => a.Id == 2).Projection;
                Assert.Equal(0.85, s.SettleValue);
                Assert.Null(s.ActNodes);
                Assert.Null(s.ActTo);
                Assert.Equal(0.2, s.TraitDelta);
            }
        }

        [Fact]
        public void ActiveAndHistory_CarryPhaseTimes_DryMarks_AndProjections_WithEnumsAsText()
        {
            new FactionStore(_dataDir).SaveShocks(new ShocksDoc
            {
                Version = 1,
                Mode = "ARMED",
                GrantsArmed = true,
                Seq = 3,
                ArmedUtc = Now.AddDays(-1),
                Active = new List<ShockActiveDoc>
                {
                    new ShockActiveDoc
                    {
                        Id = 3,
                        Kind = ShockKind.FleetWindfall,
                        Subjects = new[] { "PIRT" },
                        Scope = ShockScopeDoc.From(ShockScope.Faction("PIRT")),
                        Phase = ShockPhase.Brewing,
                        BrewUtc = Now.AddHours(-1),
                        OnsetUtc = Now.AddHours(5),
                        EndUtc = Now.AddDays(2),
                        Magnitude = 0.4,
                        Cause = "pirate_strength=0.2",
                        Leverage = 1.7,
                        Dry = true,
                        Projection = new ShockProjectionDoc { Hulls = 3, Rank = 4 },
                    },
                    new ShockActiveDoc
                    {
                        Id = 2,
                        Kind = ShockKind.OreStrike,
                        Subjects = new[] { "IMPR" },
                        Phase = ShockPhase.Plateau,
                        BrewUtc = Now.AddDays(-1),
                        OnsetUtc = Now.AddHours(-12),
                        PlateauUtc = Now.AddHours(-8),
                        DecayUtc = Now.AddHours(20),
                        EndUtc = Now.AddHours(30),
                        Grants = new List<string> { "g1" },
                        Projection = Projection(),
                    },
                },
                History = new List<ShockHistoryDoc>
                {
                    new ShockHistoryDoc { Id = 1, Kind = ShockKind.EasyMoney, StartUtc = Now.AddDays(-5),
                                          EndUtc = Now.AddDays(-4), Reason = "expired", Dry = true,
                                          Projection = Projection() },
                    new ShockHistoryDoc { Id = 0, Kind = ShockKind.DiplomaticIncident, Subjects = new[] { "IMPR", "UVCO" },
                                          StartUtc = Now.AddDays(-3), EndUtc = Now.AddDays(-2), Reason = "breaker" },
                },
            });

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                ShocksSnapshotDto shocks = svc.GetShocks(Now);

                Assert.Equal("armed", shocks.Mode);
                Assert.False(shocks.Dry);
                Assert.True(shocks.GrantsArmed);
                Assert.False(shocks.ActsArmed);
                Assert.Equal(Now.AddDays(-1), shocks.ArmedUtc);

                Assert.Equal(new[] { 2L, 3L }, shocks.Active.Select(a => a.Id).ToArray());
                ShockActiveDto strike = shocks.Active[0];
                Assert.Equal("OreStrike", strike.Kind);
                Assert.Equal("Plateau", strike.Phase);
                Assert.Null(strike.Scope);
                Assert.Equal(Now.AddHours(-8), strike.PlateauUtc);
                Assert.Equal(Now.AddHours(20), strike.DecayUtc);
                Assert.Equal(1, strike.Grants);
                Assert.False(strike.Dry);
                Assert.Equal(2, strike.Projection.Modifiers.Count);
                Assert.Equal("OreYield", strike.Projection.Modifiers[0].Channel);
                Assert.Equal("faction:IMPR", strike.Projection.Modifiers[0].Scope);
                Assert.False(strike.Projection.Modifiers[0].Additive);
                Assert.Equal("pair:IMPR>UVCO", strike.Projection.Modifiers[1].Scope);
                Assert.True(strike.Projection.Modifiers[1].Additive);
                Assert.Equal(-0.2, strike.Projection.Modifiers[1].Peak);
                Assert.Equal("floor", strike.Projection.Breaker);
                Assert.Equal(Now.AddHours(30), strike.Projection.BreakerUtc);

                ShockActiveDto windfall = shocks.Active[1];
                Assert.Equal("FleetWindfall", windfall.Kind);
                Assert.Equal("Brewing", windfall.Phase);
                Assert.Equal("faction:PIRT", windfall.Scope);
                Assert.Null(windfall.PlateauUtc);
                Assert.True(windfall.Dry);
                Assert.Equal("pirate_strength=0.2", windfall.Cause);
                Assert.Equal(3, windfall.Projection.Hulls);
                Assert.Empty(windfall.Projection.Modifiers);
                Assert.Null(windfall.Projection.BreakerUtc);

                // Newest first by end time.
                Assert.Equal(new[] { 0L, 1L }, shocks.History.Select(h => h.Id).ToArray());
                Assert.Equal("breaker", shocks.History[0].Reason);
                Assert.Equal(new[] { "IMPR", "UVCO" }, shocks.History[0].Subjects);
                Assert.Null(shocks.History[0].Projection);
                Assert.True(shocks.History[1].Dry);
                Assert.Equal("EasyMoney", shocks.History[1].Kind);
                Assert.Equal(4, shocks.History[1].Projection.Nodes);
                Assert.Empty(shocks.History[1].Subjects);
            }
        }

        [Fact]
        public void Tuning_IsReadFromTheInstanceDir()
        {
            File.WriteAllText(Path.Combine(_instanceDir, "tuning.json"),
                "{\"ShockTriggerIndex\":0.7,\"ShockTurbulenceLine\":0.5,\"ShockWindowHours\":24,\"ShockBeatMinutes\":60,\"ShockMaxActive\":3}");

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                ShocksSnapshotDto shocks = svc.GetShocks(Now);

                Assert.Equal(0.7, shocks.Tuning.TriggerIndex);
                Assert.Equal(0.5, shocks.Tuning.TurbulenceLine);
                Assert.Equal(24.0, shocks.Tuning.WindowHours);
                Assert.Equal(24, shocks.Tuning.SampleCap);
                Assert.Equal(3, shocks.Tuning.MaxActive);
            }
        }

        [Fact]
        public void UnreadableShocksFile_ReportsAReadError_AndReadsAsDry()
        {
            File.WriteAllText(Path.Combine(_dataDir, "shocks.json"), "{ not json");

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                ShocksSnapshotDto shocks = svc.GetShocks(Now);

                Assert.True(shocks.FilePresent);
                Assert.NotNull(shocks.ReadError);
                Assert.True(shocks.Dry);
                Assert.Empty(shocks.Samples);
            }
        }

        [Fact]
        public void ShocksFile_InTheInstanceDirOnly_IsNotRead()
        {
            // State never falls back to the instance directory: a copy there is a stale decoy.
            File.WriteAllText(Path.Combine(_instanceDir, "shocks.json"),
                "{\"Version\":1,\"Mode\":\"armed\",\"Seq\":9}");

            using (var svc = new SnapshotService(_dataDir, _instanceDir))
            {
                ShocksSnapshotDto shocks = svc.GetShocks(Now);

                Assert.False(shocks.FilePresent);
                Assert.True(shocks.Dry);
                Assert.Equal(0, shocks.Seq);
            }
        }
    }
}
