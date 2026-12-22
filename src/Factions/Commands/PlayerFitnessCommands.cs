using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;
using VRageMath;

namespace Factions.Commands
{
    /// <summary><c>!factions fitness</c>: the caller's fitness and gear (<see cref="FitnessService"/>), from
    /// what the authority last answered for them. <c>!factions gear</c> and <c>!factions train</c>: what the
    /// station beside them sells (<see cref="GearService"/>). All run on the server the player is
    /// connected to.</summary>
    public class PlayerFitnessCommands : CommandModule
    {
        [Command("factions fitness", "Your fitness: survival buffs that you keep when you die")]
        [Permission(MyPromoteLevel.None)]
        public void Fitness()
        {
            FitnessService fitness = FitnessService.Instance;
            if (fitness == null) { Context.Respond("Fitness is not available on this server right now."); return; }
            CommandCaller caller = PlayerCommandHelpers.Caller(Context);
            Context.Respond(caller != null ? fitness.Describe(caller.SteamId) : fitness.Status());
        }

        [Command("factions gear", "Plating and shields for your suit, at a station: !factions gear [buy <name> | repair] [confirm]")]
        [Permission(MyPromoteLevel.None)]
        public void Gear(string action = null, string item = null, string confirm = null) { Serve(action, item, confirm); }

        [Command("factions train", "Buy fitness at a station: !factions train [confirm]")]
        [Permission(MyPromoteLevel.None)]
        public void Train(string confirm = null) { Serve("train", confirm, null); }

        private void Serve(string action, string item, string confirm)
        {
            GearService gear = FactionsPlugin.Instance != null ? FactionsPlugin.Instance.Gear : null;
            if (gear == null) { Context.Respond("Gear is not available on this server right now."); return; }
            CommandCaller caller = PlayerCommandHelpers.Caller(Context);
            if (caller == null) { Context.Respond("Run this in-game, not from the server console."); return; }
            Context.Respond(gear.Run(caller.SteamId, caller.IdentityId, caller.HasPosition ? caller.PositionM : (Vector3D?)null, action, item, confirm));
        }
    }
}
