using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Armor and shields take their share of a hit and wear by what they took; stations price them
    /// from their own shelves; training is priced by level.</summary>
    public class GearTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        private const ulong Alice = 76561198000000001UL;
        private static readonly GearCatalogue Cat = GearCatalogue.Defaults();
        private static readonly FitnessRules Rules = FitnessRules.From(new FactionTuning());

        private static GearGuard Wearing(params string[] ids)
        {
            var worn = new WornGear();
            foreach (string id in ids) worn.Fit(Cat.Find(id), false);
            var g = new GearGuard();
            g.Take(worn, Cat);
            return g;
        }

        private static double Hit(GearGuard g, GearDamageClass kind, double amount, DateTime at, double health = 100)
        {
            GearSpec spent;
            bool down;
            return g.Absorb(kind, amount, health, at, out spent, out down);
        }

        private static Dictionary<string, DockSupplyOffer> Shelf(long available = 1000, long price = 100)
        {
            var offers = new Dictionary<string, DockSupplyOffer>();
            foreach (GearSpec g in Cat.Gear)
                foreach (string key in g.Materials.Keys) offers[key] = new DockSupplyOffer { Available = available, UnitPrice = price };
            return offers;
        }

        private static NexusFitnessAnswer Ask(FitnessLedger l, NexusFitnessAsk ask)
        {
            bool changed;
            ask.Steam = Alice;
            return FitnessDesk.Answer(ask, l, Rules, Cat, out changed);
        }

        [Theory]
        [InlineData("light", "Environment", 100, 75)]
        [InlineData("light", "Bullet", 100, 87.5)]
        [InlineData("heavy", "Environment", 100, 50)]
        [InlineData("heavy", "Rocket", 100, 75)]
        [InlineData("heavy", "LowPressure", 100, 100)]
        [InlineData("heavy", "Hunger", 100, 100)]
        [InlineData("heavy", "Suicide", 100, 100)]
        public void ArmorTakesItsShareOfWhatItCovers(string id, string type, double hit, double left)
        {
            GearGuard g = Wearing(id);
            Assert.Equal(left, Hit(g, GearDamage.ClassOf(type), hit, T0), 6);
            Assert.Equal(hit - left, g.ArmorWear, 6);
        }

        [Fact]
        public void ArmorStopsWorkingWhenItIsWornOut()
        {
            GearGuard g = Wearing("light");
            GearSpec spent = null;
            bool down;
            int hits = 0;
            while (spent == null && hits < 100) { g.Absorb(GearDamageClass.Impact, 40, 100, T0, out spent, out down); hits++; }
            Assert.Equal(25, hits);
            Assert.Equal("light", spent.Id);
            Assert.Equal(40, Hit(g, GearDamageClass.Impact, 40, T0), 6);
        }

        [Fact]
        public void AHitThatKillsAnywayWearsNoMoreThanOneThatJustKills()
        {
            GearGuard g = Wearing("heavy");
            Assert.Equal(3096, Hit(g, GearDamageClass.Impact, 4096, T0), 6);
            Assert.Equal(100, g.ArmorWear, 6);
        }

        [Fact]
        public void TheShieldGoesFirstAndRefillsAfterAPause()
        {
            GearGuard g = Wearing("light", "shield");
            Assert.Equal(0, Hit(g, GearDamageClass.Weapon, 30, T0), 6);
            Assert.Equal(0, g.ArmorWear, 6);
            // 20 left in the pool; the rest meets the plating.
            Assert.Equal(0.875 * 20, Hit(g, GearDamageClass.Weapon, 40, T0.AddSeconds(9)), 6);
            Assert.Equal(0, g.Charge(T0.AddSeconds(18)), 6);
            Assert.Equal(25, g.Charge(T0.AddSeconds(24)), 6);
            Assert.Equal(50, g.Charge(T0.AddSeconds(600)), 6);
            Assert.Equal(50, g.ShieldWear, 6);
        }

        [Fact]
        public void TheShieldHoldsOffSuffocationButNotHunger()
        {
            GearGuard g = Wearing("shield");
            Assert.Equal(0, Hit(g, GearDamage.ClassOf("Asphyxia"), 5, T0), 6);
            Assert.Equal(5, Hit(g, GearDamage.ClassOf("Hunger"), 5, T0), 6);
        }

        [Fact]
        public void WearIsReportedOnceAndTheLedgerAgrees()
        {
            var l = new FitnessLedger();
            Ask(l, new NexusFitnessAsk { Op = FitnessOp.Fit, Gear = "heavy", Token = 1 });
            var g = new GearGuard();
            g.Take(l.Find(Alice).Gear, Cat);
            Hit(g, GearDamageClass.Impact, 80, T0);
            double armor, shield;
            Assert.True(g.TakeWear(out armor, out shield));
            NexusFitnessAnswer a = Ask(l, new NexusFitnessAsk { Op = FitnessOp.Wear, Condition = armor, ShieldCondition = shield });
            // Damage taken while the report was on its way is not lost.
            Hit(g, GearDamageClass.Impact, 20, T0);
            g.Take(a.Gear, Cat);
            Assert.Equal(960, a.Gear.ArmorCondition, 6);
            Assert.Equal(950, g.Worn.ArmorCondition, 6);
        }

        [Fact]
        public void ARepeatedSaleCountsOnce()
        {
            var l = new FitnessLedger();
            Ask(l, new NexusFitnessAsk { Op = FitnessOp.Train, Minutes = 45, Token = 7 });
            Assert.Equal(45, Ask(l, new NexusFitnessAsk { Op = FitnessOp.Train, Minutes = 45, Token = 7 }).Minutes, 6);
            Assert.Equal(90, Ask(l, new NexusFitnessAsk { Op = FitnessOp.Train, Minutes = 45, Token = 8 }).Minutes, 6);
        }

        [Fact]
        public void AKitsPlatingNeverReplacesBetterThatStillWorks()
        {
            var l = new FitnessLedger();
            var free = new Func<long, NexusFitnessAsk>(n => new NexusFitnessAsk { Op = FitnessOp.Fit, Gear = "light", IfBetter = true, Token = n });
            Assert.Equal("light", Ask(l, free(1)).Gear.Armor);
            Ask(l, new NexusFitnessAsk { Op = FitnessOp.Wear, Condition = 200 });
            Assert.Equal(250, Ask(l, free(2)).Gear.ArmorCondition, 6);
            Ask(l, new NexusFitnessAsk { Op = FitnessOp.Fit, Gear = "heavy", Token = 3 });
            Assert.Equal("heavy", Ask(l, free(4)).Gear.Armor);
            Ask(l, new NexusFitnessAsk { Op = FitnessOp.Wear, Condition = 5000 });
            Assert.Equal("light", Ask(l, free(5)).Gear.Armor);
        }

        [Fact]
        public void GearSurvivesADeathAndTheFile()
        {
            var l = new FitnessLedger();
            Ask(l, new NexusFitnessAsk { Op = FitnessOp.Fit, Gear = "shield", Token = 1 });
            Ask(l, new NexusFitnessAsk { Op = FitnessOp.Death, Food = 1, Token = 2 });
            FitnessLedger read = FitnessLedger.FromJson(l.ToJson());
            Assert.Equal("shield", read.Find(Alice).Gear.Shield);
            NexusFitnessAnswer answer;
            Assert.True(NexusFitnessAnswer.TryDecode(Ask(read, new NexusFitnessAsk { Op = FitnessOp.Arrive }).Encode(), out answer));
            Assert.Equal(2000, answer.Gear.ShieldCondition, 6);
        }

        [Fact]
        public void AStationPricesTheMaterialsAndSaysWhatItLacks()
        {
            GearSpec heavy = Cat.Find("heavy");
            GearQuote q = GearDesk.Buy(heavy, null, Shelf());
            Assert.True(q.Ok);
            Assert.Equal(600, q.Credits);
            Assert.Equal(3, q.Units["Comp:SteelPlate"]);

            Dictionary<string, DockSupplyOffer> thin = Shelf();
            thin["Comp:SteelPlate"].Available = 2;
            thin.Remove("Comp:BulletproofGlass");
            q = GearDesk.Buy(heavy, null, thin);
            Assert.False(q.Ok);
            Assert.Equal(0, q.Credits);
            Assert.Equal("This station is short of parts for heavy plating: 1x steel plate, 2x bulletproof glass.", q.Refusal);
        }

        [Fact]
        public void RepairCostsTheMissingShareAndUsesWholeParts()
        {
            GearSpec heavy = Cat.Find("heavy");
            var worn = new WornGear();
            worn.Fit(heavy, false);
            Assert.False(GearDesk.Repair(heavy, worn, Shelf()).Ok);
            worn.Wear(20, 0);
            GearQuote small = GearDesk.Repair(heavy, worn, Shelf());
            Assert.Equal(1, small.Units["Comp:SteelPlate"]);
            Assert.Equal(12, small.Credits);
            Assert.Equal(20, small.Condition, 6);
            worn.Wear(480, 0);
            GearQuote half = GearDesk.Repair(heavy, worn, Shelf());
            Assert.Equal(2, half.Units["Comp:SteelPlate"]);
            Assert.Equal(300, half.Credits);
            worn.Repair(heavy, half.Condition);
            Assert.Equal(1000, worn.ArmorCondition, 6);
        }

        [Fact]
        public void EachLevelOfTrainingCostsMoreAndTheCapSellsNothing()
        {
            Assert.Equal(250000, GearDesk.Train(0, Rules, Cat).Credits);
            Assert.Equal(1250000, GearDesk.Train(180, Rules, Cat).Credits);
            // The cap, after one death there.
            GearQuote back = GearDesk.Train(202.5, Rules, Cat);
            Assert.Equal(22.5, back.Minutes, 6);
            Assert.Equal(625000, back.Credits);
            Assert.False(GearDesk.Train(225, Rules, Cat).Ok);
        }

        [Fact]
        public void TheCatalogueSurvivesItsFileAndDropsWhatCannotBeWorn()
        {
            var problems = new List<string>();
            GearCatalogue read = GearCatalogue.Parse(Cat.ToJson(), problems);
            Assert.Empty(problems);
            Assert.Equal(3, read.Gear.Count);
            Assert.Equal(0.125, read.Find("LIGHT").WeaponShare, 6);
            read.Find("heavy").Materials.Clear();
            Assert.Null(GearCatalogue.Parse(read.ToJson(), problems).Find("heavy"));
            Assert.Single(problems);
        }

        [Fact]
        public void TheStarterKitCarriesPlatingTheCatalogueKnows()
        {
            KitDefinition starter = KitCatalogue.Parse(KitCatalogue.Defaults().ToJson(), null).Find("starter");
            Assert.NotNull(Cat.Find(starter.Gear));
        }

        [Fact]
        public void PlayersReadWhatTheyWear()
        {
            Assert.Equal("You wear no gear.", GearDesk.Describe(null, Cat));
            GearGuard g = Wearing("light", "shield");
            Hit(g, GearDamageClass.Impact, 60, T0);
            Assert.Equal("You wear light plating (99%) and personal shield (98%).", GearDesk.Describe(g.Worn, Cat));
        }
    }
}
