using System;
using System.Collections.Generic;
using Factions.Core;
using NLog;
using Sandbox.Game;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.SessionComponents;
using Sandbox.Game.World;
using VRage.Game;
using VRage.Game.ModAPI;

namespace Factions
{
    /// <summary>
    /// Keeps every player-faction member at SE's friendly threshold with their own faction, so the
    /// contract boards of their own stations are open to them (<see cref="OwnFactionReputation"/>,
    /// FAC-730). Runs on every server, agents included. Game thread only.
    ///
    /// <para><b>The threshold itself, not more.</b> It meets the highest vanilla
    /// <c>MinReputationRequirement</c>, and SE's friendly store bonus is zero there, so no price at the
    /// faction's own stations moves.</para>
    /// </summary>
    internal sealed class OwnFactionReputationHold
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
        private static readonly Action<string> TraceSink = line => Log.Info(line);

        /// <summary>True while this class is writing, so the conduct capture ignores the write.</summary>
        internal static bool Writing { get; private set; }

        private readonly OwnFactionReputation _hold = new OwnFactionReputation(new Field());
        private DateTime _nextUtc;
        private bool _adopted;

        public void Tick(DateTime nowUtc)
        {
            if (nowUtc < _nextUtc) return;
            _nextUtc = nowUtc + Interval;

            MySession session = MySession.Static;
            if (session == null || session.Factions == null || session.Players == null) return;
            MySessionComponentEconomy economy = session.GetComponent<MySessionComponentEconomy>();
            if (economy == null || economy.EconomyDefinition == null) return;
            int target = economy.EconomyDefinition.ReputationFriendlyMin;

            var members = new List<PlayerFactionMember>();
            var tags = new List<string>();
            foreach (MyFaction f in session.Factions.GetAllFactions())
            {
                if (f == null || f.FactionType != MyFactionTypes.PlayerMade || string.IsNullOrEmpty(f.Tag)) continue;
                tags.Add(f.Tag);
                foreach (KeyValuePair<long, MyFactionMember> kv in f.Members)
                    if (kv.Key != 0 && !session.Players.IdentityIsNpc(kv.Key))
                        members.Add(new PlayerFactionMember(kv.Key, f.Tag));
            }

            var online = new HashSet<long>();
            foreach (MyPlayer p in session.Players.GetOnlinePlayers())
                if (!p.IsBot && p.Identity != null) online.Add(p.Identity.IdentityId);

            _hold.Trace = PlayerReputationManager.DebugRepSync ? TraceSink : null;
            if (!_adopted)
            {
                _adopted = true;
                var identities = new List<long>();
                foreach (MyIdentity identity in session.Players.GetAllIdentities()) identities.Add(identity.IdentityId);
                _hold.Adopt(identities, tags, target);
            }
            _hold.RunPass(members, online, target, MyPerGameSettings.DefaultFactionReputation);
        }

        /// <summary>
        /// <see cref="SePersonalReputationField"/> toward a player faction. SE's replicating write,
        /// <c>AddFactionPlayerReputation</c>, generates nothing for a <c>PlayerMade</c> faction, while
        /// the client half applies the absolute value it is sent without looking at the type. So the
        /// faction is typed as an NPC one for the length of the call.
        /// </summary>
        private sealed class Field : IPersonalReputationField
        {
            private readonly SePersonalReputationField _inner = new SePersonalReputationField();

            public bool TryRead(long identityId, string tag, out int reputation)
            {
                return _inner.TryRead(identityId, tag, out reputation);
            }

            public bool Write(long identityId, string tag, int reputation)
            {
                return AsNpc(tag, () => _inner.Write(identityId, tag, reputation));
            }

            public bool Resend(long identityId, string tag)
            {
                return AsNpc(tag, () => _inner.Resend(identityId, tag));
            }

            public int Clamp(int reputation)
            {
                return _inner.Clamp(reputation);
            }

            private static bool AsNpc(string tag, Func<bool> call)
            {
                MyFaction faction = MySession.Static.Factions.TryGetFactionByTag(tag);
                if (faction == null || faction.FactionType != MyFactionTypes.PlayerMade) return false;
                Writing = true;
                faction.FactionType = MyFactionTypes.Trader;
                try { return call(); }
                finally
                {
                    faction.FactionType = MyFactionTypes.PlayerMade;
                    Writing = false;
                }
            }
        }
    }
}
