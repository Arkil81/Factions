using System;
using Factions.Core;
using Sandbox.Game.GameSystems;
using VRage.Game.ModAPI;
using VRage.Utils;

namespace Factions
{
    /// <summary>
    /// Reads each hit before and after the damage handlers registered at SE's default priority, so
    /// an after-damage consumer can tell fire an energy shield absorbed from fire that never landed
    /// (<see cref="AbsorbedFire"/>). NE Shields zeroes absorbed hits at priority 0; every mod handler
    /// in the world sits at 0 or above, and Factions' own at 1000, so the raw read at
    /// <see cref="RawPriority"/> precedes them all and the settled read at <see cref="SettledPriority"/>
    /// follows the shield and precedes Factions. One hit is held at a time, per thread: SE raises the
    /// before and after handlers of one hit back to back, and a hit whose after-read does not match the
    /// held one (target, attacker, type) reads as nothing absorbed.
    /// </summary>
    internal static class ShieldAbsorption
    {
        internal const int RawPriority = -10000;
        internal const int SettledPriority = 1;

        [ThreadStatic] private static object _target;
        [ThreadStatic] private static long _attacker;
        [ThreadStatic] private static MyStringHash _type;
        [ThreadStatic] private static float _raw;
        [ThreadStatic] private static float _absorbed;

        private static MyDamageSystem _system;

        /// <summary>Registers both reads with the session's damage system once; a later session's
        /// system is registered again. <c>MyDamageSystem.Static</c> is null until the session loads.</summary>
        internal static void Ensure()
        {
            MyDamageSystem system = MyDamageSystem.Static;
            if (system == null || ReferenceEquals(system, _system)) return;
            system.RegisterBeforeDamageHandler(RawPriority, OnRaw);
            system.RegisterBeforeDamageHandler(SettledPriority, OnSettled);
            _system = system;
        }

        /// <summary>What the shield absorbed of the hit an after-damage handler is reading; 0 when
        /// nothing was, or the hit is not the one held.</summary>
        internal static float Of(object target, MyDamageInformation info)
        {
            if (target == null || !ReferenceEquals(target, _target)
                || info.AttackerId != _attacker || info.Type != _type) return 0f;
            return _absorbed;
        }

        private static void OnRaw(object target, ref MyDamageInformation info)
        {
            _target = target;
            _attacker = info.AttackerId;
            _type = info.Type;
            _raw = info.Amount;
            _absorbed = 0f;
        }

        private static void OnSettled(object target, ref MyDamageInformation info)
        {
            try
            {
                if (!ReferenceEquals(target, _target) || info.AttackerId != _attacker || info.Type != _type)
                {
                    _target = null;
                    return;
                }
                _absorbed = (float)AbsorbedFire.Of(_raw, info.Amount, info.AttackerId, info.Type.String);
            }
            catch { /* a throwing handler must not break SE's damage pipeline */ }
        }
    }
}
