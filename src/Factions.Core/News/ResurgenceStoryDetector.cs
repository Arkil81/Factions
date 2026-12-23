using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Event stories from <see cref="ResurgenceEvent"/>s: pirates routed (credited to whoever last took
    /// ground from them inside <see cref="FactionTuning.NewsTrendWindowHours"/>), pirates returning, and
    /// a station turning pirate or mutinying.
    /// </summary>
    public sealed class ResurgenceStoryDetector : INewsDetector
    {
        public string Name { get { return "resurgence"; } }

        public void Detect(NewsContext ctx, List<NewsCandidate> found)
        {
            List<ResurgenceEvent> events = ctx.Inputs.Resurgence;
            for (int i = 0; i < events.Count; i++)
            {
                NewsCandidate c = FromEvent(ctx, events[i]);
                if (c == null) continue;
                c.Origin = Name;
                found.Add(c);
            }
        }

        private static NewsCandidate FromEvent(NewsContext ctx, ResurgenceEvent e)
        {
            if (e == null || !ctx.IsNameable(e.Tag)) return null;
            switch (e.Kind)
            {
                case ResurgenceEventKind.Routed:
                {
                    string victor = ctx.Tallies.LastAttackerOf(e.Tag, ctx.Now, ctx.Tuning.NewsTrendWindowHours);
                    bool credited = ctx.IsNameable(victor) && victor != e.Tag;
                    return new NewsCandidate
                    {
                        Archetype = NewsArchetype.PiratesRouted,
                        Kind = NewsCandidateKind.Event,
                        // {A} the victor, {B} the routed faction; the routed faction alone when nobody
                        // is credited.
                        Subjects = credited ? new[] { victor, e.Tag } : new[] { e.Tag },
                        Magnitude = 1.0,
                        Major = true,
                        NamesPlayerFaction = credited && ctx.IsPlayerFaction(victor),
                        Fact = e.Line,
                    };
                }
                case ResurgenceEventKind.Resurged:
                    return new NewsCandidate
                    {
                        Archetype = NewsArchetype.PiratesReturn,
                        Kind = NewsCandidateKind.Event,
                        Subjects = new[] { e.Tag },
                        Magnitude = 1.0,
                        Major = true,
                        Fact = e.Line,
                    };
                case ResurgenceEventKind.TurnedPirate:
                case ResurgenceEventKind.Mutinied:
                {
                    bool named = ctx.IsNameable(e.PriorOwnerTag) && e.PriorOwnerTag != e.Tag;
                    var turned = new NewsCandidate
                    {
                        Archetype = NewsArchetype.StationTurned,
                        Kind = NewsCandidateKind.Event,
                        Stage = e.Kind == ResurgenceEventKind.TurnedPirate ? 1 : 2,
                        // {A} the resurgent faction, {B} the station's former owner when known.
                        Subjects = named ? new[] { e.Tag, e.PriorOwnerTag } : new[] { e.Tag },
                        Magnitude = e.Kind == ResurgenceEventKind.Mutinied ? 0.8 : 0.6,
                        NamesPlayerFaction = named && ctx.IsPlayerFaction(e.PriorOwnerTag),
                        Fact = e.Line,
                    };
                    // The host renames the station when it turns, before the desk steps: this is its new name.
                    string station = NewsPlaces.Station(ctx.World, e.NodeId);
                    return station == null ? turned : turned.WithSlot("station", station);
                }
                default:
                    return null;
            }
        }
    }
}
