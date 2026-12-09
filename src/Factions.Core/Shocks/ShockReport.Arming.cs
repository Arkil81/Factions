using System;
using System.Collections.Generic;
using System.Text;

namespace Factions.Core
{
    /// <summary>The mode line and the <c>arm</c>, <c>disarm</c> and <c>cancel</c> answers.</summary>
    public static partial class ShockReport
    {
        /// <summary><c>SHOCK_MODE mode= class= by= discarded=|ended=</c>: an operator mode change.
        /// <c>class</c> is the class armed (<c>modifiers</c>, <c>grants</c>, <c>acts</c>) or <c>all</c>
        /// for a disarm; the count is the dry shocks an arm discarded or the live shocks a disarm ended.</summary>
        public static string ModeLine(string mode, string cls, string by, string countKey, int count)
        {
            return "SHOCK_MODE mode=" + mode + " class=" + cls + " by=" + (string.IsNullOrEmpty(by) ? "-" : by.Replace(' ', '_'))
                   + " " + countKey + "=" + count.ToString(Inv);
        }

        /// <summary>The answer to a successful <c>arm</c>.</summary>
        public static string Armed(ShockEngine e, ShockEffectClass cls, DateTime now, FactionTuning t, int discarded)
        {
            return "shocks: " + ShockEngine.ClassName(cls) + " armed. " + discarded.ToString(Inv)
                   + " dry shock(s) discarded, tension 0, cooldowns from dry shocks of this class lifted; no shock begins before "
                   + now.AddHours(Math.Max(0.0, t != null ? t.ShockMinGapHours : 0)).ToString("yyyy-MM-dd HH:mm", Inv) + " UTC. "
                   + "mode=" + e.Mode + " grants=" + (e.GrantsArmed ? "armed" : "dry") + " acts=" + (e.ActsArmed ? "armed" : "dry") + ".";
        }

        /// <summary>The answer to a successful <c>disarm</c>.</summary>
        public static string Disarmed(int ended)
        {
            return "shocks: disarmed. " + ended.ToString(Inv)
                   + " live shock(s) ended (reason=disarmed); every modifier reads identity. Grants made and acts performed stay.";
        }

        /// <summary>The answer to a successful <c>cancel</c>.</summary>
        public static string Cancelled(ShockCancelResult r, DateTime now)
        {
            var sb = new StringBuilder("shocks: cancelled.");
            if (r.Ended.Count > 0)
            {
                var ids = new List<string>();
                foreach (long id in r.Ended) ids.Add("#" + id.ToString(Inv));
                sb.Append(" Ended now: ").Append(string.Join(", ", ids)).Append('.');
            }
            if (r.Decaying.Count > 0)
            {
                var parts = new List<string>();
                foreach (KeyValuePair<long, DateTime> kv in r.Decaying)
                    parts.Add("#" + kv.Key.ToString(Inv) + " reaches identity in " + NewsReport.Age(kv.Value, now));
                sb.Append(" Decaying: ").Append(string.Join(", ", parts)).Append(". Add 'now' to end at once.");
            }
            return sb.ToString();
        }
    }
}
