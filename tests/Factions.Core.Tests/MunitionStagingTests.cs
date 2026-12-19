using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The pool a fleet's grids are armed from as they land (MunitionStaging): every hull
    /// its share, waves drawing on the same pool, and nothing handed out twice.</summary>
    public class MunitionStagingTests
    {
        private const string Nato = "NATO_25x184mm";

        private static Dictionary<string, long> Load(long n) { return new Dictionary<string, long> { { Nato, n } }; }

        [Fact]
        public void TheHullsInTransitTakeTheirShare_AndTheWavesTheRest()
        {
            // A 20-hull raid flies 4 in transit: each takes a twentieth, and a wave landing beside
            // them draws on what is left, not on the fleet's whole load again.
            var s = new MunitionStaging();
            s.Stage("K", "id", Load(200), 20);
            for (int i = 0; i < 4; i++) Assert.Equal(10, s.TakeShare("id")[Nato]);
            Assert.Equal(160, s.PoolOf("id")[Nato]);
            Assert.Equal(4, s.HoldingOf("id"));
            s.Stage("K#w1", "id", Load(200), 20);
            Assert.Equal("id", s.IdOf("K#w1"));
            Assert.Equal(160, s.PoolOf("id")[Nato]);
            for (int i = 0; i < 16; i++) Assert.Equal(10, s.TakeShare("id")[Nato]);
            Assert.Equal(0, s.PoolOf("id")[Nato]);
        }

        [Fact]
        public void WhatAHullCouldNotTake_GoesBackForTheNext()
        {
            var s = new MunitionStaging();
            s.Stage("K", "id", Load(30), 3);
            Dictionary<string, long> share = s.TakeShare("id");
            Assert.Equal(10, share[Nato]);
            share[Nato] = 4;                                  // six went aboard
            s.Return("id", share);
            Assert.Equal(24, s.PoolOf("id")[Nato]);
            Assert.Equal(12, s.TakeShare("id")[Nato]);       // 24 over the two still to land
        }

        [Fact]
        public void AfterAHullIsClosed_ItsReadingIsThePool_NotTheFleetsLoad()
        {
            // Four hulls landed 40 of 200; one is closed holding 7, its pool's 160 with it: the reading
            // is 167. The next wave stages from it, shared over the 17 hulls not holding a share.
            var s = new MunitionStaging();
            s.Stage("K", "id", Load(200), 20);
            for (int i = 0; i < 4; i++) s.TakeShare("id");
            s.HullGone("id");
            Assert.Null(s.IdOf("K"));
            Assert.Equal(3, s.HoldingOf("id"));
            s.Stage("K#w1", "id", Load(200), 20, Load(167));
            Assert.Equal(167, s.PoolOf("id")[Nato]);
            Assert.Equal(20, s.HullsOf("id"));
            Assert.Equal(10, s.TakeShare("id")[Nato]);       // 167 / 17, rounded up
        }

        [Fact]
        public void AReadingStagedForAWaveThatNeverLands_IsStillHandedToTheFleet()
        {
            // The fleet's last hull closed holding 30; the wave staged from that reading resolves
            // before anything lands. The reading goes to the fleet once, and the pool stays staged.
            var s = new MunitionStaging();
            s.Stage("K", "id", Load(200), 20);
            s.TakeShare("id");
            s.HullGone("id");
            s.Stage("K#w1", "id", Load(200), 20, Load(30));
            Dictionary<string, long> reading = s.TakeUnappliedReading("id");
            Assert.Equal(30, reading[Nato]);
            Assert.Null(s.TakeUnappliedReading("id"));
            Assert.Equal(30, s.PoolOf("id")[Nato]);
            Assert.Equal("id", s.IdOf("K#w1"));
        }

        [Fact]
        public void OnceAWaveHullHoldsAShare_TheReadingWaitsForItsDespawn()
        {
            var s = new MunitionStaging();
            s.Stage("K#w1", "id", Load(200), 20, Load(30));
            s.TakeShare("id");
            Assert.Null(s.TakeUnappliedReading("id"));
            // A pool staged from the fleet's own load is no reading at all.
            var t = new MunitionStaging();
            t.Stage("K", "id", Load(200), 20);
            Assert.Null(t.TakeUnappliedReading("id"));
        }

        [Fact]
        public void AFleetWithNoHullInTheWorld_StagesItsLoadAfresh()
        {
            // Staged, never landed, then the abstract duel spent some: the next spawn arms from what
            // the fleet has now.
            var s = new MunitionStaging();
            s.Stage("K1", "id", Load(200), 20);
            s.Stage("K2", "id", Load(150), 20);
            Assert.Equal(150, s.PoolOf("id")[Nato]);
        }

        [Fact]
        public void WithNoHullCount_OneGridTakesItAll()
        {
            var s = new MunitionStaging();
            s.Stage("K", "id", Load(35), 0);
            Assert.Equal(35, s.TakeShare("id")[Nato]);
            Assert.Equal(0, s.PoolOf("id")[Nato]);
            Assert.Null(s.TakeShare("other"));
        }

        [Fact]
        public void RemovingAFleet_ForgetsItsPoolKeysAndCounts()
        {
            var s = new MunitionStaging();
            s.Stage("K", "id", Load(20), 2);
            s.TakeShare("id");
            s.Remove("id");
            Assert.Null(s.IdOf("K"));
            Assert.Null(s.PoolOf("id"));
            Assert.Equal(0, s.HoldingOf("id"));
            Assert.Equal(0, s.HullsOf("id"));
        }
    }
}
