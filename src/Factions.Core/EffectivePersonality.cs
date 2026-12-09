using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>The four 0..1 personality traits a <see cref="ShockChannel.TraitDelta"/> can shift.
    /// Persisted as the lowercase name in a modifier's scope (<see cref="EffectivePersonality.TraitKey"/>).</summary>
    public enum PersonalityTrait : byte
    {
        Xenophobia = 0,
        Mercantilism = 1,
        Aggression = 2,
        Expansionism = 3,
    }

    /// <summary>
    /// The one place a faction's personality is resolved for its decisions (docs/world-shocks.md,
    /// Political, succession): the base profile, with the <see cref="ShockChannel.TraitDelta"/> and
    /// <see cref="ShockChannel.TemperatureDelta"/> offsets in force for the faction added, and the settled
    /// trait offsets a succession left behind (<see cref="WorldModifiers.Settled"/>), which stay whether or
    /// not the modifier class is armed.
    ///
    /// <para><b>Identity.</b> With the world's modifiers reading identity (dry mode, no engine, nothing
    /// active) and no settled offset for the faction, or with every offset for the faction at 0, the base
    /// profile itself is returned, the same object, so a caller computes exactly what it computed before
    /// the resolver existed.</para>
    ///
    /// <para><b>No shared profile is written.</b> Base profiles are shared by reference (the host holds
    /// one per id for every faction of that personality). An offset produces a fresh copy, with
    /// <see cref="Personality.Basis"/> pointing at the base, so resolving a resolved profile again starts
    /// from the base and never adds an offset twice.</para>
    /// </summary>
    public static class EffectivePersonality
    {
        /// <summary>The lowest temperature an offset may leave a profile at; the softmax divides by it.</summary>
        public const double MinTemperature = 0.05;

        /// <summary>Every trait, in enum order.</summary>
        public static readonly PersonalityTrait[] Traits =
        {
            PersonalityTrait.Xenophobia, PersonalityTrait.Mercantilism, PersonalityTrait.Aggression, PersonalityTrait.Expansionism,
        };

        /// <summary><c>xenophobia</c>, <c>mercantilism</c>, <c>aggression</c>, <c>expansionism</c>.</summary>
        public static string TraitKey(PersonalityTrait trait)
        {
            switch (trait)
            {
                case PersonalityTrait.Xenophobia: return "xenophobia";
                case PersonalityTrait.Mercantilism: return "mercantilism";
                case PersonalityTrait.Aggression: return "aggression";
                default: return "expansionism";
            }
        }

        /// <summary>The trait named by <paramref name="key"/> (<see cref="TraitKey"/>, any case).</summary>
        public static bool TryParseTrait(string key, out PersonalityTrait trait)
        {
            foreach (PersonalityTrait t in Traits)
                if (string.Equals(TraitKey(t), key, StringComparison.OrdinalIgnoreCase)) { trait = t; return true; }
            trait = PersonalityTrait.Xenophobia;
            return false;
        }

        /// <summary>The scope a <see cref="ShockChannel.TraitDelta"/> on <paramref name="trait"/> of
        /// <paramref name="tag"/> is laid at: the faction, with the trait's key as the second part.</summary>
        public static ShockScope TraitScope(string tag, PersonalityTrait trait)
        {
            return new ShockScope(ShockScopeKind.Faction, tag, TraitKey(trait));
        }

        /// <summary>The value of <paramref name="trait"/> on <paramref name="p"/>.</summary>
        public static double TraitOf(Personality p, PersonalityTrait trait)
        {
            if (p == null || p.Traits == null) return 0;
            switch (trait)
            {
                case PersonalityTrait.Xenophobia: return p.Traits.Xenophobia;
                case PersonalityTrait.Mercantilism: return p.Traits.Mercantilism;
                case PersonalityTrait.Aggression: return p.Traits.Aggression;
                default: return p.Traits.Expansionism;
            }
        }

        /// <summary>
        /// <paramref name="p"/> as <paramref name="tag"/> holds it now: the base profile (see
        /// <see cref="Personality.Basis"/>) when <paramref name="mods"/> reads identity or every offset for
        /// the faction is 0; otherwise a fresh copy with each trait offset added and clamped to 0..1 and
        /// the temperature offset added, never below <see cref="MinTemperature"/>.
        /// </summary>
        public static Personality Resolve(Personality p, string tag, WorldModifiers mods)
        {
            if (p == null) return null;
            Personality basis = p.Basis ?? p;
            if (tag == null || mods == null || (mods.IsIdentity && !mods.HasSettledFor(tag))) return basis;
            double temp = mods.Factor(ShockChannel.TemperatureDelta, ShockScope.Faction(tag));
            double xeno = Offset(mods, tag, PersonalityTrait.Xenophobia);
            double merc = Offset(mods, tag, PersonalityTrait.Mercantilism);
            double aggr = Offset(mods, tag, PersonalityTrait.Aggression);
            double exp = Offset(mods, tag, PersonalityTrait.Expansionism);
            if (temp == 0 && xeno == 0 && merc == 0 && aggr == 0 && exp == 0) return basis;

            Traits b = basis.Traits ?? new Traits();
            var e = new Personality
            {
                Id = basis.Id,
                Temperature = Math.Max(MinTemperature, basis.Temperature + temp),
                Traits = new Traits
                {
                    Xenophobia = Clamp01(b.Xenophobia + xeno),
                    Mercantilism = Clamp01(b.Mercantilism + merc),
                    Aggression = Clamp01(b.Aggression + aggr),
                    Expansionism = Clamp01(b.Expansionism + exp),
                    Implacable = b.Implacable,
                    HuntsFleets = b.HuntsFleets,
                },
                Basis = basis,
            };
            foreach (Drive d in DriveOrder) e.Weights[d] = basis.Weights[d];
            return e;
        }

        /// <summary><see cref="Resolve(Personality,string,WorldModifiers)"/> of the profile
        /// <see cref="Personalities.Get"/> names.</summary>
        public static Personality Resolve(string personalityId, string tag, WorldModifiers mods)
        {
            return Resolve(Personalities.Get(personalityId), tag, mods);
        }

        /// <summary><see cref="Resolve(Personality,string,WorldModifiers)"/> of <paramref name="st"/>'s
        /// profile in <paramref name="table"/>, falling back to <c>default</c> for an unknown or null id.</summary>
        public static Personality Resolve(IDictionary<string, Personality> table, FactionState st, WorldModifiers mods)
        {
            if (table == null || st == null) return null;
            Personality p;
            if (!table.TryGetValue(st.PersonalityId ?? "default", out p)) p = table["default"];
            return Resolve(p, st.Tag, mods);
        }

        /// <summary>The offset on <paramref name="trait"/> of <paramref name="tag"/>: the temporary
        /// <see cref="ShockChannel.TraitDelta"/> in force plus the settled offset a succession left
        /// (<see cref="WorldModifiers.Settled"/>).</summary>
        private static double Offset(WorldModifiers mods, string tag, PersonalityTrait trait)
        {
            return mods.Factor(ShockChannel.TraitDelta, TraitScope(tag, trait)) + mods.Settled(tag, trait);
        }

        private static readonly Drive[] DriveOrder = { Drive.Security, Drive.Growth, Drive.Wealth, Drive.Rivalry, Drive.Caution };

        private static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    }
}
