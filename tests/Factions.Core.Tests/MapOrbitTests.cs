using System;
using System.Collections.Generic;
using FactionsUI.Map;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// FAC-722 and FAC-723: the map is drawn the way a compass reads, its camera stays above the
    /// ground, and a click takes the marker it was aimed at rather than the planet behind it.
    /// </summary>
    public class MapOrbitTests
    {
        private const double R = 60000.0;

        private struct V
        {
            public double X, Y, Z;
            public V(double x, double y, double z) { X = x; Y = y; Z = z; }
            public static V operator +(V a, V b) { return new V(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
            public static V operator -(V a, V b) { return new V(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
            public static V operator *(V a, double k) { return new V(a.X * k, a.Y * k, a.Z * k); }
            public double Dot(V b) { return X * b.X + Y * b.Y + Z * b.Z; }
            public V Cross(V b) { return new V(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X); }
            public double Length { get { return Math.Sqrt(Dot(this)); } }
            public V Unit { get { return this * (1.0 / Length); } }
        }

        private static V Dir(double yaw, double pitch)
        {
            double x, y, z;
            MapOrbit.Direction(yaw, pitch, out x, out y, out z);
            return new V(x, y, z);
        }

        /// <summary>Screen axes of the camera, built the way CreateLookAt builds them.</summary>
        private static void Screen(double yaw, double pitch, out V right, out V up)
        {
            V forward = Dir(yaw, pitch) * -1.0;
            right = forward.Cross(new V(0, MapOrbit.NorthY, 0)).Unit;
            up = right.Cross(forward);
        }

        private static IEnumerable<V> Places()
        {
            for (int lat = -75; lat <= 75; lat += 15)
                for (int lon = 0; lon < 360; lon += 30)
                {
                    double a = lat * Math.PI / 180.0, o = lon * Math.PI / 180.0;
                    yield return new V(Math.Cos(o) * Math.Cos(a), Math.Sin(a), Math.Sin(o) * Math.Cos(a)) * R;
                }
        }

        [Fact]
        public void Looking_down_on_a_place_has_compass_north_up_and_compass_east_to_the_right()
        {
            // North as the compass mods have it: world -Y, laid flat on the ground.
            var pole = new V(0, -1, 0);
            foreach (V place in Places())
            {
                V vertical = place.Unit;
                V north = (pole - vertical * pole.Dot(vertical)).Unit;
                V east = north.Cross(vertical);

                double yaw, pitch;
                MapOrbit.Angles(place.X, place.Y, place.Z, out yaw, out pitch);
                V right, up;
                Screen(yaw, pitch, out right, out up);

                Assert.True(up.Dot(north) > 0.99, "north is not up");
                Assert.True(right.Dot(east) > 0.99, "east is not to the right");
            }
        }

        [Fact]
        public void Dragging_right_turns_the_near_side_to_the_right()
        {
            V right, up;
            Screen(0.4, 0.3, out right, out up);
            V nearPoint = Dir(0.4, 0.3);
            // The world holds still and the camera moves, so the near side's screen position after the
            // drag is where the old near point lies along the new right axis.
            V rightAfter, upAfter;
            Screen(0.5, 0.3, out rightAfter, out upAfter);
            Assert.True(nearPoint.Dot(rightAfter) > 0.0);
        }

        [Fact]
        public void Angles_and_direction_agree()
        {
            foreach (V place in Places())
            {
                double yaw, pitch;
                MapOrbit.Angles(place.X, place.Y, place.Z, out yaw, out pitch);
                Assert.True(Dir(yaw, pitch).Dot(place.Unit) > 0.999999);
            }
        }

        [Fact]
        public void The_eye_is_never_left_under_the_ground()
        {
            double keepOut = R + 30.0;
            double[] distances = { 500, 5000, 30000, 90000, 119000 };
            int moved = 0;
            foreach (V place in Places())
                foreach (double depth in new[] { 1.0, 0.95, 0.7, 0.3, 0.01 })
                    foreach (double distance in distances)
                        for (double pitch = -1.5; pitch <= 1.5; pitch += 0.5)
                            for (double yaw = 0; yaw < 6.2; yaw += 0.7)
                            {
                                V focus = place * depth;
                                double y = yaw, p = pitch, d = distance;
                                bool wasInside = (focus + Dir(y, p) * d).Length < keepOut;
                                bool changed = MapOrbit.KeepOutside(focus.X, focus.Y, focus.Z, keepOut,
                                    ref y, ref p, ref d);
                                Assert.Equal(wasInside, changed);
                                if (!changed)
                                {
                                    Assert.Equal(yaw, y);
                                    Assert.Equal(pitch, p);
                                    Assert.Equal(distance, d);
                                    continue;
                                }
                                moved++;
                                double eye = (focus + Dir(y, p) * d).Length;
                                Assert.True(eye >= keepOut - 1.0, "eye " + (keepOut - eye) + " m under");
                            }
            Assert.True(moved > 1000);
        }

        [Fact]
        public void Around_a_place_the_view_tips_and_keeps_its_distance()
        {
            double yaw = 0.0, pitch = 0.6, distance = 30000.0;
            // The first open's old fixed angle, for a player on the far side of the planet.
            Assert.True(MapOrbit.KeepOutside(-R, 0, 0, R + 30.0, ref yaw, ref pitch, ref distance));
            Assert.Equal(30000.0, distance, 3);
        }

        [Fact]
        public void Around_the_planets_middle_zooming_in_stops_at_the_ground_and_keeps_the_angle()
        {
            double yaw = 1.0, pitch = 0.5, distance = 500.0;
            Assert.True(MapOrbit.KeepOutside(0, 0, 0, R, ref yaw, ref pitch, ref distance));
            Assert.Equal(1.0, yaw);
            Assert.Equal(0.5, pitch);
            Assert.Equal(R, distance, 3);
        }

        [Fact]
        public void A_turn_takes_the_shorter_way_round()
        {
            Assert.Equal(-0.2, MapOrbit.NearestTurn(0.1, 2 * Math.PI - 0.2), 9);
            Assert.Equal(13.0, MapOrbit.NearestTurn(12.9, 13.0 - 2 * Math.PI), 9);
        }

        // ---- Clicks --------------------------------------------------------------------------------

        private static MapPick.Target Station(string id, float x, float y)
        {
            return new MapPick.Target
            {
                Id = id, X = x, Y = y, RadiusPx = 18f,
                HasLabel = true, LabelLeft = x - 60, LabelRight = x + 60, LabelTop = y - 32, LabelBottom = y - 16,
            };
        }

        [Fact]
        public void A_click_on_a_name_takes_its_marker()
        {
            var targets = new List<MapPick.Target> { Station("a", 500, 500), Station("b", 800, 500) };
            Assert.Equal("a", MapPick.Marker(targets, 450, 475));
            Assert.Equal("b", MapPick.Marker(targets, 850, 475));
            Assert.Null(MapPick.Marker(targets, 650, 475));
        }

        [Fact]
        public void An_icon_wins_over_a_name_lying_across_it()
        {
            var targets = new List<MapPick.Target> { Station("under", 500, 476), Station("named", 510, 500) };
            Assert.Equal("under", MapPick.Marker(targets, 500, 476));
        }

        [Fact]
        public void A_near_miss_takes_the_nearest_marker_and_a_far_one_none()
        {
            var targets = new List<MapPick.Target> { Station("a", 500, 500), Station("b", 540, 500) };
            Assert.Null(MapPick.Marker(targets, 500, 525));
            Assert.Equal("a", MapPick.NearMiss(targets, 500, 525));
            Assert.Null(MapPick.NearMiss(targets, 500, 540));
        }

        [Fact]
        public void The_players_own_marker_gives_way_to_the_station_under_it()
        {
            MapPick.Target self = Station("you", 500, 500);
            self.Yields = true;
            var targets = new List<MapPick.Target> { Station("a", 505, 500), self };
            Assert.Equal("a", MapPick.Marker(targets, 500, 500));
            Assert.Equal("you", MapPick.Marker(new List<MapPick.Target> { self }, 500, 500));
        }
    }
}
