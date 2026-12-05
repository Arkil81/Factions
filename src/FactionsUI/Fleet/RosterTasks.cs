using System;

namespace FactionsUI.Fleet;

/// <summary>
/// A roster's task as the player reads it, over the server's duties: "Patrol from here" is the Patrol
/// duty bound to a station. Some duties take the station as the roster's target, the others as its
/// home; <see cref="UsesTarget"/> says which, so the editor sends the right option.
/// </summary>
internal static class RosterTasks
{
    internal struct Task
    {
        internal string Duty;
        internal string Label;
        internal string Description;
        internal bool UsesTarget;
    }

    internal static readonly Task[] All =
    {
        new Task { Duty = "Patrol", Label = "Patrol from here", UsesTarget = true,
                   Description = "Flies patrols that guard the station and the space around it." },
        new Task { Duty = "Defend", Label = "Defend here", UsesTarget = true,
                   Description = "Stays at the station and counts toward its defence." },
        new Task { Duty = "Raid", Label = "Raid from here", UsesTarget = false,
                   Description = "Flies your raids, based at the station." },
        new Task { Duty = "Mine", Label = "Mine from here", UsesTarget = false,
                   Description = "Mines the deposits around the station and brings the ore home." },
        new Task { Duty = "Guard", Label = "Answer attacks from here", UsesTarget = true,
                   Description = "When one of your stations is attacked, its defence sends these ships first, nearest first." },
        new Task { Duty = "Standby", Label = "Hold here", UsesTarget = false,
                   Description = "Kept in reserve at the station; flies nothing." },
    };

    internal static int IndexOf(string duty)
    {
        for (int i = 0; i < All.Length; i++)
            if (string.Equals(All[i].Duty, duty, StringComparison.OrdinalIgnoreCase)) return i;
        return All.Length - 1;
    }

    internal static Task For(string duty)
    {
        return All[IndexOf(duty)];
    }
}
