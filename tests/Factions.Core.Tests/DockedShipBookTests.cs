using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class DockedShipBookTests
    {
        private static DockedShip Ship(long grid, double x = 0, params long[] locks)
        {
            return new DockedShip { Grid = grid, X = x, Locks = new List<long>(locks) };
        }

        [Fact]
        public void AShipThatUndocks_IsForgotten_AndOthersStay()
        {
            var book = new DockedShipBook();
            book.SetDocked("N1", new[] { Ship(1), Ship(2) });
            book.SetDocked("N2", new[] { Ship(3) });
            book.SetDocked("N1", new[] { Ship(2) });
            Assert.Equal(new long[] { 2, 3 }, book.All().Select(s => s.Grid).OrderBy(g => g));
        }

        [Fact]
        public void AHeldShip_SurvivesASampleThatDoesNotSeeIt()
        {
            var book = new DockedShipBook();
            DockedShip ship = Ship(1);
            ship.Node = "N1";
            book.Hold(ship);
            book.SetDocked("N1", null);
            Assert.Equal(1, book.HeldShips().Single().Grid);
        }

        [Fact]
        public void AnUnchangedSample_WritesNothing_AChangedLockDoes()
        {
            var book = new DockedShipBook();
            book.SetDocked("N1", new[] { Ship(1, 0, 10) });
            Assert.True(book.Dirty);
            book.Dirty = false;
            book.SetDocked("N1", new[] { Ship(1, 0.2, 10) });
            Assert.False(book.Dirty);
            book.SetDocked("N1", new[] { Ship(1, 0.2, 11) });
            Assert.True(book.Dirty);
        }

        [Theory]
        [InlineData(false, false, 0, 0, DockedShipLoad.Forget)]
        [InlineData(true, false, 1, 0, DockedShipLoad.Hold)]
        [InlineData(true, false, 50, 0, DockedShipLoad.LeaveAlone)]
        [InlineData(true, false, 0, 30, DockedShipLoad.LeaveAlone)]
        [InlineData(true, true, 0, 0, DockedShipLoad.AlreadyHeld)]
        public void AtLoad_HoldsOnlyTheShipStillAtItsDock(bool exists, bool isStatic, double x, double speed, DockedShipLoad want)
        {
            Assert.Equal(want, DockedShipBook.AtLoad(Ship(1), exists, isStatic, x, 0, 0, speed));
        }

        [Theory]
        [InlineData("A", 0, true, true)]
        [InlineData("B", 0, true, false)]
        [InlineData("A", 3, true, false)]
        [InlineData("A", 0, false, false)]
        public void AHeldShip_IsInTheWay_OnlyOfAnotherStation(string design, double x, bool held, bool fits)
        {
            DockedShip ship = Ship(1);
            ship.Design = "A";
            ship.Held = held;
            Assert.Equal(fits, DockedShipBook.FitsAsBefore(ship, design, x, 0, 0));
        }

        [Fact]
        public void APilotSeatedAtLogin_DoesNotDropTheShipBeforeTheStationStands()
        {
            Assert.False(DockedShipBook.ReleaseToPilot(2, false));
            Assert.True(DockedShipBook.ReleaseToPilot(DockedShipBook.PilotGraceSeconds, false));
            Assert.True(DockedShipBook.ReleaseToPilot(0, true));
        }

        [Fact]
        public void ARelease_NeverLeavesAnUnlockedShipWithNobodyFlyingIt()
        {
            Assert.Equal(DockedShipRelease.Relocked, DockedShipBook.Releasing(true, false, 0));
            Assert.Equal(DockedShipRelease.Wait, DockedShipBook.Releasing(false, true, 1));
            Assert.Equal(DockedShipRelease.HoldAgain, DockedShipBook.Releasing(false, false, DockedShipBook.RelockSeconds));
            Assert.Equal(DockedShipRelease.Piloted, DockedShipBook.Releasing(false, true, DockedShipBook.RelockSeconds));
        }
    }
}
