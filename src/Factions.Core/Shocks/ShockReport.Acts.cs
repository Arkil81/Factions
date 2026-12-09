using System.Collections.Generic;
using System.Text;

namespace Factions.Core
{
    public static partial class ShockReport
    {
        /// <summary><c>SHOCK_ACT id= act= node= from= to=</c>: a node handed over by a secession or a
        /// defector.</summary>
        public static string ActLine(ShockActiveDoc a, string act, string node, string from, string to)
        {
            return "SHOCK_ACT id=" + a.Id.ToString(Inv) + " act=" + act + " node=" + (node ?? "-")
                   + " from=" + (from ?? "-") + " to=" + (to ?? "-");
        }

        /// <summary><c>SHOCK_ACT id= act=settle node=- from= to= trait= offset= value=</c>: a succession's
        /// trait shift made permanent; <c>offset</c> is the faction's whole settled offset on the trait,
        /// <c>value</c> the trait it now resolves to.</summary>
        public static string SettleLine(ShockActiveDoc a, string tag, string trait, double offset, double value)
        {
            return ActLine(a, ShockEngine.SettleAct, null, tag, tag) + " trait=" + trait
                   + " offset=" + offset.ToString("0.000", Inv) + " value=" + value.ToString("0.000", Inv);
        }

        /// <summary><c> act_nodes= act_to=</c> for a secession or a defector, <c> settle_value=</c> for a
        /// succession; empty otherwise.</summary>
        private static string ActText(ShockProjectionDoc p)
        {
            string s = "";
            if (p.ActNodes != null && p.ActNodes.Count > 0) s += " act_nodes=" + string.Join(",", p.ActNodes);
            if (p.ActTo != null) s += " act_to=" + p.ActTo;
            if (p.SettleValue.HasValue) s += " settle_value=" + p.SettleValue.Value.ToString("0.000", Inv);
            return s;
        }

        /// <summary>The settled trait offsets, one faction per line; empty when none.</summary>
        private static string SettledText(ShockEngine e)
        {
            SortedDictionary<string, double[]> settled = e.Modifiers.SettledSnapshot();
            if (settled.Count == 0) return "";
            var sb = new StringBuilder("\nsettled traits:");
            foreach (KeyValuePair<string, double[]> kv in settled)
            {
                sb.Append(' ').Append(kv.Key);
                foreach (PersonalityTrait t in EffectivePersonality.Traits)
                {
                    double v = kv.Value[(int)t];
                    if (v != 0) sb.Append(' ').Append(EffectivePersonality.TraitKey(t)).Append('=').Append(v.ToString("+0.000;-0.000", Inv));
                }
            }
            return sb.ToString();
        }
    }
}
