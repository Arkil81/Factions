using System;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class PilotHostilityTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void AnAttackIsHeldForTheWindow_AndTheNextOneExtendsIt()
        {
            var h = new PilotHostility();
            Assert.True(h.Mark(7, "IMPR", Now));
            Assert.False(h.Mark(7, "impr", Now.AddMinutes(6)));                    // still held: not fresh
            Assert.True(h.Holds(7, "IMPR", Now.AddMinutes(6) + PilotHostility.Hold - TimeSpan.FromSeconds(1)));
            Assert.False(h.Holds(7, "IMPR", Now.AddMinutes(6) + PilotHostility.Hold));
        }

        [Fact]
        public void OnlyThatPilotAndThatFaction()
        {
            var h = new PilotHostility();
            h.Mark(7, "IMPR", Now);
            Assert.False(h.Holds(8, "IMPR", Now));
            Assert.False(h.Holds(7, "METC", Now));
            Assert.False(h.Mark(0, "IMPR", Now));
        }

        [Fact]
        public void WhatHasRunOutIsDropped()
        {
            var h = new PilotHostility();
            h.Mark(7, "IMPR", Now);
            h.Mark(8, "IMPR", Now.AddMinutes(5));
            h.Prune(Now + PilotHostility.Hold);
            Assert.Equal(1, h.Count);
            Assert.True(h.Holds(8, "IMPR", Now + PilotHostility.Hold));
        }

        [Fact]
        public void AHoldForAPartner_EndsWhenThePartnersDoes_AndIsNeverShortened()
        {
            var h = new PilotHostility();
            Assert.True(h.MarkUntil(7, "METC", Now.AddMinutes(4), Now));
            Assert.False(h.MarkUntil(7, "METC", Now.AddMinutes(2), Now));
            Assert.True(h.Holds(7, "METC", Now.AddMinutes(3)));
            Assert.False(h.Holds(7, "METC", Now.AddMinutes(4)));
            Assert.False(h.MarkUntil(8, "METC", Now, Now));                       // already over
            PilotHostility.Held held = Assert.Single(h.Running(Now));
            Assert.Equal(7, held.IdentityId);
            Assert.Equal("METC", held.NpcTag);
            Assert.Empty(h.Running(Now.AddMinutes(4)));
        }

        [Theory]
        [InlineData("N1", false, true, false, true)]     // a partner's Guard at the owner's node
        [InlineData("N2", false, true, false, false)]    // its Guard defends somebody else's
        [InlineData("N1", true, true, false, false)]     // the Guard was destroyed
        [InlineData("N1", false, false, false, false)]   // no pact with the owner
        [InlineData("N1", false, true, true, false)]     // a player faction holds nobody
        public void OnlyAPartnerWithAGuardAtTheOwnersNode_SendsGuards(string target, bool intercepted, bool pact, bool player, bool sends)
        {
            var graph = new SpatialGraph();
            graph.Nodes["N1"] = new SpatialNode { Id = "N1", OwnerFactionTag = "IMPR" };
            graph.Nodes["N2"] = new SpatialNode { Id = "N2", OwnerFactionTag = "TFEG" };
            var owner = new FactionState { Tag = "IMPR" };
            var partner = new FactionState { Tag = "METC", IsPlayerFaction = player };
            var idle = new FactionState { Tag = "IGSL" };                          // in the pact, sent nothing
            if (pact) owner.PactWith.Add("METC");
            owner.PactWith.Add("IGSL");
            partner.PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Haul, ActorTag = "METC", TargetNodeId = "N1" });
            partner.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "METC", TargetNodeId = target, Intercepted = intercepted,
            });

            var senders = PilotHostility.GuardSenders(owner, new[] { owner, partner, idle }, graph);

            if (sends) Assert.Equal(new[] { "METC" }, senders);
            else Assert.Empty(senders);
        }
    }
}
