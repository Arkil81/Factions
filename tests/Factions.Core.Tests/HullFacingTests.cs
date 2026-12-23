using System.Collections.Generic;
using FactionsUI.Ships;
using Xunit;

namespace Factions.Core.Tests
{
    public class HullFacingTests
    {
        private const int F = 0, B = 1, L = 2, R = 3, U = 4, D = 5;

        private static FacingSeat Seat(FacingEvidence kind, int forward, int up)
        {
            return new FacingSeat { Kind = kind, Forward = forward, Up = up };
        }

        private static string Pick(params FacingSeat[] seats)
        {
            int forward, up;
            HullFacing.Pick(new List<FacingSeat>(seats), out forward, out up);
            return "FBLRUD"[forward] + "/" + "FBLRUD"[up];
        }

        [Fact]
        public void AHullBuiltBackwardsOnItsGrid_FacesWhereItsSeatsDo()
        {
            Assert.Equal("B/U", Pick(Seat(FacingEvidence.RemoteControl, B, U), Seat(FacingEvidence.ControlSeat, B, U)));
        }

        [Fact]
        public void AHullBuiltUpsideDownOnItsGrid_StandsAsItsSeatsDo()
        {
            Assert.Equal("F/D", Pick(Seat(FacingEvidence.ControlSeat, F, D)));
        }

        [Fact]
        public void TheMainCockpitOutranksEverySeatListedBeforeIt()
        {
            Assert.Equal("D/B", Pick(Seat(FacingEvidence.Furniture, L, D), Seat(FacingEvidence.ControlSeat, L, D),
                Seat(FacingEvidence.ControlSeat, L, D), Seat(FacingEvidence.MainCockpit, D, B)));
        }

        [Fact]
        public void ABedOrDeskCountsOnlyWhenThereIsNothingElse()
        {
            Assert.Equal("F/U", Pick(Seat(FacingEvidence.Furniture, R, U), Seat(FacingEvidence.Furniture, R, U),
                Seat(FacingEvidence.RemoteControl, F, U)));
            Assert.Equal("R/U", Pick(Seat(FacingEvidence.Furniture, R, U)));
        }

        [Fact]
        public void ADroneFacesWhereItsFlightBlockDoes_ButAPilotsControlsOutrankIt()
        {
            Assert.Equal("L/U", Pick(Seat(FacingEvidence.Furniture, R, U), Seat(FacingEvidence.FlightBlock, L, U)));
            Assert.Equal("F/U", Pick(Seat(FacingEvidence.FlightBlock, L, U), Seat(FacingEvidence.RemoteControl, F, U)));
        }

        [Fact]
        public void TheAttitudeMostControlSeatsShareWins_AndTheFirstListedWinsATie()
        {
            Assert.Equal("D/F", Pick(Seat(FacingEvidence.ControlSeat, L, F), Seat(FacingEvidence.ControlSeat, D, F),
                Seat(FacingEvidence.ControlSeat, D, F)));
            Assert.Equal("F/D", Pick(Seat(FacingEvidence.ControlSeat, F, D), Seat(FacingEvidence.ControlSeat, F, U)));
        }

        [Fact]
        public void WithNoSeat_TheGridsOwnAxesStand()
        {
            int forward, up;
            Assert.False(HullFacing.Pick(new List<FacingSeat>(), out forward, out up));
            Assert.Equal(F, forward);
            Assert.Equal(U, up);
        }
    }
}
