using System;
using System.Collections.Generic;
using System.Globalization;
using Factions.Core;
using Sandbox.Game;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using Sandbox.Game.Multiplayer;
using Sandbox.Game.World;
using Torch.API.Managers;
using Torch.Managers.ChatManager;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Game.ModAPI;

namespace Factions
{
    /// <summary>The plugin's side of a player hunt (FAC-617 slice 4b, docs/fleet-doctrine-plan.md "4b
    /// Player ships"): the SE facts a ship's guardrails read, the cargo it carries, the hail, the
    /// reputation charge and the wallet. Every decision on them is Core's (<see cref="PlayerHuntGuard"/>,
    /// <see cref="PlayerHunts"/>).</summary>
    public partial class FactionsPlugin
    {
        /// <summary>A ship's cargo value and when it was read; cargo changes slowly next to the 5 s
        /// pass, and walking every container of every ship each pass is the cost worth avoiding.</summary>
        private struct CargoSample
        {
            public long Value;
            public DateTime ReadUtc;
        }

        private static readonly TimeSpan CargoSampleMaxAge = TimeSpan.FromSeconds(30);
        private readonly Dictionary<long, CargoSample> _cargoSamples = new Dictionary<long, CargoSample>();
        private readonly List<CargoStack> _cargoScratch = new List<CargoStack>();

        /// <summary>Whether this server samples the player-hunt facts of ships: with <c>fleet-hunts</c>
        /// and <c>player-hunts</c> on, and always on a Nexus agent, which cannot see the authority's switch and whose contacts
        /// are the only reading of the ships standing there.</summary>
        private bool SamplesHuntFacts
        {
            get
            {
                return (FeatureSwitch.IsOn(FeatureSwitch.FleetHunts) && FeatureSwitch.IsOn(FeatureSwitch.PlayerHunts))
                       || _nexusRole == NexusRole.Agent;
            }
        }

        /// <summary>Fills the guardrail facts of a ship contact that only the shard it stands on can read:
        /// respawn ship (1), the pilot aboard or near (2), the safe zone (3, set by the caller for every
        /// contact), and the cargo value, sampled only for a ship that passes the first three.
        /// Guardrails 4 and 5 are the authority's: per hunter and from its player index.</summary>
        private void FillHuntFacts(ref PlayerContact c, MyCubeGrid grid)
        {
            if (c.IsStatic || grid == null) return;
            c.Respawn = grid.IsRespawnGrid;

            VRageMath.Vector3D at = grid.PositionComp.GetPosition();
            double nearM = Math.Max(0, _tuning != null ? _tuning.ObservationRadiusKm : 0) * 1000.0;
            CachedPlayer[] here = _cachedPlayers;
            bool ownerNear = false;
            for (int i = 0; i < here.Length; i++)
            {
                if (here[i].Phantom || here[i].IdentityId == 0) continue;
                if (here[i].Seat == grid)
                {
                    c.PilotIdentityId = here[i].IdentityId;
                    c.PilotNear = true;
                }
                else if (here[i].IdentityId == c.IdentityId
                         && VRageMath.Vector3D.DistanceSquared(here[i].Pos, at) <= nearM * nearM) ownerNear = true;
            }
            if (!c.PilotNear) c.PilotNear = ownerNear;
            if (c.Respawn || !c.PilotNear || c.InSafeZone) return;
            c.CargoValue = CargoValueOf(grid);
        }

        /// <summary>The ship's cargo containers' contents at the item price catalogue
        /// (<see cref="PlayerCargo.Value"/>), read at most every <see cref="CargoSampleMaxAge"/>.</summary>
        private long CargoValueOf(MyCubeGrid grid)
        {
            DateTime now = DateTime.UtcNow;
            CargoSample cached;
            if (_cargoSamples.TryGetValue(grid.EntityId, out cached) && now - cached.ReadUtc < CargoSampleMaxAge)
                return cached.Value;

            IItemPriceCatalogue prices = _runtime != null && _runtime.ItemPrices != null ? _runtime.ItemPrices : _agentPrices;
            _cargoScratch.Clear();
            foreach (MyCargoContainer container in grid.GetFatBlocks<MyCargoContainer>())
            {
                if (container == null || container.Closed) continue;
                MyInventory inventory = container.GetInventory(0);
                if (inventory == null) continue;
                foreach (MyPhysicalInventoryItem item in inventory.GetItems())
                {
                    if (item.Content == null) continue;
                    MyDefinitionId id = item.Content.GetId();
                    _cargoScratch.Add(new CargoStack
                    {
                        TypeId = id.TypeId.ToString(), SubtypeId = id.SubtypeName, Units = (long)(double)item.Amount,
                    });
                }
            }
            long value = PlayerCargo.Value(_cargoScratch, prices);
            if (_cargoSamples.Count > 256) _cargoSamples.Clear();
            _cargoSamples[grid.EntityId] = new CargoSample { Value = value, ReadUtc = now };
            return value;
        }

        /// <summary>A fresh reading of a hunted ship for the 5 s pass: this server's own grid when it
        /// stands here, else the latest an agent reported. Null when it is on neither.</summary>
        private PlayerContact? PreyContactOf(long gridId, long pilot)
        {
            if (gridId == 0 || MySession.Static == null) return null;
            var grid = MyEntities.GetEntityById(gridId) as MyCubeGrid;
            if (grid != null && !grid.MarkedForClose && grid.Physics != null)
            {
                double sig;
                if (!_gridSignature.TryGetValue(gridId, out sig)) sig = 0;
                PlayerContact? local = LocalPlayerContact(grid, sig);
                if (local.HasValue) return local;
            }
            DateTime nowUtc = DateTime.UtcNow;
            foreach (KeyValuePair<byte, KeyValuePair<List<NexusPlayerContact>, DateTime>> kv in _agentContacts)
            {
                if (nowUtc - kv.Value.Value > AgentContactsMaxAge || kv.Value.Key == null) continue;
                List<NexusPlayerContact> list = kv.Value.Key;
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null && list[i].Grid == gridId) return AgentContact(kv.Key, list[i]);
            }
            return null;
        }

        /// <summary>An agent's contact under this server's identities: the owner and the pilot are
        /// mapped by Steam id, which every shard shares.</summary>
        private PlayerContact AgentContact(byte home, NexusPlayerContact reported)
        {
            PlayerContact c = reported.ToContact();
            if (!c.IsStatic && c.PilotIdentityId != 0) c.PilotIdentityId = LocalIdentityOfReported(home, c.PilotIdentityId);
            if (!c.IsStatic && c.PilotIdentityId == 0 && c.IdentityId != 0)
            {
                long owner = LocalIdentityOfReported(home, c.IdentityId);
                if (owner != c.IdentityId) c.PilotIdentityId = owner;
            }
            return c;
        }

        /// <summary>The Steam id of an identity this server or an agent knows; 0 when none.</summary>
        private ulong SteamOfIdentity(long identityId)
        {
            if (identityId == 0 || MySession.Static == null) return 0UL;
            ulong steam = MySession.Static.Players.TryGetSteamId(identityId);
            if (steam != 0UL) return steam;
            IList<RemotePlayer> remote = RemotePlayersNow();
            for (int i = 0; i < remote.Count; i++)
                if (remote[i].IdentityId == identityId && remote[i].SteamId != 0UL) return remote[i].SteamId;
            return 0UL;
        }

        /// <summary>The pilots a hunt has hailed or is fighting, by Steam id, for the agents; null for none.</summary>
        private List<NexusHunted> HuntedPilots()
        {
            List<KeyValuePair<long, string>> engaged = _runtime != null ? _runtime.HuntedPilots() : null;
            if (engaged == null) return null;
            List<NexusHunted> list = null;
            for (int i = 0; i < engaged.Count; i++)
            {
                ulong steam = SteamOfIdentity(engaged[i].Key);
                if (steam == 0UL) continue;
                if (list == null) list = new List<NexusHunted>();
                list.Add(new NexusHunted { Steam = steam, By = engaged[i].Value });
            }
            return list;
        }

        /// <summary>The hunter's lead hails the pilot: the toll and how to answer it, as an offer so an
        /// agent the pilot is on captures their next yes or no.</summary>
        private void SendTollHail(FactionState hunter, PendingFleetAction fleet)
        {
            if (hunter == null || _runtime == null) return;
            ulong steam = SteamOfIdentity(fleet.HuntPreyIdentityId);
            if (steam == 0UL) return;
            SpatialNode nearest = TrespassPolicy.NearestOwnedNode(_runtime.World != null ? _runtime.World.Graph : null,
                                                                  hunter.Tag, fleet.HuntPreyLastPosKm);
            MyFaction se = MySession.Static != null && MySession.Static.Factions != null
                ? MySession.Static.Factions.TryGetFactionByTag(hunter.Tag) : null;
            string author = TrespassPolicy.HailAuthor(nearest, se != null ? se.Name : hunter.Tag);
            string text = PlayerHunts.HailText(fleet.HuntTollAsked, _tuning);
            try
            {
                if (QueueRemoteChat(steam, text, "Red", author, true)) return;
                ChatManagerServer chat = Torch.CurrentSession != null && Torch.CurrentSession.Managers != null
                    ? Torch.CurrentSession.Managers.GetManager<ChatManagerServer>() : null;
                if (chat != null) chat.SendMessageAsOther(author, text, VRageMath.Color.Red, steam);
            }
            catch (Exception ex) { Log.Warn(ex, "Toll hail to " + steam + " failed."); }
        }

        /// <summary>The pilot refused the toll, let it run out or could not pay: the reputation charge
        /// a lingering trespasser takes (<see cref="PlayerHunts.RefusalReputation"/>), reason
        /// <c>Hostility</c>. A pilot who fired first is charged by SE's own damage reputation instead.</summary>
        private void ChargeTollRefusal(FactionState hunter, PendingFleetAction fleet, string why)
        {
            if (hunter == null || why == PlayerHunts.RefusedFired) return;
            long identity = fleet.HuntPreyIdentityId;
            int delta = -PlayerHunts.RefusalReputation;
            bool applied = false;
            MyFactionCollection factions = MySession.Static != null ? MySession.Static.Factions : null;
            MyFaction se = factions != null ? factions.TryGetFactionByTag(hunter.Tag) : null;
            if (se != null)
            {
                try
                {
                    applied = factions.AddFactionPlayerReputation(identity, se.FactionId, delta,
                        ReputationChangeReason.Hostility, propagate: false);
                }
                catch (Exception ex) { Log.Warn(ex, "Toll reputation charge to " + identity + " failed."); }
            }
            if (_decisionLog != null)
                _decisionLog.Write("TRESPASS_REP " + hunter.Tag
                                   + " identity=" + identity
                                   + " eid=" + fleet.HuntPreyGridId
                                   + " cause=toll"
                                   + " reason=" + why
                                   + " delta=" + delta
                                   + " applied=" + (applied ? "1" : "0"));
        }

        /// <summary>The chat reader's toll source: the open toll offer to this pilot, if any.</summary>
        private void CollectTollOffers(long identity, List<OpenOffer> into)
        {
            FactionState hunter;
            PendingFleetAction fleet;
            if (_runtime != null && _runtime.FindTollOffer(identity, out hunter, out fleet))
                into.Add(new OpenOffer { NodeId = PlayerHunts.OfferReplyId, Toll = true, MayAnswer = true });
        }

        /// <summary>The pilot's answer to the toll. A yes debits their wallet (SE refuses a shortfall,
        /// which reads as no money); the toll then reaches the hunter's treasury through the ledger, so
        /// the faction wallet mirror pushes it rather than reverting it.</summary>
        private bool AnswerToll(long identity, bool isYes)
        {
            FactionState hunter;
            PendingFleetAction fleet;
            if (_runtime == null || !_runtime.FindTollOffer(identity, out hunter, out fleet)) return false;
            if (!isYes) return _runtime.AnswerToll(identity, false, PlayerHunts.RefusedNo);
            long toll = Math.Max(0, fleet.HuntTollAsked);
            bool debited;
            try { debited = toll == 0 || MyBankingSystem.ChangeBalance(identity, -toll); }
            catch (Exception ex) { Log.Warn(ex, "Toll debit from " + identity + " failed."); debited = false; }
            if (!debited) return _runtime.AnswerToll(identity, false, PlayerHunts.RefusedNoMoney);
            if (_runtime.AnswerToll(identity, true, null)) return true;
            // The offer closed between the read and the booking: give the money back.
            try { MyBankingSystem.ChangeBalance(identity, toll); }
            catch (Exception ex) { Log.Warn(ex, "Toll refund to " + identity + " failed."); }
            return false;
        }
    }
}
