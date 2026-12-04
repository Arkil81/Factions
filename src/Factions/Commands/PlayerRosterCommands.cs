using System;
using System.Collections.Generic;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;
using Factions.Core;

namespace Factions.Commands
{
    /// <summary>Player-permission chat verb for squadron rosters and named hulls
    /// (docs/fleet-doctrine-plan.md → Slice 2 design). One command with free arguments: the grammar
    /// lives in <see cref="RosterCommands"/>, which the bridge verb and the Rosters window share.</summary>
    public class PlayerRosterCommands : CommandModule
    {
        [Command("factions roster", "Squadron rosters and named hulls: !factions roster help")]
        [Permission(MyPromoteLevel.None)]
        public void Roster(string a1 = null, string a2 = null, string a3 = null, string a4 = null, string a5 = null,
                           string a6 = null, string a7 = null, string a8 = null, string a9 = null, string a10 = null)
        {
            FactionState owner;
            string error;
            if (!PlayerCommandHelpers.TryResolveCallerFaction(Context, out owner, out error)) { Context.Respond(error); return; }

            var tokens = new List<string>();
            foreach (string a in new[] { a1, a2, a3, a4, a5, a6, a7, a8, a9, a10 })
                if (!string.IsNullOrEmpty(a)) tokens.Add(a);

            if (tokens.Count > 0 && (tokens[0].Equals("help", StringComparison.OrdinalIgnoreCase) || tokens[0] == "?"))
            {
                Context.Respond("!factions " + RosterCommands.Usage);
                return;
            }
            if (tokens.Count > 0 && RosterCommands.IsMutation(tokens[0]) && PlayerCommandHelpers.RefuseSpend(Context, owner))
                return;

            Context.Respond(FactionsPlugin.Instance.Runtime.RosterForPlayer(owner, tokens, 0));
        }
    }
}
