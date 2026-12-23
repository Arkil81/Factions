using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// Event stories from the step's <see cref="FactionEvent"/>s: a station taken, a truce broken, a
    /// raid destroyed to the last hull, a convoy plundered. Routine kinds (hauls, trades, builds,
    /// mining) never make a candidate here.
    /// </summary>
    public sealed class EventStoryDetector : INewsDetector
    {
        public string Name { get { return "events"; } }

        public void Detect(NewsContext ctx, List<NewsCandidate> found)
        {
            List<FactionEvent> events = ctx.Inputs.Events;
            for (int i = 0; i < events.Count; i++)
            {
                NewsCandidate c = FromEvent(ctx, events[i]);
                if (c == null) continue;
                c.Origin = Name;
                found.Add(c);
            }
        }

        private static NewsCandidate FromEvent(NewsContext ctx, FactionEvent e)
        {
            switch (e.Kind)
            {
                case FactionEventKind.NodeConquered: return StationTaken(ctx, e);
                case FactionEventKind.TruceBreach: return TruceBroken(ctx, e);
                case FactionEventKind.RaidRepelled: return RaidDestroyed(ctx, e);
                case FactionEventKind.ConvoyLooted: return ConvoyPlundered(ctx, e);
                default: return null;
            }
        }

        /// <summary>Winner is the actor, loser the other side. Major when the loser lost a quarter or
        /// more of its stations, or either side is a player faction.</summary>
        private static NewsCandidate StationTaken(NewsContext ctx, FactionEvent e)
        {
            string winner = e.ActorTag, loser = e.OtherTag;
            if (!ctx.IsNameable(winner) || !ctx.IsNameable(loser) || SameTag(winner, loser)) return null;

            int remaining = ctx.NodeCount(loser);
            double share = 1.0 / (remaining + 1);
            bool player = ctx.IsPlayerFaction(winner) || ctx.IsPlayerFaction(loser);

            string holding;
            if (remaining == 0) holding = loser + "'s last station";
            else if (remaining <= 2) holding = "one of " + loser + "'s last stations";
            else holding = "a station held by " + loser;

            var taken = new NewsCandidate
            {
                Archetype = NewsArchetype.StationTaken,
                Kind = NewsCandidateKind.Event,
                Subjects = new[] { winner, loser },
                Magnitude = MathUtil.Clamp01(0.3 + 2.0 * share),
                Major = share >= 0.25 || player,
                NamesPlayerFaction = player,
                Fact = "NodeConquered " + winner + " took " + (e.NodeId ?? "?") + " from " + loser
                       + "; " + loser + " holds " + remaining.ToString(CultureInfo.InvariantCulture),
            }.WithSlot("holding", holding);

            string station = NewsPlaces.Station(ctx.World, e.NodeId);
            if (station == null) return taken;
            return taken.WithSlot("station", station)
                        .WithSlot("taken", station + (remaining <= 2 ? ", " + holding : " from " + loser));
        }

        private static NewsCandidate TruceBroken(NewsContext ctx, FactionEvent e)
        {
            string breaker = e.ActorTag, victim = e.OtherTag;
            if (!ctx.IsNameable(breaker) || !ctx.IsNameable(victim) || SameTag(breaker, victim)) return null;
            bool player = ctx.IsPlayerFaction(breaker) || ctx.IsPlayerFaction(victim);
            return new NewsCandidate
            {
                Archetype = NewsArchetype.TruceBroken,
                Kind = NewsCandidateKind.Event,
                Subjects = new[] { breaker, victim },
                Magnitude = 1.0,
                Major = true,
                NamesPlayerFaction = player,
                Fact = "TruceBreach " + breaker + " attacked " + victim + " at " + (e.NodeId ?? "?"),
            };
        }

        /// <summary>Only a raid that lost every hull it brought (ratio 1, at least one hull). The
        /// defender is <c>{A}</c>, the raider <c>{B}</c>.</summary>
        private static NewsCandidate RaidDestroyed(NewsContext ctx, FactionEvent e)
        {
            if (e.Ratio < 1.0 - 1e-9 || e.Amount <= 0) return null;
            string raider = e.ActorTag, defender = e.OtherTag;
            if (!ctx.IsNameable(raider) || !ctx.IsNameable(defender) || SameTag(raider, defender)) return null;
            bool player = ctx.IsPlayerFaction(raider) || ctx.IsPlayerFaction(defender);
            return new NewsCandidate
            {
                Archetype = NewsArchetype.RaidDestroyed,
                Kind = NewsCandidateKind.Event,
                Subjects = new[] { defender, raider },
                Magnitude = MathUtil.Clamp01(0.4 + 0.15 * e.Amount),
                NamesPlayerFaction = player,
                Fact = "RaidRepelled " + raider + " lost " + e.Amount.ToString(CultureInfo.InvariantCulture)
                       + " of " + e.Amount.ToString(CultureInfo.InvariantCulture) + " hulls against " + defender
                       + " at " + (e.NodeId ?? "?"),
            };
        }

        /// <summary>A convoy's cargo taken, above <see cref="FactionTuning.NewsLootFloor"/>. Raider is
        /// <c>{A}</c>, the convoy's owner <c>{B}</c>. Magnitude grows with the log of the haul, reaching
        /// 1 at ten million credits.</summary>
        private static NewsCandidate ConvoyPlundered(NewsContext ctx, FactionEvent e)
        {
            if (e.Amount <= ctx.Tuning.NewsLootFloor) return null;
            string raider = e.ActorTag, victim = e.OtherTag;
            if (!ctx.IsNameable(raider) || !ctx.IsNameable(victim) || SameTag(raider, victim)) return null;
            bool player = ctx.IsPlayerFaction(raider) || ctx.IsPlayerFaction(victim);
            return new NewsCandidate
            {
                Archetype = NewsArchetype.ConvoyPlundered,
                Kind = NewsCandidateKind.Event,
                Subjects = new[] { raider, victim },
                Magnitude = MathUtil.Clamp01(Math.Log10(e.Amount + 1.0) / 7.0),
                NamesPlayerFaction = player,
                Fact = "ConvoyLooted " + raider + " took " + e.Amount.ToString(CultureInfo.InvariantCulture)
                       + " from " + victim + " at " + (e.NodeId ?? "?"),
            };
        }

        private static bool SameTag(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
