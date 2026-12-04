using Factions.Core;
using Factions.Wire;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-586: a player faction's naming theme and rename policy, and the suggestion a
    /// station carries when it changes hands under Ask.</summary>
    public class StationNamingPolicyTests
    {
        private static FactionState Player(string theme = null,
                                           StationRenamePolicy policy = StationRenamePolicy.Ask)
        {
            return new FactionState { Tag = "EXP", IsPlayerFaction = true, NamingTheme = theme, RenamePolicy = policy };
        }

        [Fact]
        public void AnNpcFactionAlwaysRenames_WhateverPolicyItCarries()
        {
            var npc = new FactionState { Tag = "METC", RenamePolicy = StationRenamePolicy.Keep };
            Assert.Equal(StationNameAction.Apply, StationNaming.Decide(npc));
        }

        [Fact]
        public void APlayerFactionsPolicyDecides_AndAskIsTheDefault()
        {
            Assert.Equal(StationNameAction.Suggest, StationNaming.Decide(new FactionState { IsPlayerFaction = true }));
            Assert.Equal(StationNameAction.Apply, StationNaming.Decide(Player(policy: StationRenamePolicy.Always)));
            Assert.Equal(StationNameAction.Keep, StationNaming.Decide(Player(policy: StationRenamePolicy.Keep)));
        }

        [Theory]
        [InlineData(null, "default")]
        [InlineData("Military", "default")]
        [InlineData("Miner", "miner")]
        [InlineData("Trader", "mercantile")]
        [InlineData("Builder", "settler")]
        [InlineData("Pirate", "raider")]
        public void APlayerThemeNamesItsCatalogueBucket(string theme, string bucket)
        {
            Assert.Equal(bucket, StationNaming.NamePoolFor(Player(theme)));
        }

        [Fact]
        public void AnNpcFactionDrawsFromItsPersonality_NotATheme()
        {
            Assert.Equal("raider", StationNaming.NamePoolFor(new FactionState { PersonalityId = "raider", NamingTheme = "Trader" }));
        }

        [Fact]
        public void OnlyTheFiveThemesAreThemes_AndMilitaryIsStoredAsNothing()
        {
            Assert.Equal("Pirate", StationNaming.NormaliseTheme(" pirate "));
            Assert.Null(StationNaming.NormaliseTheme("Military"));
            Assert.Null(StationNaming.NormaliseTheme("Derelict"));
            Assert.Null(StationNaming.NormaliseTheme("Factorum"));
            Assert.False(StationNaming.IsTheme("Derelict"));
            Assert.True(StationNaming.IsTheme("military"));
        }

        [Fact]
        public void ASuggestionIsVoidOnceTheNodeChangesHands()
        {
            var node = new SpatialNode { Id = "N1", DisplayName = "Kepler Yard", OwnerFactionTag = "EXP" };
            StationNaming.Suggest(node, "EXP", "Ironwall Command");
            Assert.Equal("Ironwall Command", StationNaming.PendingSuggestion(node, "EXP"));

            node.OwnerFactionTag = "METC";
            Assert.Null(StationNaming.PendingSuggestion(node, "EXP"));
            Assert.Null(StationNaming.PendingSuggestion(node, "METC"));
        }

        [Fact]
        public void ASuggestionEqualToTheCurrentNameIsNoSuggestion()
        {
            var node = new SpatialNode { Id = "N1", DisplayName = "Kepler Yard", OwnerFactionTag = "EXP" };
            StationNaming.Suggest(node, "EXP", "Kepler Yard");
            Assert.Null(node.SuggestedName);
            Assert.Null(node.SuggestedNameTag);
        }

        [Fact]
        public void APlayerTypedNameIsCleanedAndCapped()
        {
            Assert.Equal("Kepler Yard", StationNaming.CleanName("  Kepler \t\n Yard \u0007 "));
            Assert.Null(StationNaming.CleanName(" \t "));
            Assert.Equal(StationNaming.MaxNameLength, StationNaming.CleanName(new string('x', 200)).Length);
        }

        [Fact]
        public void TheNodeIdIsNotANameOfItsOwn()
        {
            Assert.False(StationNaming.HasOwnName(new SpatialNode { Id = "N7", DisplayName = "N7" }));
            Assert.False(StationNaming.HasOwnName(new SpatialNode { Id = "N7" }));
            Assert.True(StationNaming.HasOwnName(new SpatialNode { Id = "N7", DisplayName = "Kepler Yard" }));
        }

        [Fact]
        public void ThemePolicyAndSuggestionSurviveARestart()
        {
            var graph = new SpatialGraph();
            SpatialNode node = graph.Add(new Vec3(1, 2, 3), 0.5, "N1");
            node.OwnerFactionTag = "EXP";
            node.DisplayName = "Kepler Yard";
            StationNaming.Suggest(node, "EXP", "Ironwall Command");
            FactionState st = Player("Pirate", StationRenamePolicy.Keep);

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, graph.OwnedBy("EXP"), 10));
            var graph2 = new SpatialGraph();
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), graph2);

            Assert.Equal("Pirate", back.NamingTheme);
            Assert.Equal(StationRenamePolicy.Keep, back.RenamePolicy);
            Assert.Equal("Ironwall Command", StationNaming.PendingSuggestion(graph2.Nodes["N1"], "EXP"));
        }

        [Fact]
        public void TheDefaultsWriteNothing()
        {
            var graph = new SpatialGraph();
            SpatialNode node = graph.Add(new Vec3(1, 2, 3), 0.5, "N1");
            node.OwnerFactionTag = "EXP";
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(Player("Military"), graph.OwnedBy("EXP"), 10),
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });

            Assert.DoesNotContain("NamingTheme", json, System.StringComparison.Ordinal);
            Assert.DoesNotContain("RenamePolicy", json, System.StringComparison.Ordinal);
            Assert.DoesNotContain("SuggestedName", json, System.StringComparison.Ordinal);
        }

        [Fact]
        public void NodeDetail_NamingFieldsRoundTrip()
        {
            var sent = new WireNodeDetail
            {
                Exists = true, Id = "N1", DisplayName = "Kepler Yard", OwnerTag = "EXP",
                Relation = (byte)WireRelation.Own, HasStation = true, Owned = true,
                NamingTheme = "Trader", RenamePolicy = (byte)WireRenamePolicy.Keep, SuggestedName = "Ironwall Command",
            };
            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(FactionsWire.WriteNodeDetailSnapshot(sent), out read));
            Assert.Equal("Trader", read.NamingTheme);
            Assert.Equal((byte)WireRenamePolicy.Keep, read.RenamePolicy);
            Assert.Equal("Ironwall Command", read.SuggestedName);
        }

        [Fact]
        public void NodeCommand_NamingVerbsRoundTrip()
        {
            foreach (WireNodeCommand verb in new[] { WireNodeCommand.NamingTheme, WireNodeCommand.RenamePolicy,
                                                     WireNodeCommand.Rename, WireNodeCommand.NameSuggestion })
            {
                byte[] data = FactionsWire.WriteNodeCommandRequest("N1", verb, "Kepler Yard", 2);
                string nodeId; WireNodeCommand read; string target; int value;
                Assert.True(FactionsWire.TryReadNodeCommandRequest(data, out nodeId, out read, out target, out value));
                Assert.Equal(verb, read);
                Assert.Equal("Kepler Yard", target);
                Assert.Equal(2, value);
            }
        }

        [Fact]
        public void ThePolicyOrdinalsMatchOnBothSidesOfTheWire()
        {
            Assert.Equal((int)StationRenamePolicy.Ask, (int)WireRenamePolicy.Ask);
            Assert.Equal((int)StationRenamePolicy.Always, (int)WireRenamePolicy.Always);
            Assert.Equal((int)StationRenamePolicy.Keep, (int)WireRenamePolicy.Keep);
            Assert.Equal(StationRenamePolicy.Ask, StationNaming.PolicyFromOrdinal(9));
        }
    }
}
