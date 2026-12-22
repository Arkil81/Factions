using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Core;
using Factions.Wire;
using NLog;
using Sandbox.Game.GameSystems.BankingAndCurrency;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Plating, personal shields, their repair, and fitness training, sold at a station
    /// (docs/character-fitness.md). The materials leave the station's stock at its own prices and its
    /// owner is paid, through the same settlement as Refuel and Rearm; training uses no materials and
    /// its fee leaves circulation. What was bought goes to <see cref="FitnessService"/>.
    ///
    /// <para>Sold by chat command and in the Services Terminal's Gear window. Either way the player sees a
    /// price first and is never charged more than it: a price that rose since is shown again.</para>
    /// </summary>
    internal sealed class GearService
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);
        private static readonly TimeSpan QuoteStands = TimeSpan.FromMinutes(2);

        private readonly Func<TerminalWorld> _world;
        private readonly Func<StationStoreManager> _store;
        private readonly Func<FactionTuning> _tuning;
        private readonly FitnessService _fitness;

        private sealed class Quoted
        {
            public string What;
            public long Credits;
            public DateTime Utc;
        }

        private readonly Dictionary<ulong, Quoted> _quotes = new Dictionary<ulong, Quoted>();

        internal GearService(Func<TerminalWorld> world, Func<StationStoreManager> store, Func<FactionTuning> tuning, FitnessService fitness)
        {
            _world = world;
            _store = store;
            _tuning = tuning;
            _fitness = fitness;
        }

        /// <summary>Everything a request at a station needs.</summary>
        private sealed class Visit
        {
            public ulong Steam;
            public TerminalContext At;
            public StationStoreManager Store;
            public Dictionary<string, DockSupplyOffer> Offers;
            public double Minutes;
            public WornGear Worn;
            public long Balance;
        }

        /// <summary>One thing for sale to one player: its price or why not, and what it hands over.</summary>
        private sealed class Sale
        {
            /// <summary>The row's id and, after "!factions gear" or as "!factions train", its command.</summary>
            public string Id;
            public string Name;
            public string Effect;
            public string About;
            public string Done;
            /// <summary>The settlement's service name.</summary>
            public string Service;
            public GearQuote Quote;
            public readonly List<NexusFitnessAsk> Orders = new List<NexusFitnessAsk>();

            public string Command { get { return Id == TrainId ? "!factions train" : "!factions gear " + Id; } }
        }

        private const string RepairId = "repair";
        private const string TrainId = "train";
        private const string BuyPrefix = "buy ";

        private bool TryVisit(ulong steam, TerminalContext at, out Visit v, out string refusal)
        {
            v = null;
            StationStoreManager store = _store();
            double minutes;
            WornGear worn;
            if (store == null) { refusal = "Factions is not ready on this server."; return false; }
            if (!_fitness.TryRead(steam, out minutes, out worn, out refusal)) return false;
            v = new Visit
            {
                Steam = steam, At = at, Store = store, Minutes = minutes, Worn = worn,
                Offers = DockSupplyManager.OffersFor(store, at, DockSupplyManager.OffersMultiplier(at), new Dictionary<string, long>()),
                Balance = ServicesTerminalHelpers.BalanceOf(at.IdentityId),
            };
            return true;
        }

        // ---------------------------------------------------------------- what is for sale

        private List<Sale> SalesFor(Visit v)
        {
            var sales = new List<Sale>();
            foreach (GearSpec g in _fitness.Gear.Gear) sales.Add(Buy(v, g));
            sales.Add(Repair(v));
            sales.Add(Train(v));
            return sales;
        }

        private Sale Buy(Visit v, GearSpec g)
        {
            GearSpec replaced = _fitness.Gear.Find(g.IsShield ? v.Worn.Shield : v.Worn.Armor);
            var s = new Sale
            {
                Id = BuyPrefix + g.Id, Name = Capital(g.Name), Effect = Capital(Effect(g)), Service = "gear",
                Quote = GearDesk.Buy(g, v.Worn, v.Offers), Done = "Fitted " + g.Name,
            };
            s.About = s.Name + ": " + Effect(g) + "." + (replaced != null ? " It replaces your " + replaced.Name + "." : "");
            s.Orders.Add(new NexusFitnessAsk { Op = FitnessOp.Fit, Gear = g.Id });
            return s;
        }

        /// <summary>Everything worn that needs it, in one price.</summary>
        private Sale Repair(Visit v)
        {
            var s = new Sale { Id = RepairId, Name = "Repair", Effect = "Makes the gear you wear as good as new", Service = "gear", Quote = new GearQuote() };
            var names = new List<string>();
            var refusals = new List<string>();
            foreach (string id in new[] { v.Worn.Armor, v.Worn.Shield })
            {
                GearSpec g = _fitness.Gear.Find(id);
                if (g == null) continue;
                GearQuote q = GearDesk.Repair(g, v.Worn, v.Offers);
                if (!q.Ok) { refusals.Add(q.Refusal); continue; }
                names.Add(g.Name);
                s.Quote.Ok = true;
                s.Quote.Credits += q.Credits;
                foreach (KeyValuePair<string, long> u in q.Units)
                {
                    long had;
                    s.Quote.Units.TryGetValue(u.Key, out had);
                    s.Quote.Units[u.Key] = had + u.Value;
                }
                s.Orders.Add(new NexusFitnessAsk { Op = FitnessOp.Repair, Gear = g.Id, Condition = q.Condition });
            }
            string what = string.Join(" and ", names.ToArray());
            s.About = "Repair " + what + ".";
            s.Done = "Repaired " + what;
            if (!s.Quote.Ok) s.Quote.Refusal = refusals.Count > 0 ? string.Join(" ", refusals.ToArray()) : "You wear nothing to repair.";
            return s;
        }

        private Sale Train(Visit v)
        {
            FitnessRules rules = FitnessRules.From(_tuning());
            GearQuote q = GearDesk.Train(v.Minutes, rules, _fitness.Gear);
            string gain = "+" + N(q.Minutes) + " min of fitness, to level " + rules.LevelOf(rules.ClampMinutes(v.Minutes + q.Minutes)) + " of " + FitnessRules.MaxLevel;
            var s = new Sale
            {
                Id = TrainId, Name = "Training", Effect = q.Ok ? gain : "Raises your fitness", Service = "training", Quote = q,
                About = "Training: " + gain + ".", Done = "Trained " + N(q.Minutes) + " min",
            };
            s.Orders.Add(new NexusFitnessAsk { Op = FitnessOp.Train, Minutes = q.Minutes });
            return s;
        }

        /// <summary>Charges a quoted sale, books it and hands it over. Null when done; otherwise why nothing
        /// was charged.</summary>
        private string Charge(Visit v, Sale s)
        {
            GearQuote q = s.Quote;
            if (v.Balance < q.Credits || !MyBankingSystem.ChangeBalance(v.At.IdentityId, -q.Credits))
                return "That costs " + Cr(q.Credits) + " and you have " + Cr(v.Balance) + ". Nothing was charged.";
            try { v.Store.HandleDockSupplySettled(v.At.Node, v.At.IdentityId, s.Service, q.Units, q.Credits); }
            catch (Exception ex) { Log.Error(ex, "Booking " + s.Service + " for " + v.Steam + " at " + v.At.Node.Id + " failed; the player paid " + q.Credits + " and gets it."); }
            foreach (NexusFitnessAsk ask in s.Orders) _fitness.Order(v.Steam, ask);
            return null;
        }

        // ---------------------------------------------------------------- chat

        /// <summary><c>!factions gear</c> and <c>!factions train</c>.</summary>
        internal string Run(ulong steam, long identityId, Vector3D? position, string action, string item, string confirm)
        {
            action = (action ?? "").Trim().ToLowerInvariant();
            if (action != "" && action != "buy" && action != RepairId && action != TrainId)
                return "Use !factions gear, !factions gear buy <name>, !factions gear repair or !factions train.";
            // "repair confirm" and "train confirm" name no item.
            bool pay = string.Equals(action == "buy" ? confirm : item, "confirm", StringComparison.OrdinalIgnoreCase);
            if (position == null) return "You need to be alive and at a station for that.";

            Visit v = null;
            TerminalContext at;
            string refusal;
            if (!TerminalAccess.TryAuthoriseNearby(_world(), identityId, position.Value, out at, out refusal) || !TryVisit(steam, at, out v, out refusal))
            {
                double minutes;
                WornGear worn;
                string unused;
                if (action == "" && _fitness.TryRead(steam, out minutes, out worn, out unused))
                    return GearDesk.Describe(worn, _fitness.Gear) + " Stations sell and repair gear. " + refusal;
                return refusal;
            }

            if (action == "") return Listing(v);
            Sale s;
            if (action == "buy")
            {
                GearSpec g = _fitness.Gear.Find(item);
                if (g == null) return "There is no gear called '" + (item ?? "") + "'. !factions gear lists what a station fits.";
                s = Buy(v, g);
            }
            else s = action == RepairId ? Repair(v) : Train(v);
            if (!s.Quote.Ok) return s.Quote.Refusal;

            DateTime now = DateTime.UtcNow;
            string what = s.Id + "@" + v.At.Node.Id;
            Quoted old;
            _quotes.TryGetValue(steam, out old);
            bool stands = old != null && old.What == what && now - old.Utc <= QuoteStands;
            if (pay && stands && s.Quote.Credits <= old.Credits)
            {
                string failed = Charge(v, s);
                if (failed != null) return failed;
                _quotes.Remove(steam);
                return s.Done + " for " + Cr(s.Quote.Credits) + ".";
            }
            _quotes[steam] = new Quoted { What = what, Credits = s.Quote.Credits, Utc = now };
            return (pay && stands ? "The price went up. " : "") + s.About + " Price " + Cr(s.Quote.Credits) + Parts(s.Quote)
                 + " at " + NameOf(v.At.Node) + ". "
                 + (v.Balance < s.Quote.Credits ? "You have " + Cr(v.Balance) + "." : "To pay: " + s.Command + " confirm");
        }

        private string Listing(Visit v)
        {
            var sb = new StringBuilder(GearDesk.Describe(v.Worn, _fitness.Gear));
            sb.Append("\nAt ").Append(NameOf(v.At.Node)).Append(':');
            foreach (Sale s in SalesFor(v))
                sb.Append("\n").Append(s.Command).Append(" - ").Append(s.Effect).Append(". ").Append(s.Quote.Ok ? Cr(s.Quote.Credits) : s.Quote.Refusal);
            return sb.ToString();
        }

        private static string Parts(GearQuote q)
        {
            if (q.Units.Count == 0) return "";
            var parts = new List<string>();
            foreach (KeyValuePair<string, long> u in q.Units) parts.Add(GearDesk.PartText(u.Key, u.Value));
            return " (" + string.Join(", ", parts.ToArray()) + ")";
        }

        // ---------------------------------------------------------------- the Services Terminal

        private UplinkManager _uplink;

        /// <summary>Serves the terminal's Gear window to linked clients.</summary>
        internal void Listen(UplinkManager uplink)
        {
            _uplink = uplink;
            if (uplink != null) uplink.RegisterHandler(WireMessageKind.SuitGearRequest, OnRequest);
        }

        private void OnRequest(ulong steam, byte[] data)
        {
            long terminal, max;
            string id;
            if (!FactionsWire.TryReadSuitGearRequest(data, out terminal, out id, out max))
            {
                Log.Warn("Suit gear request from " + steam + " was unreadable.");
                return;
            }
            if ((_uplink.GrantedFeatures(steam) & WireFeatures.SuitGear) == 0) return;
            WireSuitGearReply reply;
            try { reply = Reply(steam, terminal, id, max); }
            catch (Exception ex)
            {
                Log.Warn(ex, "Suit gear request failed for " + steam + ".");
                reply = new WireSuitGearReply { Message = "The request failed on the server." };
            }
            reply.TerminalEntityId = terminal;
            reply.Message = UiText.GuiReply(reply.Message);
            _uplink.Send(steam, FactionsWire.WriteSuitGearReply(reply));
        }

        private WireSuitGearReply Reply(ulong steam, long terminal, string id, long max)
        {
            TerminalContext at;
            Visit v = null;
            string refusal;
            if (!TerminalAccess.TryAuthoriseCustomer(_world(), steam, terminal, out at, out refusal) || !TryVisit(steam, at, out v, out refusal))
                return new WireSuitGearReply { Message = refusal };

            List<Sale> sales = SalesFor(v);
            if (id.Length > 0)
            {
                Sale s = sales.Find(x => x.Id == id);
                if (s == null) return new WireSuitGearReply { Message = "This station no longer offers that." };
                if (!s.Quote.Ok) return new WireSuitGearReply { Message = s.Quote.Refusal };
                if (s.Quote.Credits > max)
                    return new WireSuitGearReply { Message = "The price went up to " + Cr(s.Quote.Credits) + ". Nothing was charged." };
                string failed = Charge(v, s);
                return failed != null ? new WireSuitGearReply { Message = failed }
                    : new WireSuitGearReply { Ok = true, Message = s.Done + " for " + Cr(s.Quote.Credits) + ".", Balance = ServicesTerminalHelpers.BalanceOf(at.IdentityId) };
            }

            var rows = new WireSuitGearRow[sales.Count];
            for (int i = 0; i < rows.Length; i++)
                rows[i] = new WireSuitGearRow
                {
                    Id = sales[i].Id, Name = sales[i].Name, Effect = sales[i].Effect,
                    Credits = sales[i].Quote.Ok ? sales[i].Quote.Credits : 0, Note = sales[i].Quote.Ok ? "" : sales[i].Quote.Refusal,
                };
            return new WireSuitGearReply { Ok = true, Worn = _fitness.Describe(steam), Station = NameOf(at.Node), Balance = v.Balance, Rows = rows };
        }

        // ---------------------------------------------------------------- words

        private static string Effect(GearSpec g)
        {
            if (g.IsShield)
                return "stops " + N(g.Pool) + " damage of any kind but hunger, cold and radiation, then refills after " + N(g.RechargeDelaySeconds) + " s without a hit";
            return P(g.ImpactShare) + " less damage from falls and collisions, " + P(g.WeaponShare) + " less from weapons";
        }

        private static string NameOf(SpatialNode node) { return string.IsNullOrEmpty(node.DisplayName) ? node.Id : node.DisplayName; }
        private static string Capital(string s) { return char.ToUpperInvariant(s[0]) + s.Substring(1); }
        private static string Cr(long credits) { return credits.ToString("N0", CultureInfo.InvariantCulture) + " credits"; }
        private static string N(double v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }
        private static string P(double share) { return (share * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%"; }
    }
}
