using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A scanner contact replaces the vanilla HUD marker for the same object, and only for it.</summary>
    public class HudOverrideTests
    {
        private const byte Station = 0, Outpost = 1, OreField = 2, Fleet = 7, Grid = FactionsWire.ContactKindGrid;
        private const byte Own = (byte)WireRelation.Own, Neutral = 2, Enemy = 3;

        [Fact]
        public void Grid_MatchedByEntityIdWhereverItIs()
        {
            var o = new HudOverride();
            o.Add(0, 0, 0, 42, Grid, Enemy);
            Assert.True(o.CoversGrid(42, 50000, 0, 0, isStatic: false, ownedByViewer: false));
            Assert.False(o.CoversGrid(43, 0, 0, 0, isStatic: false, ownedByViewer: false));
        }

        [Fact]
        public void StaticGrid_NearAStationNode_IsCovered_ButNotNearAField()
        {
            // The screenshot's 21.6 / 21.35 km pair: node anchor and station grid 250 m apart.
            var o = new HudOverride();
            o.Add(0, 0, 21600, 0, Outpost, Neutral);
            o.Add(100000, 0, 0, 0, OreField, Neutral);
            Assert.True(o.CoversGrid(7, 0, 0, 21350, isStatic: true, ownedByViewer: false));
            Assert.False(o.CoversGrid(7, 0, 0, 21600 + HudOverride.PlaceToleranceM + 1, isStatic: true, ownedByViewer: false));
            // A static grid beside an ore field is somebody's base, not the field.
            Assert.False(o.CoversGrid(8, 100000, 0, 300, isStatic: true, ownedByViewer: false));
        }

        [Fact]
        public void PlayersOwnBase_BesideAnNpcStation_StaysOnTheHud()
        {
            var o = new HudOverride();
            o.Add(0, 0, 0, 0, Station, Neutral);
            Assert.False(o.CoversGrid(9, 500, 0, 0, isStatic: true, ownedByViewer: true));
            Assert.False(o.CoversPoint(500, 0, 0, ownedByViewer: true));
        }

        [Fact]
        public void PlayersOwnStationNode_CoversTheirOwnStationGrid()
        {
            var o = new HudOverride();
            o.Add(0, 0, 0, 0, Station, Own);
            Assert.True(o.CoversGrid(9, 500, 0, 0, isStatic: true, ownedByViewer: true));
            Assert.False(o.CoversGrid(9, 500, 0, 0, isStatic: true, ownedByViewer: false));
        }

        [Fact]
        public void MovingGrid_MatchesOnlyAnUnstreamedMobileContact()
        {
            var o = new HudOverride();
            o.Add(0, 0, 0, 0, Fleet, Enemy);
            Assert.True(o.CoversGrid(5, 800, 0, 0, isStatic: false, ownedByViewer: false));
            Assert.False(o.CoversGrid(5, HudOverride.MobileToleranceM + 1, 0, 0, isStatic: false, ownedByViewer: false));

            // A streamed contact names its grid; another grid near it is a different hull.
            var streamed = new HudOverride();
            streamed.Add(0, 0, 0, 77, Grid, Enemy);
            Assert.False(streamed.CoversGrid(5, 100, 0, 0, isStatic: false, ownedByViewer: false));

            // A moving ship docked at a station is not the station.
            var station = new HudOverride();
            station.Add(0, 0, 0, 0, Station, Neutral);
            Assert.False(station.CoversGrid(5, 100, 0, 0, isStatic: false, ownedByViewer: false));
        }

        [Fact]
        public void Gps_MatchedOnPositionAlone_AtThePlaceTolerance()
        {
            var o = new HudOverride();
            o.Add(0, 0, 0, 0, Station, Neutral);
            Assert.True(o.CoversPoint(1500, 0, 0, ownedByViewer: null));
            Assert.False(o.CoversPoint(HudOverride.PlaceToleranceM + 1, 0, 0, ownedByViewer: null));
        }

        [Fact]
        public void Nearest_NamesTheClosestContact()
        {
            var o = new HudOverride();
            double d; byte kind; bool own; long id;
            Assert.False(o.Nearest(0, 0, 0, out d, out kind, out own, out id));
            o.Add(5000, 0, 0, 0, Station, Neutral);
            o.Add(0, 300, 0, 9, Grid, Own);
            Assert.True(o.Nearest(0, 0, 0, out d, out kind, out own, out id));
            Assert.Equal(300, d, 3);
            Assert.Equal(Grid, kind);
            Assert.True(own);
            Assert.Equal(9, id);
        }

        [Fact]
        public void Empty_CoversNothing()
        {
            var o = new HudOverride();
            o.Add(0, 0, 0, 1, Grid, Enemy);
            o.Clear();
            Assert.Equal(0, o.Count);
            Assert.False(o.CoversGrid(1, 0, 0, 0, isStatic: false, ownedByViewer: false));
            Assert.False(o.CoversPoint(0, 0, 0, ownedByViewer: null));
        }
    }
}
