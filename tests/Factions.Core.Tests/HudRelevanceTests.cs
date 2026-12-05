using System.Collections.Generic;
using System.Linq;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>In Threat mode the scanner HUD draws threats and the places the pilot is flying to,
    /// up to a budget that does not grow with sensor range.</summary>
    public class HudRelevanceTests
    {
        private const byte Station = 0, Outpost = 1, OreField = 2, IceField = 4, Fleet = 7, Raid = 8,
                           Grid = FactionsWire.ContactKindGrid;
        private const byte Unknown = 0, Own = 1, Neutral = 2, Enemy = 3, Friendly = 4;

        private static HudCandidate C(byte kind, byte relation, double km, bool pinned = false, bool speaking = false)
        {
            return new HudCandidate { Kind = kind, Relation = relation, DistanceM = km * 1000.0, Pinned = pinned, Speaking = speaking };
        }

        private static bool[] Shown(List<HudCandidate> c, HudMode mode, int budget, out int hidden)
        {
            var show = new bool[c.Count];
            hidden = HudRelevance.Select(c, mode, budget, show);
            return show;
        }

        [Fact]
        public void Threat_DrawsHostiles_AndHidesTrafficAndFields()
        {
            var c = new List<HudCandidate>
            {
                C(Fleet, Enemy, 90),        // 0: hostile, far: still drawn
                C(Fleet, Neutral, 5),       // 1: neutral hauler, close: traffic
                C(Fleet, Friendly, 3),      // 2
                C(OreField, Neutral, 4),    // 3: field: map material
                C(IceField, Unknown, 8),    // 4
                C(Grid, Enemy, 40),         // 5: hostile grid
                C(Raid, Enemy, 60),         // 6
            };
            int hidden;
            bool[] show = Shown(c, HudMode.Threat, HudRelevance.DefaultBudget, out hidden);
            Assert.Equal(new[] { true, false, false, false, false, true, true }, show);
            Assert.Equal(4, hidden);
        }

        [Fact]
        public void Threat_CloseUnknownGrid_IsDrawn_FarOneIsNot()
        {
            var c = new List<HudCandidate> { C(Grid, Unknown, 9), C(Grid, Unknown, 11) };
            int hidden;
            Assert.Equal(new[] { true, false }, Shown(c, HudMode.Threat, 12, out hidden));
        }

        [Fact]
        public void Threat_OnlyTheNearestStation_PlusPinnedAndSpeaking()
        {
            var c = new List<HudCandidate>
            {
                C(Outpost, Neutral, 12),                  // 0: nearest dockable
                C(Station, Neutral, 15),                  // 1: second nearest: map
                C(Station, Neutral, 80, pinned: true),    // 2: pinned
                C(Station, Friendly, 60, speaking: true), // 3: ATC talking
                C(Station, Own, 30),                      // 4: own, beyond the dock radius: map
                C(Station, Enemy, 20),                    // 5: hostile place inside threat range
                C(Station, Enemy, 50),                    // 6: hostile place beyond it
            };
            int hidden;
            Assert.Equal(new[] { true, false, true, true, false, true, false }, Shown(c, HudMode.Threat, 12, out hidden));
            Assert.Equal(3, hidden);
        }

        [Fact]
        public void NearestDock_IgnoresHostileAndFields_AndHasARadius()
        {
            Assert.Equal(1, HudRelevance.NearestDock(new List<HudCandidate> { C(Station, Enemy, 2), C(Station, Neutral, 5), C(OreField, Neutral, 1) }));
            Assert.Equal(-1, HudRelevance.NearestDock(new List<HudCandidate> { C(Station, Neutral, 25) }));
        }

        [Fact]
        public void Budget_KeepsTheMostUrgent_AndIsIndependentOfHowManyAreHeld()
        {
            // 40 hostile fleets at 1..40 km plus a pinned place: a budget of 12 keeps the 12 nearest
            // hostiles; the pin ranks below every hostile and is cut.
            var c = Enumerable.Range(1, 40).Select(km => C(Fleet, Enemy, km)).ToList();
            c.Add(C(Station, Neutral, 50, pinned: true));
            int hidden;
            bool[] show = Shown(c, HudMode.Threat, 12, out hidden);
            Assert.Equal(12, show.Count(s => s));
            Assert.True(show.Take(12).All(s => s));
            Assert.False(show[40]);
            Assert.Equal(29, hidden);
        }

        [Fact]
        public void All_DrawsEverything_Off_DrawsNothing()
        {
            var c = new List<HudCandidate> { C(Fleet, Neutral, 5), C(OreField, Neutral, 90) };
            int hidden;
            Assert.Equal(new[] { true, true }, Shown(c, HudMode.All, 1, out hidden));
            Assert.Equal(0, hidden);
            Assert.Equal(new[] { false, false }, Shown(c, HudMode.Off, 12, out hidden));
            Assert.Equal(0, hidden);
        }

        [Fact]
        public void FromSignalMode_FollowsSesCycle()
        {
            Assert.Equal(HudMode.Threat, HudRelevance.FromSignalMode(0)); // DefaultMode
            Assert.Equal(HudMode.All, HudRelevance.FromSignalMode(1));    // FullDisplay
            Assert.Equal(HudMode.Threat, HudRelevance.FromSignalMode(2)); // NoNames
            Assert.Equal(HudMode.Off, HudRelevance.FromSignalMode(3));    // Off
        }

        [Theory]
        [InlineData(1, 0, 0)]
        [InlineData(1, 1, 1)]
        [InlineData(0, 1, 2)]
        [InlineData(-1, 0, 4)]
        [InlineData(0, -1, 6)]
        [InlineData(1, -0.3, 0)]
        [InlineData(1, -0.5, 7)]
        public void Sector_IsEightWedgesCentredOnTheAxes(double dx, double dy, int sector)
        {
            Assert.Equal(sector, HudRelevance.Sector(dx, dy));
        }
    }
}
