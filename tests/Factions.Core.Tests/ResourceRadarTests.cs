using System;
using System.Collections.Generic;
using System.Text;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class RadarDepositTests
    {
        [Theory]
        [InlineData(64, 2)]
        [InlineData(128, 2)]
        [InlineData(256, 3)]
        [InlineData(512, 4)]
        [InlineData(1024, -1)]
        public void ARockIsSampledOnAGridSizedToItself(int sizeM, int lod)
        {
            Assert.Equal(lod, RadarDeposits.RockLod(sizeM));
            if (lod >= 0) Assert.InRange(sizeM >> lod, 1, 32);
        }

        [Fact] public void OneOreInOneBlockIsOneDepositThatLiesOnTheOre()
        {
            var samples = new List<RadarSample>();
            for (int x = 0; x < 40; x += 4) samples.Add(new RadarSample(x, 8, 8, 5));
            RadarSample only = Assert.Single(RadarDeposits.Fold(samples, 64));
            Assert.Contains(only, samples);
            Assert.InRange(only.X, 16, 20);
        }

        [Fact] public void DifferentOresAndDifferentBlocksStayApart()
        {
            var samples = new List<RadarSample>
            {
                new RadarSample(0, 0, 0, 5), new RadarSample(4, 0, 0, 5), new RadarSample(0, 0, 0, 6),
                new RadarSample(64, 0, 0, 5), new RadarSample(0, 64, 0, 5), new RadarSample(0, 0, 64, 5),
            };
            Assert.Equal(5, RadarDeposits.Fold(samples, 64).Count);
        }

        [Fact] public void NoSamplesMakeNoDeposits()
        {
            Assert.Empty(RadarDeposits.Fold(new List<RadarSample>(), 64));
            Assert.Empty(RadarDeposits.Fold(null, 64));
        }
    }

    public class RadarSectorTests
    {
        [Fact] public void APlanetOutOfReachLeavesTheScanSlotFree()
        {
            Assert.True(RadarSector.PlanetInReach(60000, 60000));
            Assert.True(RadarSector.PlanetInReach(61000, 60000));
            Assert.False(RadarSector.PlanetInReach(61001, 60000));
        }

        [Fact] public void DotsAreNearestFirstAndBounded()
        {
            var points = new List<RadarPoint>();
            for (int i = 500; i > 0; i--) points.Add(new RadarPoint(i * 64 + 1, 0, 0, "Iron"));
            List<RadarPoint> dots = RadarSector.Nearest(points, 0, 0, 0, RadarSector.MaxDots);
            Assert.Equal(RadarSector.MaxDots, dots.Count);
            Assert.Equal(65, dots[0].X);
            Assert.Equal(RadarSector.MaxDots * 64 + 1, dots[dots.Count - 1].X);
        }

        [Fact] public void OneBlockGivesOneDotPerOreAndIceRocksStayApart()
        {
            var points = new List<RadarPoint>
            {
                new RadarPoint(10, 0, 0, "Ice"), new RadarPoint(20, 0, 0, "Ice"), new RadarPoint(10, 0, 0, "Iron"),
                new RadarPoint(1000, 0, 0, "Ice"), new RadarPoint(-10, 0, 0, "Ice"),
            };
            List<RadarPoint> dots = RadarSector.Nearest(points, 0, 0, 0, 10);
            Assert.Equal(4, dots.Count);
            Assert.Equal(3, dots.FindAll(p => p.Ore == "Ice").Count);
        }

        [Fact] public void OnlyALonePlayersResultIsWithheldByTheMod()
        {
            Assert.True(RadarSector.ModWithholds(0));
            Assert.True(RadarSector.ModWithholds(1));
            Assert.False(RadarSector.ModWithholds(2));
        }

        [Fact] public void TheTallyNamesTheOresMostFirst()
        {
            var points = new List<RadarPoint>
            {
                new RadarPoint(0, 0, 0, "Iron"), new RadarPoint(0, 0, 0, "Ice"), new RadarPoint(1, 0, 0, "Ice"), new RadarPoint(0, 0, 0, "Cobalt"),
            };
            Assert.Equal("Ice:2,Cobalt:1,Iron:1", RadarSector.Tally(points));
            Assert.Equal("", RadarSector.Tally(new List<RadarPoint>()));
        }

        [Fact] public void NothingFoundIsNoDots()
        {
            Assert.Empty(RadarSector.Nearest(null, 0, 0, 0, 10));
            Assert.Empty(RadarSector.Nearest(new List<RadarPoint>(), 0, 0, 0, 10));
        }
    }

    public class RadarSweepTests
    {
        [Fact] public void DepthCellsCoverTheDeepestOreWithOneCellOfMargin()
        {
            Assert.Equal(1, RadarSweep.DepthCells(0, 32));
            Assert.Equal(3, RadarSweep.DepthCells(40, 32));
            Assert.Equal(3, RadarSweep.DepthCells(64, 32));
            Assert.Equal(-1, RadarSweep.DepthCells(double.PositiveInfinity, 32));
            Assert.Equal(-1, RadarSweep.DepthCells(double.NaN, 32));
            Assert.Equal(-1, RadarSweep.DepthCells(-1, 32));
        }

        [Fact] public void OnlyCellsNearTheSurfaceAreReadAndTheSkyNever()
        {
            // One vertical column: sky, a surface cell, then rock all the way down.
            byte[] content = { 0, 0, 0, 128, 255, 255, 255, 255, 255, 255 };
            var near = new byte[10];
            var scratch = new byte[10];
            int count = RadarSweep.MarkCandidates(content, 1, 1, 10, 2, near, scratch);
            Assert.Equal(3, count);
            Assert.Equal(new byte[] { 0, 0, 0, 1, 1, 1, 0, 0, 0, 0 }, near);
        }

        [Fact] public void AnUnboundedDepthReadsEverySolidCell()
        {
            byte[] content = { 0, 0, 0, 128, 255, 255, 255, 255, 255, 255 };
            var near = new byte[10];
            int count = RadarSweep.MarkCandidates(content, 1, 1, 10, -1, near, new byte[10]);
            Assert.Equal(7, count);
            Assert.Equal(new byte[] { 0, 0, 0, 1, 1, 1, 1, 1, 1, 1 }, near);
        }

        [Fact] public void SolidRockWithNoSurfaceNearbyIsNeverRead()
        {
            var content = new byte[27];
            for (int i = 0; i < content.Length; i++) content[i] = RadarSweep.Full;
            Assert.Equal(0, RadarSweep.MarkCandidates(content, 3, 3, 3, 1, new byte[27], new byte[27]));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(3)]
        public void TheSeparableDilationMatchesABruteForceChebyshevBall(int k)
        {
            const int nx = 7, ny = 5, nz = 6;
            int n = nx * ny * nz;
            var rng = new Random(717 + k);
            var content = new byte[n];
            for (int i = 0; i < n; i++)
            {
                int r = rng.Next(10);
                content[i] = r == 0 ? (byte)0 : r == 1 ? (byte)90 : RadarSweep.Full;
            }
            var near = new byte[n];
            int count = RadarSweep.MarkCandidates(content, nx, ny, nz, k, near, new byte[n]);
            int expected = 0;
            for (int z = 0; z < nz; z++)
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++)
                    {
                        int i = x + nx * (y + ny * z);
                        bool surface = false;
                        for (int dz = -k; dz <= k && !surface; dz++)
                            for (int dy = -k; dy <= k && !surface; dy++)
                                for (int dx = -k; dx <= k && !surface; dx++)
                                {
                                    int X = x + dx, Y = y + dy, Z = z + dz;
                                    if (X < 0 || Y < 0 || Z < 0 || X >= nx || Y >= ny || Z >= nz) continue;
                                    if (content[X + nx * (Y + ny * Z)] < RadarSweep.Full) surface = true;
                                }
                        byte want = surface && content[i] > 0 ? (byte)1 : (byte)0;
                        Assert.Equal(want, near[i]);
                        expected += want;
                    }
            Assert.Equal(expected, count);
        }
    }

    public class RadarBlipClustersTests
    {
        private static RadarBlip B(string name, float x, float y, double d) { return new RadarBlip(name, x, y, d); }

        [Fact] public void TouchingCellsOfOneOreAreOneDotAtTheNearestCell()
        {
            var raw = new List<RadarBlip> { B("Cobalt", 10, 10, 900), B("Cobalt", 13, 10, 700), B("Cobalt", 16, 10, 800) };
            List<RadarBlip> dots = RadarBlipClusters.Cluster(raw, 4f, 256, true);
            Assert.Single(dots);
            Assert.Equal("Cobalt", dots[0].Name);
            Assert.Equal(700, dots[0].Distance);
            Assert.Equal(13f, dots[0].X);
            Assert.Equal(3, dots[0].Count);
        }

        [Fact] public void DifferentOresInOnePlaceStayApartAndSoDoDistantDeposits()
        {
            var raw = new List<RadarBlip> { B("Cobalt", 10, 10, 500), B("Iron", 10, 10, 500), B("Cobalt", -60, 40, 2500) };
            List<RadarBlip> dots = RadarBlipClusters.Cluster(raw, 4f, 256, true);
            Assert.Equal(3, dots.Count);
            Assert.Equal(2500, dots[2].Distance);
        }

        [Fact] public void ALargeIceDepositIsAnIceLakeOnAPlanetAndIceInSpace()
        {
            var raw = new List<RadarBlip>();
            for (int i = 0; i < RadarBlipClusters.IceLakeCells; i++) raw.Add(B("Ice", i * 0.5f, 0, 1000 + i));
            Assert.Equal("Ice Lake", RadarBlipClusters.Cluster(raw, 4f, 256, true)[0].Name);
            Assert.Equal("Ice", RadarBlipClusters.Cluster(raw, 4f, 256, false)[0].Name);
            raw.RemoveAt(0);
            Assert.Equal("Ice", RadarBlipClusters.Cluster(raw, 4f, 256, true)[0].Name);
        }

        [Fact] public void TheCapKeepsTheNearestDots()
        {
            var raw = new List<RadarBlip>();
            for (int i = 0; i < 10; i++) raw.Add(B("Gold", i * 20f - 90f, 0, 3000 - i * 100));
            List<RadarBlip> dots = RadarBlipClusters.Cluster(raw, 4f, 3, true);
            Assert.Equal(3, dots.Count);
            Assert.Equal(new double[] { 2100, 2200, 2300 }, new[] { dots[0].Distance, dots[1].Distance, dots[2].Distance });
        }

        [Fact] public void ACarpetOfOreCellsIsOneDotNotThousands()
        {
            // A surface mineral the mod counts as ore, everywhere around the ship at a 32 m stride.
            var raw = new List<RadarBlip>();
            for (int x = -90; x <= 90; x++)
                for (int y = -90; y <= 90; y++)
                    raw.Add(B("Basalt", x, y, Math.Sqrt(x * x + y * y) * 30));
            Assert.Single(RadarBlipClusters.Cluster(raw, RadarBlipClusters.DotUnits, RadarBlipClusters.MaxDots, true));
        }
    }

    public class RadarRecipientsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);

        private static List<ulong> To(RadarRecipients r, string header, long block, DateTime at)
        {
            var into = new List<ulong>();
            r.Recipients(header, block, at, into);
            into.Sort();
            return into;
        }

        [Fact] public void APingResultGoesToTheAskerOnlyNotToEveryoneWatching()
        {
            var r = new RadarRecipients();
            r.Observe("SONAR_HEARTBEAT", 42, 1001, T0);
            r.Observe("SONAR_HEARTBEAT", 42, 1002, T0);
            r.Observe("SONAR_PING_REQUEST", 42, 1001, T0);
            Assert.Equal(new ulong[] { 1001 }, To(r, "SONAR_TELEMETRY", 42, T0.AddSeconds(1)));
        }

        [Fact] public void AResultAfterTheRequestWasAnsweredGoesToTheCockpitsViewers()
        {
            var r = new RadarRecipients();
            r.Observe("SONAR_PING_REQUEST", 42, 1001, T0);
            Assert.Equal(new ulong[] { 1001 }, To(r, "SONAR_TELEMETRY", 42, T0.AddSeconds(10)));
            r.Observe("SONAR_HEARTBEAT", 42, 1001, T0.AddSeconds(11));
            Assert.Equal(new ulong[] { 1001 }, To(r, "SONAR_TELEMETRY", 42, T0.AddSeconds(12)));
        }

        [Fact] public void LiveTelemetryGoesToRecentViewersOfThatCockpitOnly()
        {
            var r = new RadarRecipients();
            r.Observe("ORE_HEARTBEAT", 42, 1001, T0);
            r.Observe("ORE_HEARTBEAT", 43, 1002, T0);
            r.Observe("ORE_HEARTBEAT", 42, 1003, T0.AddSeconds(-10));
            Assert.Equal(new ulong[] { 1001 }, To(r, "ORE_TELEMETRY", 42, T0.AddSeconds(1)));
            Assert.Equal(new ulong[] { 1002 }, To(r, "SYNC_RANGE_TO_CLIENT", 43, T0.AddSeconds(1)));
        }

        [Fact] public void APacketNobodyIsLookingAtGoesNowhere()
        {
            var r = new RadarRecipients();
            r.Observe("ORE_HEARTBEAT", 42, 1001, T0);
            Assert.Empty(To(r, "ORE_TELEMETRY", 42, T0.AddSeconds(30)));
            Assert.Empty(To(r, "ORE_TELEMETRY", 99, T0));
        }

        [Fact] public void PruningForgetsOnlyWhatIsPastItsWindow()
        {
            var r = new RadarRecipients();
            r.Observe("SONAR_PING_REQUEST", 42, 1001, T0);
            r.Observe("ORE_HEARTBEAT", 43, 1002, T0.AddSeconds(20));
            r.Prune(T0.AddSeconds(21));
            Assert.Equal(1, r.ViewedBlocks);
            Assert.Equal(1, r.PendingRequests);
            r.Prune(T0.AddMinutes(5));
            Assert.Equal(0, r.ViewedBlocks);
            Assert.Equal(0, r.PendingRequests);
        }

        [Fact] public void TheHeaderAndCockpitAreReadOffTheModsPacket()
        {
            string header;
            long block;
            Assert.True(RadarRecipients.TryParseHeader(Encoding.UTF8.GetBytes("SONAR_TELEMETRY:123456789012:<?xml ...>"), out header, out block));
            Assert.Equal("SONAR_TELEMETRY", header);
            Assert.Equal(123456789012L, block);
            Assert.True(RadarRecipients.TryParseHeader(Encoding.UTF8.GetBytes("SYNC_RANGE_TO_CLIENT:-77:250"), out header, out block));
            Assert.Equal(-77L, block);
            Assert.False(RadarRecipients.TryParseHeader(Encoding.UTF8.GetBytes("sonar:1:x"), out header, out block));
            Assert.False(RadarRecipients.TryParseHeader(Encoding.UTF8.GetBytes("SONAR_TELEMETRY:abc:x"), out header, out block));
            Assert.False(RadarRecipients.TryParseHeader(Encoding.UTF8.GetBytes("SONAR_TELEMETRY:12"), out header, out block));
            Assert.False(RadarRecipients.TryParseHeader(Encoding.UTF8.GetBytes("SONAR_TELEMETRY:0:x"), out header, out block));
            Assert.False(RadarRecipients.TryParseHeader(new byte[] { 0xEF, 0xBB, 0xBF, 0x41 }, out header, out block));
        }
    }
}
