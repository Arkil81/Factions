using System;
using System.Collections.Generic;
using System.Text;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;
using Factions.Core;

namespace Factions.Commands
{
    /// <summary>
    /// Player-permission commands for a faction's fleet (see docs/fleet-doctrine-plan.md): the listing,
    /// refits and decommissioning. What the fleet is made of is kept by rosters (<c>!factions roster</c>);
    /// the retired doctrine-line verbs answer with that route.
    /// </summary>
    public class PlayerFleetCommands : CommandModule
    {
        [Command("factions fleet", "List your faction's rosters, or show the syntax: !factions fleet [help]")]
        [Permission(MyPromoteLevel.None)]
        public void Fleet(string arg1 = null)
        {
            FactionState owner;
            string error;
            if (!PlayerCommandHelpers.TryResolveCallerFaction(Context, out owner, out error)) { Context.Respond(error); return; }

            if (arg1 != null && (arg1.Equals("help", StringComparison.OrdinalIgnoreCase)
                              || arg1.Equals("usage", StringComparison.OrdinalIgnoreCase)
                              || arg1 == "?"))
            {
                Context.Respond(FleetUsage());
                return;
            }

            Context.Respond(FactionsPlugin.Instance.Runtime.ListFleetForPlayer(owner)
                + Environment.NewLine
                + "Sub-verbs: refit, decommission. Rosters: !factions roster. !factions fleet help for syntax.");
        }

        /// <summary>Every `fleet` grammar in one block: Torch's own help only lists a command's own
        /// signature, never a verb family's.</summary>
        private static string FleetUsage()
        {
            var sb = new StringBuilder();
            sb.AppendLine("!factions fleet                                       list your rosters");
            sb.AppendLine("!factions fleet refit [<design> <n>]                  refit parked hulls of an older version to the latest, n at a time");
            sb.AppendLine("!factions fleet decommission <design> [n] [confirm]   dismantle parked hulls of a design for their components");
            sb.AppendLine("What your fleet is made of is kept by rosters: !factions roster add keep <design>:<n> builds and");
            sb.AppendLine("  replaces <n> of a design and leaves them free for any job. !factions roster for the rest.");
            sb.Append("Shop stock is a separate list: !factions store.");
            return sb.ToString();
        }

        [Command("factions fleet add", "Retired: keep ships with a roster (!factions roster add keep <design>:<n>)")]
        [Permission(MyPromoteLevel.None)]
        public void FleetAdd(string a = null, string b = null, string c = null, string d = null) { Retired(); }

        [Command("factions fleet remove", "Retired: rosters keep your fleet (!factions roster)")]
        [Permission(MyPromoteLevel.None)]
        public void FleetRemove(string a = null) { Retired(); }

        [Command("factions fleet priority", "Retired: rosters keep your fleet (!factions roster)")]
        [Permission(MyPromoteLevel.None)]
        public void FleetPriority(string a = null, string b = null) { Retired(); }

        [Command("factions fleet target", "Retired: rosters keep your fleet (!factions roster)")]
        [Permission(MyPromoteLevel.None)]
        public void FleetTarget(string a = null, string b = null) { Retired(); }

        [Command("factions fleet concurrent", "Retired: rosters keep your fleet (!factions roster)")]
        [Permission(MyPromoteLevel.None)]
        public void FleetConcurrent(string a = null, string b = null) { Retired(); }

        [Command("factions fleet pause", "Retired: rosters keep your fleet (!factions roster)")]
        [Permission(MyPromoteLevel.None)]
        public void FleetPause(string a = null) { Retired(); }

        [Command("factions fleet resume", "Retired: rosters keep your fleet (!factions roster)")]
        [Permission(MyPromoteLevel.None)]
        public void FleetResume(string a = null) { Retired(); }

        private void Retired()
        {
            Context.Respond(Factions.Wire.UiText.FleetLinesRetired);
        }

        [Command("factions fleet refit",
            "Refit parked hulls of an older version of a design to its latest, n at a time: "
            + "!factions fleet refit [<design> <n>] (0 stops; no arguments lists)")]
        [Permission(MyPromoteLevel.None)]
        public void FleetRefit(string design = null, string capToken = null)
        {
            FactionState owner;
            string error;
            if (!PlayerCommandHelpers.TryResolveCallerFaction(Context, out owner, out error)) { Context.Respond(error); return; }

            if (string.IsNullOrEmpty(design))
            {
                Context.Respond(FactionsPlugin.Instance.Runtime.DescribeHullRefitsForPlayer(owner));
                return;
            }
            int cap;
            if (string.IsNullOrEmpty(capToken) || !int.TryParse(capToken, out cap))
            {
                Context.Respond("Usage: !factions fleet refit <design> <n> (hulls in refit at once; 0 stops).");
                return;
            }

            if (PlayerCommandHelpers.RefuseSpend(Context, owner)) return;
            Context.Respond(FactionsPlugin.Instance.Runtime.SetHullRefitCapForPlayer(owner, design, cap));
        }

        [Command("factions fleet decommission",
            "Dismantle parked hulls of a design (shelf included) for their components, and take it out of your rosters: "
            + "!factions fleet decommission <design> [count] [confirm] (without confirm it only says what it would do)")]
        [Permission(MyPromoteLevel.None)]
        public void Decommission(string design = null, string arg2 = null, string arg3 = null)
        {
            FactionState owner;
            string error;
            if (!PlayerCommandHelpers.TryResolveCallerFaction(Context, out owner, out error)) { Context.Respond(error); return; }

            int count;
            bool apply;
            if (!FactionRuntime.TryReadDecommissionArgs(new List<string> { arg2, arg3 }, "confirm",
                    out count, out apply, out error))
            {
                Context.Respond(error + " Usage: !factions fleet decommission <design> [count] [confirm]");
                return;
            }
            // Without confirm it only reports what it would dismantle, which any member may read.
            if (apply && PlayerCommandHelpers.RefuseSpend(Context, owner)) return;
            Context.Respond(FactionsPlugin.Instance.Runtime.DecommissionForPlayer(owner, design, count, apply));
        }

    }
}
