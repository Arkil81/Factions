using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Factions.Core;

namespace Factions.Core.Tests
{
    /// <summary>
    /// A fixed scenario run with or without a shock engine attached, returning the run's decision
    /// sequence and end state as one string (docs/world-shocks.md, Balancing and testing, Dry purity).
    /// Two runs that return equal strings made the same decisions and ended in the same faction state,
    /// ledgers, ownership and standings.
    ///
    /// <para>Three NPC factions with real personalities think through <see cref="FactionBrain"/> every
    /// five simulated minutes; Claim, Reinforce, Raid and Expand enact; a station changes hands every
    /// 30 ticks and a raid is recorded every 45, so standings, ownership and money all move. The engine,
    /// when given, is attached to the world, fed every decision, and stepped after the lifecycle step,
    /// where the host steps it. <paramref name="onTick"/> runs before the engine steps, for a caller
    /// that forces engine state at a given tick.</para>
    /// </summary>
    internal static class ShockPurityHarness
    {
        public static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        public static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);

        public static string Run(ShockEngine engine, int ticks = 288, int seed = 7,
                                 Action<int, ShockEngine, WorldModel, List<FactionState>> onTick = null)
        {
            List<FactionState> states;
            WorldModel world = BuildWorld(seed, out states);
            FactionTuning t = world.Tuning;
            Dictionary<string, Personality> ps = Personalities.All();
            var brain = new FactionBrain();
            var inputs = new ShockInputs();
            var sb = new StringBuilder();
            if (engine != null) engine.Attach(world);

            for (int tick = 1; tick <= ticks; tick++)
            {
                world.UtcNow = T0 + TimeSpan.FromTicks(Tick.Ticks * tick);
                world.AccrueIncome(states);
                foreach (FactionState st in states)
                {
                    if (FactionLifecycle.IsDormant(st, world.UtcNow)) continue;
                    Personality p = ps[st.PersonalityId];
                    Decision d = brain.Think(st, p, world, new SeededRandom(st.RngSeed + tick), t);
                    if (engine != null) inputs.OnDecision(st.Tag, d.Intent.Kind);
                    sb.Append(tick).Append(' ').Append(st.Tag).Append(' ').Append(d.Intent.Kind).Append(' ').Append(d.Intent.TargetNodeId).Append('\n');
                    switch (d.Intent.Kind)
                    {
                        case ActionKind.Claim: world.Claim(st.Tag, d.Intent.TargetNodeId); break;
                        case ActionKind.Reinforce: world.Reinforce(st.Tag, d.Intent.TargetNodeId); break;
                        case ActionKind.Raid: world.Raid(st.Tag, d.Intent.TargetNodeId); break;
                        case ActionKind.Expand: world.ExpandFrom(st.Tag, d.Intent.TargetNodeId); break;
                    }
                }
                if (tick % 30 == 0) Take(world, "ALFA", "CHAR");
                if (tick % 45 == 0) world.RecordEvent(FactionEventKind.RaidRepelled, "BRAV", "ALFA", null, 2, 1.0);

                Dictionary<string, double> strain = HoardStrain.Evaluate(states, world, t, null);
                foreach (FactionState st in states)
                {
                    Diplomacy.Drift(st, ps[st.PersonalityId], world, t, strain);
                    Diplomacy.AccrueFatigue(st, world, t);
                }
                Diplomacy.ApplyIncidents(states, world, t);
                FactionEventLog.Drain(states, world, t.RecentEventCap);
                FactionLifecycle.Step(states, world, t, null, null, null);
                world.DecayInfluence(0.01);
                if (onTick != null) onTick(tick, engine, world, states);
                if (engine != null) engine.Step(states, world, t, inputs);
            }

            foreach (FactionState st in states)
            {
                sb.Append(st.Tag).Append(" treasury=").Append(world.GetTreasury(st.Tag))
                  .Append(" events=").Append(st.RecentEvents.Count).Append(" rev=").Append(st.EventsRevision)
                  .Append(" dormant=").Append(st.DormantUntilUtc.Ticks);
                foreach (var kv in st.Relations.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value.ToString("R"));
                sb.Append('\n');
            }
            foreach (SpatialNode n in world.Graph.Nodes.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
                sb.Append(n.Id).Append(' ').Append(n.OwnerFactionTag).Append(' ').Append(n.HoldStrength.ToString("R")).Append('\n');
            sb.Append("pending=").Append(world.PendingEvents.Count);
            return sb.ToString();
        }

        private static WorldModel BuildWorld(int seed, out List<FactionState> states)
        {
            WorldModel world = TestSupport.World(seed);
            world.UtcNow = T0;
            string[] tags = { "ALFA", "BRAV", "CHAR" };
            string[] persIds = { "raider", "mercantile", "settler" };
            states = new List<FactionState>();
            for (int f = 0; f < tags.Length; f++)
            {
                for (int i = 0; i < 4; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 100.0 + i * 10.0, 0, 0), 0.5, "N-" + tags[f] + "-" + i);
                    n.OwnerFactionTag = tags[f];
                    n.HoldStrength = 0.8;
                }
                world.SetTreasury(tags[f], 100000 * (f + 1));
                states.Add(new FactionState { Tag = tags[f], PersonalityId = persIds[f], RngSeed = 11 + f });
            }
            return world;
        }

        private static void Take(WorldModel world, string winner, string loser)
        {
            SpatialNode n = world.Graph.OwnedBy(loser).OrderBy(x => x.Id, StringComparer.Ordinal).FirstOrDefault();
            if (n == null || world.Graph.OwnedBy(loser).Count() <= 1) return;
            n.OwnerFactionTag = winner;
            world.RecordEvent(FactionEventKind.NodeConquered, winner, loser, n.Id);
        }
    }
}
