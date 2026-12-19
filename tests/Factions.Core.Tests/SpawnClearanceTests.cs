using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A station respawn moves only for a grid whose blocks are where the station's blocks will
    /// be; a ship parked in its bay or docked to it does not move it (FAC-690).</summary>
    public sealed class SpawnClearanceTests
    {
        private const double Large = 2.5;
        private const double Small = 0.5;

        private static readonly Vec3 Zero = new Vec3(0, 0, 0);

        private static ClearanceFrame At(double x, double y, double z)
        {
            return ClearanceFrame.FromForwardUp(new Vec3(x, y, z), new Vec3(0, 0, -1), new Vec3(0, 1, 0));
        }

        private static ClearanceFrame Yawed(double x, double y, double z, double degrees)
        {
            double r = degrees * Math.PI / 180.0;
            return ClearanceFrame.FromForwardUp(new Vec3(x, y, z), new Vec3(-Math.Sin(r), 0, -Math.Cos(r)), new Vec3(0, 1, 0));
        }

        /// <summary>A U-shaped hangar 40 m wide, 40 m deep, 20 m tall: a floor slab and two side walls,
        /// open above the floor between them. Cells x -8..8, y 0..8, z -8..8.</summary>
        private static List<ClearanceGrid> Hangar()
        {
            var blocks = new List<ClearanceBlock>
            {
                new ClearanceBlock(-8, 0, -8, 8, 0, 8),   // floor
                new ClearanceBlock(-8, 1, -8, -8, 8, 8),  // west wall
                new ClearanceBlock(8, 1, -8, 8, 8, 8),    // east wall
            };
            return new List<ClearanceGrid> { new ClearanceGrid(At(0, 0, 0), Large, blocks) };
        }

        /// <summary>A 3x2x5-cell large-grid ship whose grid origin is at its centre cell.</summary>
        private static ClearanceGrid Ship(ClearanceFrame frame)
        {
            return new ClearanceGrid(frame, Large, new[] { new ClearanceBlock(-1, 0, -2, 1, 1, 2) });
        }

        private static ClearanceCandidate Candidate(ClearanceGrid g, bool docked = false)
        {
            return new ClearanceCandidate { Id = 1, Name = "ship", Docked = docked, Grid = g };
        }

        [Fact]
        public void FromForwardUp_IsSesGridConvention()
        {
            ClearanceFrame f = ClearanceFrame.FromForwardUp(Zero, new Vec3(0, 0, -1), new Vec3(0, 1, 0));

            Assert.Equal(1.0, f.Right.X, 9);
            Assert.Equal(1.0, f.Up.Y, 9);
            Assert.Equal(1.0, f.Backward.Z, 9);
            Vec3 w = f.ToWorld(new Vec3(2, 3, 4));
            Vec3 back = f.ToLocal(w);
            Assert.Equal(2.0, back.X, 9);
            Assert.Equal(3.0, back.Y, 9);
            Assert.Equal(4.0, back.Z, 9);
        }

        [Fact]
        public void AShipParkedInTheBay_InsideTheStationsBox_DoesNotMoveIt()
        {
            List<ClearanceGrid> station = Hangar();
            // Hovering 2.5 m above the floor between the walls: entirely inside the station's bounding box.
            ClearanceGrid ship = Ship(At(0, 2 * Large, 0));
            Assert.True(ship.WorldCentre.Y > station[0].LocalMin.Y && ship.WorldCentre.Y < station[0].LocalMax.Y);

            ClearanceVerdict v = SpawnClearance.Judge(station, new[] { Candidate(ship) });

            Assert.Equal(ClearanceOutcome.Clear, v.Outcome);
            Assert.Equal(1, v.Examined);
            Assert.Equal(1, v.Untouched);
        }

        [Fact]
        public void AShipWhoseHullIsWhereAWallWillStand_MovesIt()
        {
            ClearanceGrid ship = Ship(At(8 * Large, 3 * Large, 0));   // straddling the east wall

            ClearanceVerdict v = SpawnClearance.Judge(Hangar(), new[] { Candidate(ship) });

            Assert.Equal(ClearanceOutcome.Obstructed, v.Outcome);
            Assert.Same(ship, v.Obstruction.Grid);
        }

        [Fact]
        public void AShipResting_FaceToFace_OnTheFloor_IsAContactNotACollision()
        {
            // Its lowest cells sit at y=1, directly on the floor's y=0 cells: landing gear on a pad.
            ClearanceGrid ship = Ship(At(0, 1 * Large, 0));

            Assert.False(SpawnClearance.Collides(Hangar(), ship));
        }

        [Fact]
        public void APenetrationUnderAQuarterCell_IsTolerated_AndOverIt_IsNot()
        {
            ClearanceGrid shallow = Ship(At(0, 1 * Large - 0.2 * Large, 0));
            ClearanceGrid deep = Ship(At(0, 1 * Large - 0.3 * Large, 0));

            Assert.False(SpawnClearance.Collides(Hangar(), shallow));
            Assert.True(SpawnClearance.Collides(Hangar(), deep));
        }

        [Fact]
        public void AShipConnectorDocked_ToTheOutsideOfAWall_IsNotACollision()
        {
            // Its west face meets the east wall's east face: cells x=9..11 against the wall at x=8.
            ClearanceGrid ship = Ship(At(10 * Large, 4 * Large, 0));

            ClearanceVerdict v = SpawnClearance.Judge(Hangar(), new[] { Candidate(ship) });

            Assert.Equal(ClearanceOutcome.Clear, v.Outcome);
        }

        [Fact]
        public void ARotatedShip_IsJudgedOnItsBlocks_NotItsBox()
        {
            // Yawed 45 degrees in the middle of the bay: its world AABB is wider, its blocks are still clear.
            ClearanceGrid inBay = Ship(Yawed(0, 3 * Large, 0, 45));
            // The same yaw with its nose through the west wall.
            ClearanceGrid throughWall = Ship(Yawed(-8 * Large, 3 * Large, 0, 45));

            Assert.False(SpawnClearance.Collides(Hangar(), inBay));
            Assert.True(SpawnClearance.Collides(Hangar(), throughWall));
        }

        [Fact]
        public void ASmallGridShip_InsideALargeBlock_Collides_AndOneBesideIt_DoesNot()
        {
            var inside = new ClearanceGrid(At(0, 0, 0), Small, new[] { new ClearanceBlock(-1, -1, -1, 1, 1, 1) });
            var beside = new ClearanceGrid(At(0, 0.5 * Large + 1.5 * Small, 0), Small,
                                           new[] { new ClearanceBlock(-1, -1, -1, 1, 1, 1) });

            Assert.True(SpawnClearance.Collides(Hangar(), inside));
            Assert.False(SpawnClearance.Collides(Hangar(), beside));
        }

        [Fact]
        public void ALargeBlock_ThroughAThinSmallGridStationPart_Collides()
        {
            // A one-cell small-grid mast: 0.5 m across, thinner than a large block's sample spacing.
            var mast = new List<ClearanceGrid>
            {
                new ClearanceGrid(At(0.6, 0, 0.6), Small, new[] { new ClearanceBlock(0, -20, 0, 0, 20, 0) })
            };
            var block = new ClearanceGrid(At(0, 0, 0), Large, new[] { ClearanceBlock.Cell(0, 0, 0) });

            Assert.True(SpawnClearance.Collides(mast, block));
        }

        [Fact]
        public void EveryGridOfAMultiGridDesign_IsPartOfTheFootprint()
        {
            List<ClearanceGrid> station = Hangar();
            station.Add(new ClearanceGrid(At(0, 0, 60), Large, new[] { new ClearanceBlock(-2, -2, -2, 2, 2, 2) }));
            ClearanceGrid ship = Ship(At(0, 0, 60));

            Assert.True(SpawnClearance.Collides(station, ship));
        }

        [Fact]
        public void ADockedShipInsideTheFootprint_NeverMovesTheSpawn_AndIsListedToBeMovedOut()
        {
            ClearanceGrid docked = Ship(At(8 * Large, 3 * Large, 0));
            ClearanceGrid parked = Ship(At(0, 3 * Large, 0));

            ClearanceVerdict v = SpawnClearance.Judge(Hangar(),
                new[] { Candidate(docked, docked: true), Candidate(parked) });

            Assert.Equal(ClearanceOutcome.Clear, v.Outcome);
            Assert.Null(v.Obstruction);
            Assert.Single(v.DockedInside);
            Assert.Same(docked, v.DockedInside[0].Grid);
            Assert.Equal(2, v.Examined);
            Assert.Equal(1, v.Untouched);
        }

        [Fact]
        public void AnUndockedCollision_StillMovesTheSpawn_WhenADockedOneIsInsideToo()
        {
            ClearanceGrid docked = Ship(At(8 * Large, 3 * Large, 0));
            ClearanceGrid stranger = Ship(At(-8 * Large, 3 * Large, 0));

            ClearanceVerdict v = SpawnClearance.Judge(Hangar(),
                new[] { Candidate(docked, docked: true), Candidate(stranger) });

            Assert.Equal(ClearanceOutcome.Obstructed, v.Outcome);
            Assert.Same(stranger, v.Obstruction.Grid);
            Assert.Single(v.DockedInside);
        }

        [Fact]
        public void PushOut_MovesADockedShipAwayFromTheStation_ByTheSmallestClearStep()
        {
            List<ClearanceGrid> station = Hangar();
            ClearanceGrid docked = Ship(At(8 * Large, 3 * Large, 0));

            Vec3 offset;
            Assert.True(SpawnClearance.TryPushOut(station, Candidate(docked, docked: true), out offset));

            // Straight out of the east wall: +X, and no further than it takes to clear the wall.
            Assert.True(offset.X > 0);
            double moved = Math.Sqrt(offset.X * offset.X + offset.Y * offset.Y + offset.Z * offset.Z);
            Assert.True(moved <= 4 * Large, "moved " + moved);
            ClearanceGrid after = docked.At(docked.Frame.Translated(offset));
            Assert.False(SpawnClearance.Collides(station, after));
            Vec3 shorter = new Vec3(offset.X - SpawnClearance.PushStepM * offset.X / moved, offset.Y - SpawnClearance.PushStepM * offset.Y / moved,
                                    offset.Z - SpawnClearance.PushStepM * offset.Z / moved);
            Assert.True(SpawnClearance.Collides(station, docked.At(docked.Frame.Translated(shorter))));
        }

        [Fact]
        public void PushOut_OfAShipAlreadyClear_IsNoMove()
        {
            Vec3 offset;
            Assert.True(SpawnClearance.TryPushOut(Hangar(), Candidate(Ship(At(0, 3 * Large, 0)), docked: true), out offset));
            Assert.Equal(0.0, offset.X);
            Assert.Equal(0.0, offset.Y);
            Assert.Equal(0.0, offset.Z);
        }

        [Fact]
        public void PushOut_GivesUp_WhenNothingWithinReachIsClear()
        {
            // A solid 250 m beam along +X, and a ship inside it whose centre lies on its axis: the push
            // runs down the beam, and 200 m of it is still inside.
            var beam = new List<ClearanceGrid>
            {
                new ClearanceGrid(At(0, 0, 0), Large, new[] { new ClearanceBlock(-1, -3, -4, 100, 3, 4) })
            };
            ClearanceGrid ship = Ship(At(1, -0.5 * Large, 0));
            Assert.Equal(0.0, ship.WorldCentre.Y, 6);
            Vec3 offset;
            Assert.False(SpawnClearance.TryPushOut(beam, Candidate(ship, docked: true), out offset));
        }

        [Fact]
        public void NearestCell_IsTheOccupiedCellClosestToThePoint_InWorldSpace()
        {
            ClearanceGrid hangar = Hangar()[0].At(At(100, 0, 0));

            Vec3 cell;
            Assert.True(hangar.TryNearestCellWorld(new Vec3(100, 10, 0), out cell));   // above the bay: the floor
            Assert.Equal(100, cell.X, 6);
            Assert.Equal(0, cell.Y, 6);
            Assert.Equal(0, cell.Z, 6);

            Assert.True(hangar.TryNearestCellWorld(new Vec3(125, 10, 0), out cell));   // beside the east wall
            Assert.Equal(120, cell.X, 6);
            Assert.Equal(10, cell.Y, 6);

            Assert.False(new ClearanceGrid(At(0, 0, 0), Large, new ClearanceBlock[0]).TryNearestCellWorld(Zero, out cell));
        }

        [Fact]
        public void NoCandidates_IsClear()
        {
            ClearanceVerdict v = SpawnClearance.Judge(Hangar(), new ClearanceCandidate[0]);

            Assert.Equal(ClearanceOutcome.Clear, v.Outcome);
            Assert.Equal(0, v.Examined);
        }
    }
}
