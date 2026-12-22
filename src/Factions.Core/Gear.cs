using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;

namespace Factions.Core
{
    /// <summary>What kind of harm a damage type is to someone wearing gear.</summary>
    public enum GearDamageClass
    {
        /// <summary>Nothing worn helps: hunger, cold, radiation, suicide.</summary>
        None = 0,
        /// <summary>Falls and collisions.</summary>
        Impact = 1,
        /// <summary>Guns, explosions, tools and bites.</summary>
        Weapon = 2,
        /// <summary>Low pressure and suffocation; the shield alone holds it off.</summary>
        Air = 3,
    }

    public static class GearDamage
    {
        /// <summary>The class of an SE damage type, by its name.</summary>
        public static GearDamageClass ClassOf(string damageType)
        {
            switch (damageType)
            {
                case "Environment": case "Fall": case "Squeez": case "Deformation": case "Destruction":
                    return GearDamageClass.Impact;
                case "Bullet": case "Rocket": case "Explosion": case "Mine": case "Weapon": case "Bolt":
                case "Wolf": case "Spider": case "Grind": case "Drill":
                    return GearDamageClass.Weapon;
                case "LowPressure": case "Asphyxia":
                    return GearDamageClass.Air;
                default:
                    return GearDamageClass.None;
            }
        }
    }

    /// <summary>One kind of gear a station fits. Armor has shares, a shield has a pool.</summary>
    public sealed class GearSpec
    {
        /// <summary>What a player types.</summary>
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>Share of an impact taken away, 0 to 1.</summary>
        public double ImpactShare { get; set; }
        /// <summary>Share of a weapon hit taken away, 0 to 1.</summary>
        public double WeaponShare { get; set; }
        /// <summary>Damage a shield holds before it must recharge; 0 is armor.</summary>
        public double Pool { get; set; }
        public double RechargeDelaySeconds { get; set; }
        public double RechargePerSecond { get; set; }
        /// <summary>Damage it can take away before it needs repair.</summary>
        public double Condition { get; set; }
        /// <summary>Inventory key to count: what the station uses up to fit it.</summary>
        public Dictionary<string, long> Materials { get; set; }

        [JsonIgnore]
        public bool IsShield { get { return Pool > 0; } }
    }

    /// <summary>
    /// What stations fit and what training costs, from <c>gear.json</c> in the data directory: an operator
    /// input read at session start on every server. Absent, the built-in <see cref="Defaults"/> apply.
    /// </summary>
    public sealed class GearCatalogue
    {
        public const string FileName = "gear.json";

        public List<GearSpec> Gear { get; set; }
        /// <summary>Credits for training from nothing to level 1. Each further level costs this times its
        /// number.</summary>
        public double TrainingCredits { get; set; }

        public GearCatalogue() { Gear = new List<GearSpec>(); }

        public GearSpec Find(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            foreach (GearSpec g in Gear)
                if (string.Equals(g.Id, id.Trim(), StringComparison.OrdinalIgnoreCase)) return g;
            return null;
        }

        public static GearCatalogue Defaults()
        {
            var c = new GearCatalogue { TrainingCredits = 250000 };
            c.Gear.Add(new GearSpec
            {
                Id = "light", Name = "light plating", ImpactShare = 0.25, WeaponShare = 0.125, Condition = 250,
                Materials = new Dictionary<string, long> { { "Comp:InteriorPlate", 5 } },
            });
            c.Gear.Add(new GearSpec
            {
                Id = "heavy", Name = "heavy plating", ImpactShare = 0.5, WeaponShare = 0.25, Condition = 1000,
                Materials = new Dictionary<string, long> { { "Comp:SteelPlate", 3 }, { "Comp:MetalGrid", 1 }, { "Comp:BulletproofGlass", 2 } },
            });
            c.Gear.Add(new GearSpec
            {
                Id = "shield", Name = "personal shield", Pool = 50, RechargeDelaySeconds = 10, RechargePerSecond = 5, Condition = 2000,
                Materials = new Dictionary<string, long> { { "Comp:PowerCell", 12 }, { "Comp:Superconductor", 1 } },
            });
            return c;
        }

        /// <summary>Reads a catalogue, dropping each entry that cannot be sold or worn and saying why.</summary>
        public static GearCatalogue Parse(string json, List<string> problems)
        {
            GearCatalogue read = JsonConvert.DeserializeObject<GearCatalogue>(json) ?? new GearCatalogue();
            var kept = new GearCatalogue { TrainingCredits = read.TrainingCredits > 0 ? read.TrainingCredits : Defaults().TrainingCredits };
            foreach (GearSpec g in read.Gear ?? new List<GearSpec>())
            {
                string why = Invalid(g, kept);
                if (why == null) kept.Gear.Add(g);
                else if (problems != null) problems.Add(why);
            }
            return kept;
        }

        private static string Invalid(GearSpec g, GearCatalogue kept)
        {
            if (g == null || string.IsNullOrWhiteSpace(g.Id) || g.Id.Trim().IndexOf(' ') >= 0) return "gear without a one-word Id";
            if (kept.Find(g.Id) != null) return "gear '" + g.Id + "': the Id is already taken";
            if (string.IsNullOrWhiteSpace(g.Name)) return "gear '" + g.Id + "': no Name";
            if (!(g.Condition > 0)) return "gear '" + g.Id + "': Condition must be above 0";
            if (!(g.ImpactShare >= 0 && g.ImpactShare <= 1 && g.WeaponShare >= 0 && g.WeaponShare <= 1))
                return "gear '" + g.Id + "': a share is outside 0 to 1";
            if (!g.IsShield && g.ImpactShare <= 0 && g.WeaponShare <= 0) return "gear '" + g.Id + "': no Pool and no shares";
            if (g.IsShield && !(g.RechargePerSecond > 0)) return "gear '" + g.Id + "': a shield needs RechargePerSecond";
            if (g.Materials == null || g.Materials.Count == 0) return "gear '" + g.Id + "': no Materials";
            foreach (KeyValuePair<string, long> m in g.Materials)
                if (string.IsNullOrWhiteSpace(m.Key) || m.Value <= 0) return "gear '" + g.Id + "': a material needs a key and a positive count";
            return null;
        }

        public string ToJson() { return JsonConvert.SerializeObject(this, Formatting.Indented); }
    }

    /// <summary>What a player wears: at most one armor and one shield, each with the condition it has left.</summary>
    public sealed class WornGear
    {
        public string Armor;
        public double ArmorCondition;
        public string Shield;
        public double ShieldCondition;

        [JsonIgnore]
        public bool Empty { get { return Armor == null && Shield == null; } }

        public WornGear Copy() { return (WornGear)MemberwiseClone(); }

        public bool Wears(GearSpec g)
        {
            return g != null && string.Equals(g.IsShield ? Shield : Armor, g.Id, StringComparison.OrdinalIgnoreCase);
        }

        public double ConditionOf(GearSpec g) { return !Wears(g) ? 0 : g.IsShield ? ShieldCondition : ArmorCondition; }

        /// <summary>Puts <paramref name="g"/> on, new. With <paramref name="ifBetter"/> a different armor
        /// that still works is kept; false when it was.</summary>
        public bool Fit(GearSpec g, bool ifBetter)
        {
            if (g.IsShield)
            {
                if (ifBetter && Shield != null && !Wears(g) && ShieldCondition > 0) return false;
                Shield = g.Id;
                ShieldCondition = g.Condition;
                return true;
            }
            if (ifBetter && Armor != null && !Wears(g) && ArmorCondition > 0) return false;
            Armor = g.Id;
            ArmorCondition = g.Condition;
            return true;
        }

        public void Repair(GearSpec g, double amount)
        {
            if (!Wears(g) || !(amount > 0)) return;
            if (g.IsShield) ShieldCondition = Math.Min(g.Condition, ShieldCondition + amount);
            else ArmorCondition = Math.Min(g.Condition, ArmorCondition + amount);
        }

        public void Wear(double armor, double shield)
        {
            if (armor > 0) ArmorCondition = Math.Max(0, ArmorCondition - armor);
            if (shield > 0) ShieldCondition = Math.Max(0, ShieldCondition - shield);
        }
    }

    /// <summary>
    /// One player's gear at work on the server they are on: takes damage off each hit, shield first, and
    /// keeps the wear until it is reported. The shield's charge lives here only and starts full.
    /// </summary>
    public sealed class GearGuard
    {
        private WornGear _worn = new WornGear();
        private GearSpec _armor;
        private GearSpec _shield;
        private double _charge;
        private DateTime _chargeUtc;
        private DateTime _hitUtc;

        /// <summary>Wear taken since the last <see cref="TakeWear"/>.</summary>
        public double ArmorWear { get; private set; }
        public double ShieldWear { get; private set; }

        public WornGear Worn { get { return _worn; } }
        public bool Any { get { return _armor != null || _shield != null; } }

        /// <summary>Takes over what the ledger says is worn, less the wear it has not heard of.</summary>
        public void Take(WornGear worn, GearCatalogue catalogue)
        {
            GearSpec before = _shield;
            _worn = worn != null ? worn.Copy() : new WornGear();
            _worn.Wear(ArmorWear, ShieldWear);
            _armor = catalogue.Find(_worn.Armor);
            _shield = catalogue.Find(_worn.Shield);
            if (_shield == null) _charge = 0;
            else if (before == null || before.Id != _shield.Id) _charge = _shield.Pool;
        }

        public double Charge(DateTime now)
        {
            if (_shield == null || _worn.ShieldCondition <= 0) return 0;
            DateTime from = _hitUtc.AddSeconds(_shield.RechargeDelaySeconds);
            if (from < _chargeUtc) from = _chargeUtc;
            if (now > from)
            {
                _charge = Math.Min(_shield.Pool, _charge + (now - from).TotalSeconds * _shield.RechargePerSecond);
                _chargeUtc = now;
            }
            return _charge;
        }

        /// <summary>What is left of a hit on a body with <paramref name="health"/>. A hit that kills anyway
        /// wears armor no more than one that just kills. <paramref name="spent"/> is the gear this hit
        /// wore out, and <paramref name="shieldDown"/> says it emptied the shield.</summary>
        public double Absorb(GearDamageClass kind, double amount, double health, DateTime now, out GearSpec spent, out bool shieldDown)
        {
            spent = null;
            shieldDown = false;
            if (kind == GearDamageClass.None || !(amount > 0)) return amount;

            double charge = Charge(now);
            if (_shield != null) _hitUtc = now;
            if (charge > 0)
            {
                double taken = Math.Min(amount, Math.Min(charge, _worn.ShieldCondition));
                _charge -= taken;
                _worn.ShieldCondition -= taken;
                ShieldWear += taken;
                amount -= taken;
                if (_worn.ShieldCondition <= 0) spent = _shield;
                else if (_charge <= 0) shieldDown = true;
            }

            if (_armor == null || _worn.ArmorCondition <= 0 || amount <= 0) return amount;
            double share = kind == GearDamageClass.Impact ? _armor.ImpactShare : kind == GearDamageClass.Weapon ? _armor.WeaponShare : 0;
            double stopped = Math.Min(amount * share, _worn.ArmorCondition);
            if (stopped <= 0) return amount;
            double wear = share < 1 ? Math.Min(stopped, Math.Max(0, health) * share / (1 - share)) : stopped;
            _worn.ArmorCondition -= wear;
            ArmorWear += wear;
            if (_worn.ArmorCondition <= 0) spent = _armor;
            return amount - stopped;
        }

        public bool TakeWear(out double armor, out double shield)
        {
            armor = ArmorWear;
            shield = ShieldWear;
            ArmorWear = 0;
            ShieldWear = 0;
            return armor > 0 || shield > 0;
        }

        public void ReturnWear(double armor, double shield)
        {
            ArmorWear += armor;
            ShieldWear += shield;
        }
    }

    /// <summary>What a gear service costs at one station.</summary>
    public sealed class GearQuote
    {
        public bool Ok;
        /// <summary>Why not, for the player.</summary>
        public string Refusal;
        public readonly Dictionary<string, long> Units = new Dictionary<string, long>(StringComparer.Ordinal);
        public long Credits;
        /// <summary>Training: the minutes it adds.</summary>
        public double Minutes;
        /// <summary>Repair: the condition it gives back.</summary>
        public double Condition;
    }

    /// <summary>The arithmetic of the gear and training services: materials at the station's own prices, and a
    /// training fee that rises with the level.</summary>
    public static class GearDesk
    {
        public static GearQuote Buy(GearSpec g, WornGear worn, IDictionary<string, DockSupplyOffer> offers)
        {
            if (worn != null && worn.Wears(g))
                return Refuse(worn.ConditionOf(g) >= g.Condition ? "Your " + g.Name + " is as good as new."
                                                                 : "You already wear " + g.Name + ". Repair it instead.");
            return Price(g, g.Materials, offers);
        }

        /// <summary>The missing share of a new piece's price. The station uses the same share of the materials,
        /// in whole parts, and at least one of the first listed.</summary>
        public static GearQuote Repair(GearSpec g, WornGear worn, IDictionary<string, DockSupplyOffer> offers)
        {
            double missing = worn != null && worn.Wears(g) ? g.Condition - worn.ConditionOf(g) : 0;
            // Less than one point of damage is not worth a plate.
            if (missing < 1) return Refuse("Your " + g.Name + " needs no repair.");
            var need = new Dictionary<string, long>(StringComparer.Ordinal);
            string first = null;
            foreach (KeyValuePair<string, long> m in g.Materials)
            {
                if (first == null) first = m.Key;
                long units = (long)Math.Round(m.Value * missing / g.Condition, MidpointRounding.AwayFromZero);
                if (units > 0) need[m.Key] = units;
            }
            if (need.Count == 0) need[first] = 1;
            GearQuote q = Price(g, need, offers);
            if (!q.Ok) return q;
            double whole = 0;
            DockSupplyOffer offer;
            foreach (KeyValuePair<string, long> m in g.Materials)
                if (offers.TryGetValue(m.Key, out offer) && offer != null) whole += DockSupply.CreditsFor(m.Key, m.Value, offer.UnitPrice);
            q.Credits = Math.Max(1, (long)Math.Ceiling(whole * missing / g.Condition));
            q.Condition = missing;
            return q;
        }

        public static GearQuote Train(double minutes, FitnessRules rules, GearCatalogue catalogue)
        {
            double add = Math.Min(rules.MinutesPerLevel, rules.MaxMinutes - minutes);
            if (add < 1) return Refuse("Your fitness is already at its best.");
            int toward = rules.LevelOf(minutes) + 1;
            return new GearQuote
            {
                Ok = true,
                Minutes = add,
                Credits = (long)Math.Ceiling(catalogue.TrainingCredits * toward * add / rules.MinutesPerLevel),
            };
        }

        private static GearQuote Refuse(string why) { return new GearQuote { Refusal = why }; }

        private static GearQuote Price(GearSpec g, IDictionary<string, long> need, IDictionary<string, DockSupplyOffer> offers)
        {
            var q = new GearQuote();
            var missing = new List<string>();
            foreach (KeyValuePair<string, long> m in need)
            {
                DockSupplyOffer offer;
                long have = offers != null && offers.TryGetValue(m.Key, out offer) && offer != null && offer.UnitPrice > 0 ? offer.Available : 0;
                if (have < m.Value) { missing.Add(PartText(m.Key, m.Value - Math.Max(0, have))); continue; }
                q.Units[m.Key] = m.Value;
                q.Credits += DockSupply.CreditsFor(m.Key, m.Value, offers[m.Key].UnitPrice);
            }
            if (missing.Count > 0)
            {
                q.Units.Clear();
                q.Credits = 0;
                q.Refusal = "This station is short of parts for " + g.Name + ": " + string.Join(", ", missing.ToArray()) + ".";
                return q;
            }
            q.Ok = true;
            return q;
        }

        /// <summary>"10x interior plate": a count and the key's own words.</summary>
        public static string PartText(string invKey, long count)
        {
            int colon = invKey.IndexOf(':');
            string bare = colon >= 0 ? invKey.Substring(colon + 1) : invKey;
            var sb = new StringBuilder(count.ToString("N0", CultureInfo.InvariantCulture)).Append("x ");
            for (int i = 0; i < bare.Length; i++)
            {
                if (i > 0 && char.IsUpper(bare[i]) && !char.IsUpper(bare[i - 1])) sb.Append(' ');
                sb.Append(char.ToLowerInvariant(bare[i]));
            }
            return sb.ToString();
        }

        public static string Describe(WornGear worn, GearCatalogue catalogue)
        {
            var parts = new List<string>();
            GearSpec armor = worn != null ? catalogue.Find(worn.Armor) : null;
            GearSpec shield = worn != null ? catalogue.Find(worn.Shield) : null;
            if (armor != null) parts.Add(ConditionText(armor, worn.ArmorCondition));
            if (shield != null) parts.Add(ConditionText(shield, worn.ShieldCondition));
            return parts.Count == 0 ? "You wear no gear." : "You wear " + string.Join(" and ", parts.ToArray()) + ".";
        }

        private static string ConditionText(GearSpec g, double condition)
        {
            if (condition <= 0) return g.Name + " (worn out)";
            // Any wear at all reads below 100, and anything left reads above 0.
            double percent = Math.Max(1, Math.Min(condition >= g.Condition ? 100 : 99, Math.Round(condition / g.Condition * 100)));
            return g.Name + " (" + percent.ToString("0", CultureInfo.InvariantCulture) + "%)";
        }
    }
}
