using System;
using System.Collections.Generic;
using System.Text;
using Factions.Core;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;

namespace Factions.Commands
{
    /// <summary>
    /// <c>!factions news</c> shows whether major broadcasts reach the caller in chat and the latest
    /// headlines; <c>!factions news off|on</c> turns the chat line off or back on, remembered across
    /// restarts (<see cref="NewsChatOptOut"/>). Runs where the simulation does: on a Nexus agent the
    /// command is forwarded to the authority, which sends the line.
    /// </summary>
    public class PlayerNewsCommands : CommandModule
    {
        private const int Latest = 3;

        [Command("factions news", "News broadcasts in chat: !factions news [off|on]")]
        [Permission(MyPromoteLevel.None)]
        public void News(string state = null)
        {
            FactionsPlugin plugin = FactionsPlugin.Instance;
            NewsChatManager chat = plugin != null ? plugin.NewsDelivery : null;
            if (chat == null) { Context.Respond("News is not available on this server right now."); return; }
            CommandCaller caller = PlayerCommandHelpers.Caller(Context);
            if (caller == null) { Context.Respond("Run this in-game, not from the server console. The bridge verb 'factions news' reports the desk."); return; }

            if (string.IsNullOrEmpty(state))
            {
                var sb = new StringBuilder(chat.IsOff(caller.SteamId)
                    ? "Major news broadcasts are off for you. Turn them on with !factions news on."
                    : "Major news broadcasts reach you in chat. Turn them off with !factions news off.");
                NewsDesk desk = plugin.Runtime != null ? plugin.Runtime.News : null;
                List<NewsItem> items = desk != null ? desk.NewestFirst() : new List<NewsItem>();
                if (items.Count == 0) sb.Append("\nNo broadcasts yet.");
                DateTime now = DateTime.UtcNow;
                for (int i = 0; i < items.Count && i < Latest; i++)
                    sb.Append("\n").Append(NewsReport.Age(now, items[i].Utc)).Append(" ago: ")
                      .Append(Factions.Core.NewsChat.Text(items[i]));
                Context.Respond(sb.ToString());
                return;
            }

            bool off;
            if (string.Equals(state, "off", StringComparison.OrdinalIgnoreCase)) off = true;
            else if (string.Equals(state, "on", StringComparison.OrdinalIgnoreCase)) off = false;
            else { Context.Respond("Use !factions news off, or !factions news on."); return; }

            bool saved = chat.SetOff(caller.SteamId, off);
            Context.Respond((off
                    ? "Major news broadcasts are off for you."
                    : "Major news broadcasts will reach you in chat.")
                + (saved ? "" : " It could not be saved, so it lasts until the next restart."));
        }
    }
}
