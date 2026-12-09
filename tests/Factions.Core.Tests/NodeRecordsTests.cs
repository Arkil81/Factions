using System;
using System.Collections.Generic;
using System.IO;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class NodeRecordsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 4, 20, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Horizon = TimeSpan.FromDays(30);

        /// <summary>The production shape: a station is seen, deleted, and after a restart its id is
        /// minted again for a node far away. The new node must be unknown to whoever saw the old one.
        /// <c>ctl</c> saw it too but is not purged: it shows the scenario reproduces the inheritance.</summary>
        [Fact]
        public void A_reminted_id_does_not_inherit_the_deleted_nodes_memory()
        {
            var w = new WorldModel();
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.5);
            home.OwnerFactionTag = "EXP";
            SpatialNode old = w.Graph.Add(new Vec3(50, 0, 0), 0.5);
            old.OwnerFactionTag = "Srr";
            var exp = new FactionState { Tag = "EXP" };
            var ctl = new FactionState { Tag = "CTL" };
            exp.Knowledge.Touch(old, T0);
            ctl.Knowledge.Touch(old, T0);
            string id = old.Id;

            w.RemoveNode(id);
            NodeRecords.Forget(new List<FactionState> { exp }, id);

            // A restart reloads the surviving nodes by id; the sequence starts again and hands out
            // the first id not in the graph.
            var after = new WorldModel();
            after.Graph.Add(home.Position, 0.5, home.Id).OwnerFactionTag = "EXP";
            SpatialNode reminted = after.Graph.Add(new Vec3(7400, 0, 0), 0.5);
            reminted.OwnerFactionTag = "FCTM";

            DateTime now = T0.AddDays(1);
            Assert.Equal(id, reminted.Id);
            Assert.True(KnowledgeView.IsDiscovered(after.Graph, "CTL", ctl.Knowledge, id, now, Horizon, 100.0));
            Assert.False(KnowledgeView.IsDiscovered(after.Graph, "EXP", exp.Knowledge, id, now, Horizon, 100.0));
        }

        [Fact]
        public void Forget_removes_every_node_keyed_record_and_only_that_node()
        {
            var a = new SpatialNode { Id = "N001", Position = new Vec3(0, 0, 0) };
            var b = new SpatialNode { Id = "N002", Position = new Vec3(10, 0, 0) };
            var s = new FactionState { Tag = "NBS" };
            foreach (SpatialNode n in new[] { a, b })
            {
                s.Knowledge.Touch(n, T0);
                s.PatrolNodeCooldowns[n.Id] = T0;
                s.ReinforceNodeCooldowns[n.Id] = T0;
                s.ReinforcePresenceSeconds[n.Id] = 5;
                s.ReinforceOptIn[n.Id] = 1;
                s.ReinforceOptOut.Add(n.Id);
                s.PerceivedThreatBonusByNode[n.Id] = 0.2;
                s.RaidRefusedUtc[n.Id] = T0;
                s.NestResponses.Add(new NestResponseRecord { NodeId = n.Id, Utc = T0 });
            }
            s.TradeDestCooldowns["N001"] = T0;   // keyed by faction tag, not node: out of scope

            int removed = NodeRecords.Forget(new List<FactionState> { s, null }, "N001");

            Assert.Equal(9, removed);
            Assert.False(s.Knowledge.HasLive("N001", T0, Horizon));
            Assert.False(s.PatrolNodeCooldowns.ContainsKey("N001"));
            Assert.False(s.ReinforceNodeCooldowns.ContainsKey("N001"));
            Assert.False(s.ReinforcePresenceSeconds.ContainsKey("N001"));
            Assert.False(s.ReinforceOptIn.ContainsKey("N001"));
            Assert.DoesNotContain("N001", s.ReinforceOptOut);
            Assert.False(s.PerceivedThreatBonusByNode.ContainsKey("N001"));
            Assert.False(s.RaidRefusedUtc.ContainsKey("N001"));
            Assert.DoesNotContain(s.NestResponses, r => r.NodeId == "N001");

            Assert.True(s.Knowledge.HasLive("N002", T0, Horizon));
            Assert.True(s.PatrolNodeCooldowns.ContainsKey("N002"));
            Assert.True(s.ReinforceOptOut.Contains("N002"));
            Assert.Single(s.NestResponses);
            Assert.True(s.TradeDestCooldowns.ContainsKey("N001"));
        }

        [Fact]
        public void Forget_on_an_unknown_id_removes_nothing()
        {
            var s = new FactionState { Tag = "NBS" };
            s.Knowledge.Touch(new SpatialNode { Id = "N002" }, T0);
            Assert.Equal(0, NodeRecords.Forget(new List<FactionState> { s }, "N999"));
            Assert.Equal(0, NodeRecords.Forget(new List<FactionState> { s }, null));
            Assert.Equal(0, NodeRecords.Forget(null, "N002"));
            Assert.Equal(1, s.Knowledge.Count);
        }

        [Fact]
        public void Player_memories_of_a_deleted_node_are_dropped_and_saved()
        {
            string dir = Path.Combine(Path.GetTempPath(), "fac626-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new PlayerKnowledgeStore(dir);
                var gone = new SpatialNode { Id = "N581", Position = new Vec3(0, 0, 0) };
                var kept = new SpatialNode { Id = "N570", Position = new Vec3(10, 0, 0) };
                store.Touch(1, gone, T0);
                store.Touch(2, gone, T0);
                store.Touch(2, kept, T0);
                store.Touch(3, kept, T0);
                store.SaveIfDirty();

                Assert.Equal(2, store.Forget("N581"));
                store.SaveIfDirty();

                var reloaded = new PlayerKnowledgeStore(dir);
                Assert.False(reloaded.For(1).HasLive("N581", T0, Horizon));
                Assert.False(reloaded.For(2).HasLive("N581", T0, Horizon));
                Assert.True(reloaded.For(2).HasLive("N570", T0, Horizon));
                Assert.True(reloaded.For(3).HasLive("N570", T0, Horizon));
                Assert.Equal(0, reloaded.Forget("N581"));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        /// <summary>The repair for ids deleted before the purge existed: a reading older than the
        /// deletion goes, a reading of the node minted since stays.</summary>
        [Fact]
        public void ForgetMemoriesBefore_drops_only_readings_older_than_the_deletion()
        {
            var node = new SpatialNode { Id = "N581", Position = new Vec3(0, 0, 0) };
            DateTime deleted = T0.AddHours(2);
            var stale = new FactionState { Tag = "EXP" };
            var fresh = new FactionState { Tag = "FCTM" };
            var other = new FactionState { Tag = "NBS" };
            stale.Knowledge.Touch(node, T0);
            fresh.Knowledge.Touch(node, deleted.AddHours(1));
            other.Knowledge.Touch(new SpatialNode { Id = "N570" }, T0);

            int removed = NodeRecords.ForgetMemoriesBefore(new List<FactionState> { stale, fresh, other, null }, "N581", deleted);

            Assert.Equal(1, removed);
            Assert.False(stale.Knowledge.HasLive("N581", T0, Horizon));
            Assert.True(fresh.Knowledge.HasLive("N581", deleted.AddHours(1), Horizon));
            Assert.True(other.Knowledge.HasLive("N570", T0, Horizon));
            Assert.Equal(0, NodeRecords.ForgetMemoriesBefore(new List<FactionState> { stale, fresh }, "N581", deleted));
        }

        [Fact]
        public void Player_ForgetBefore_keeps_readings_taken_after_the_cutoff()
        {
            string dir = Path.Combine(Path.GetTempPath(), "fac626b-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var store = new PlayerKnowledgeStore(dir);
                var node = new SpatialNode { Id = "N581", Position = new Vec3(0, 0, 0) };
                DateTime deleted = T0.AddHours(2);
                store.Touch(1, node, T0);
                store.Touch(2, node, deleted.AddMinutes(5));

                Assert.Equal(1, store.ForgetBefore("N581", deleted));
                store.SaveIfDirty();

                var reloaded = new PlayerKnowledgeStore(dir);
                Assert.False(reloaded.For(1).HasLive("N581", T0, Horizon));
                Assert.True(reloaded.For(2).HasLive("N581", deleted.AddMinutes(5), Horizon));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
