using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>VoteRewards' !topreward finds a voter by display name in a list ranked by Steam ID
    /// (FAC-560). These tests read the rewritten list the way the plugin does.</summary>
    public class VoterListNamesTests
    {
        private const ulong Alice = 76561198038986398UL;
        private const ulong Bob = 76561198888000060UL;

        // The plugin's own model: VoteRewards' Voter / VoterResponse.
        private sealed class Voter { public string Nickname { get; set; } public int Votes { get; set; } }
        private sealed class VoterResponse { public string Name { get; set; } public string Month { get; set; } public List<Voter> Voters { get; set; } }

        private static string NameOf(ulong id)
        {
            if (id == Alice) return "VasillisGr";
            if (id == Bob) return "Kuzuri";
            return null;
        }

        /// <summary>The plugin's lookup: <c>Voters.Find(v =&gt; v.Nickname == DisplayName)?.Votes ?? 0</c>.</summary>
        private static int VotesFor(string json, string displayName)
        {
            VoterResponse r = JsonConvert.DeserializeObject<VoterResponse>(json);
            Voter v = r?.Voters?.Find(x => x.Nickname == displayName);
            return v == null ? 0 : v.Votes;
        }

        [Fact]
        public void A_steamid_carried_in_nickname_becomes_the_display_name()
        {
            string json = "{\"name\":\"AWL\",\"month\":\"202610\",\"voters\":[{\"nickname\":\"" + Alice + "\",\"votes\":\"14\"},"
                        + "{\"nickname\":\"" + Bob + "\",\"votes\":3}]}";
            Assert.Equal(0, VotesFor(json, "VasillisGr"));

            int rewritten;
            string fixedJson = VoterListNames.Rewrite(json, NameOf, out rewritten);

            Assert.Equal(2, rewritten);
            Assert.Equal(14, VotesFor(fixedJson, "VasillisGr"));
            Assert.Equal(3, VotesFor(fixedJson, "Kuzuri"));
        }

        [Fact]
        public void A_separate_steamid_field_replaces_a_site_nickname_that_differs_from_the_game_name()
        {
            string json = "{\"voters\":[{\"nickname\":\"vasillis_on_the_site\",\"steamid\":\"" + Alice + "\",\"votes\":\"9\"}]}";
            Assert.Equal(0, VotesFor(json, "VasillisGr"));

            int rewritten;
            string fixedJson = VoterListNames.Rewrite(json, NameOf, out rewritten);

            Assert.Equal(1, rewritten);
            Assert.Equal(9, VotesFor(fixedJson, "VasillisGr"));
        }

        [Fact]
        public void An_unknown_steamid_is_left_as_the_site_sent_it()
        {
            string json = "{\"voters\":[{\"nickname\":\"76561198000000001\",\"votes\":\"5\"},{\"nickname\":\"" + Bob + "\",\"votes\":\"2\"}]}";
            int rewritten;
            string fixedJson = VoterListNames.Rewrite(json, NameOf, out rewritten);

            Assert.Equal(1, rewritten);
            Assert.Equal(5, VotesFor(fixedJson, "76561198000000001"));
            Assert.Equal(2, VotesFor(fixedJson, "Kuzuri"));
        }

        [Fact]
        public void A_list_with_nothing_to_resolve_is_returned_unchanged()
        {
            string json = "{\"voters\":[{\"nickname\":\"Someone\",\"votes\":\"5\"}]}";
            int rewritten;
            Assert.Same(json, VoterListNames.Rewrite(json, NameOf, out rewritten));
            Assert.Equal(0, rewritten);
        }

        [Theory]
        [InlineData("Error: Network error.")]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("{not json")]
        [InlineData("{\"voters\":\"none\"}")]
        [InlineData("[1,2,3]")]
        public void The_plugins_error_strings_and_malformed_bodies_pass_through(string body)
        {
            int rewritten;
            Assert.Equal(body, VoterListNames.Rewrite(body, NameOf, out rewritten));
            Assert.Equal(0, rewritten);
        }

        [Theory]
        [InlineData("1234")]
        [InlineData("765611980389863980")]
        [InlineData("00000000000000001")]
        public void A_number_that_is_not_a_steamid_is_not_resolved(string nickname)
        {
            bool asked = false;
            Func<ulong, string> spy = id => { asked = true; return "X"; };
            int rewritten;
            VoterListNames.Rewrite("{\"voters\":[{\"nickname\":\"" + nickname + "\",\"votes\":1}]}", spy, out rewritten);
            Assert.False(asked);
            Assert.Equal(0, rewritten);
        }
    }
}
