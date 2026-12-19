using System.Collections.Generic;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The CHARACTER_KILLED line (FAC-687): who killed a character and what stood near.</summary>
    public class KillReportTests
    {
        [Fact]
        public void A_turret_kill_names_the_block_its_owner_and_the_relation_it_read()
        {
            var r = new KillReport
            {
                Identity = 144115188075855901, Steam = 76561198000000001, Name = "Pilot-A",
                DamageType = "Bullet", Damage = 12.5f, XKm = 261.3838, YKm = -1.0309, ZKm = -249.4337,
                AttackerEntityId = 111, AttackerKind = "block", AttackerBlock = "SmallGatlingTurret",
                AttackerGridId = 222, AttackerGridName = "[NPC] IGSL Haul 1C3C3E", AttackerSimBorn = true,
                AttackerOwner = 333, AttackerOwnerTag = "IGSL", AttackerTargets = KillReport.Targets(false, false),
                SeenRelation = "Neutral", Reputation = 0,
            };
            r.Near.Add(new KillNeighbour { EntityId = 222, Name = "[NPC] IGSL Haul 1C3C3E", OwnerTag = "IGSL", SimBorn = true, DistanceKm = 0.84, Weapons = 1 });

            Assert.Equal(
                "CHARACTER_KILLED identity=144115188075855901 steam=76561198000000001 name=\"Pilot-A\" type=Bullet damage=12.5"
                + " km=261.384,-1.031,-249.434 by=block attacker=111 block=SmallGatlingTurret grid=222"
                + " grid_name=\"[NPC] IGSL Haul 1C3C3E\" sim=1 owner=333 owner_tag=IGSL targets=enemies relation=Neutral rep=0"
                + " near=1 [IGSL 222 \"[NPC] IGSL Haul 1C3C3E\" 0.84km weapons=1 sim=1]",
                r.Format());
        }

        [Fact]
        public void A_death_with_no_attacker_says_so()
        {
            var r = new KillReport { Identity = 5, Name = "Pilot-B", DamageType = null };
            string line = r.Format();
            Assert.Contains(" type=none ", line);
            Assert.Contains(" by=none ", line);
            Assert.EndsWith(" near=0", line);
            Assert.DoesNotContain(" steam=", line);
            Assert.DoesNotContain(" relation=", line);
        }

        [Fact]
        public void A_crew_character_kill_is_marked_with_its_hull_and_humanity()
        {
            var r = new KillReport
            {
                Identity = 5, Name = "phantom-a", Phantom = true, DamageType = "Bullet",
                AttackerEntityId = 9, AttackerKind = "character", AttackerCrewHull = 77, AttackerHuman = false,
                AttackerOwner = 8, AttackerOwnerTag = "ISBT",
            };
            string line = r.Format();
            Assert.Contains(" phantom=1 ", line);
            Assert.Contains(" by=character attacker=9 crew_of=77 human=0 owner=8 owner_tag=ISBT ", line);
        }

        [Fact]
        public void Names_with_quotes_and_newlines_stay_on_one_line()
        {
            var r = new KillReport { Identity = 1, Name = "a \"b\"\nc" };
            Assert.Contains(" name=\"a 'b' c\" ", r.Format());
        }

        [Fact]
        public void Nearest_keeps_the_closest_in_order_with_an_id_tie_break()
        {
            var all = new List<KillNeighbour>
            {
                new KillNeighbour { EntityId = 3, DistanceKm = 2.0 },
                new KillNeighbour { EntityId = 2, DistanceKm = 0.5 },
                new KillNeighbour { EntityId = 1, DistanceKm = 0.5 },
                new KillNeighbour { EntityId = 4, DistanceKm = 1.0 },
            };
            List<KillNeighbour> near = KillReport.Nearest(all, 3);
            Assert.Equal(new long[] { 1, 2, 4 }, near.ConvertAll(n => n.EntityId).ToArray());
        }

        [Theory]
        [InlineData(true, true, "neutrals+friends")]
        [InlineData(true, false, "neutrals")]
        [InlineData(false, true, "friends")]
        [InlineData(false, false, "enemies")]
        public void Targets_summarises_the_flags(bool neutrals, bool friends, string expected)
        {
            Assert.Equal(expected, KillReport.Targets(neutrals, friends));
        }

        [Fact]
        public void A_neighbour_carries_the_relation_its_turrets_read()
        {
            var r = new KillReport { Identity = 1, Name = "x" };
            r.Near.Add(new KillNeighbour { EntityId = 7, Name = "s", OwnerTag = "IGSL", DistanceKm = 0.3, Weapons = 1, Relation = "Enemies", Reputation = -620 });
            Assert.EndsWith(" near=1 [IGSL 7 \"s\" 0.30km weapons=1 rel=Enemies rep=-620]", r.Format());
        }

        [Fact]
        public void A_non_hostile_neighbour_is_counted()
        {
            var r = new KillReport { Identity = 1, Name = "x" };
            r.Near.Add(new KillNeighbour { EntityId = 7, Name = "Sentinel", OwnerTag = "SPRT", DistanceKm = 1.234, Weapons = 2, NonHostileTurrets = 1 });
            Assert.EndsWith(" near=1 [SPRT 7 \"Sentinel\" 1.23km weapons=2 nonhostile=1]", r.Format());
        }
    }
}
