using System.Collections.Generic;

namespace FactionsUI.Ships;

/// <summary>A cockpit, seat, remote control or AI Flight block on a hull's first grid, and which way it
/// faces there.</summary>
internal struct FacingSeat
{
    /// <summary>Directions in the numbering of SE's <c>Base6Directions.Direction</c>: forward 0, backward 1,
    /// left 2, right 3, up 4, down 5.</summary>
    internal int Forward;
    internal int Up;
    internal FacingEvidence Kind;
}

/// <summary>How well a seat tells which way the hull faces, weakest first.</summary>
internal enum FacingEvidence
{
    /// <summary>A bed, desk, bathroom or passenger seat, which faces wherever the room does.</summary>
    Furniture,
    /// <summary>An AI Flight block: the pilot of a drone, which has no seat.</summary>
    FlightBlock,
    RemoteControl,
    /// <summary>A cockpit or seat that can fly the ship.</summary>
    ControlSeat,
    /// <summary>The seat the author marked as the ship's main cockpit.</summary>
    MainCockpit,
}

/// <summary>
/// Which way a hull faces and which way up it stands, in its first grid's own axes. A grid's axes come from
/// the first block its author placed and say nothing about the ship, so whatever pilots it decides, as it
/// does for the server's autopilot (<c>Factions.Core.HullOrientation</c>).
/// </summary>
internal static class HullFacing
{
    internal const int GridForward = 0;
    internal const int GridUp = 4;

    /// <summary>The attitude most seats share among those of the best <see cref="FacingEvidence"/> present;
    /// the earliest listed wins a tie. The grid's own axes when the list is empty. False only then.</summary>
    internal static bool Pick(IList<FacingSeat> seats, out int forward, out int up)
    {
        forward = GridForward;
        up = GridUp;
        if (seats == null || seats.Count == 0) return false;

        FacingEvidence best = seats[0].Kind;
        foreach (FacingSeat s in seats)
            if (s.Kind > best) best = s.Kind;

        int bestVotes = 0;
        foreach (FacingSeat candidate in seats)
        {
            if (candidate.Kind != best) continue;
            int votes = 0;
            foreach (FacingSeat s in seats)
                if (s.Kind == best && s.Forward == candidate.Forward && s.Up == candidate.Up) votes++;
            if (votes <= bestVotes) continue;
            bestVotes = votes;
            forward = candidate.Forward;
            up = candidate.Up;
        }
        return true;
    }
}
