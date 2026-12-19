using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>A weapon or grid near a character when it died: who owns it, how far it was and what
    /// it could shoot at.</summary>
    public struct KillNeighbour
    {
        public long EntityId;
        public string Name;
        public string OwnerTag;
        /// <summary>A simulation-born grid (<see cref="NpcGridNaming.IsSimBornName"/>).</summary>
        public bool SimBorn;
        public double DistanceKm;
        /// <summary>Turrets, turret controllers and fixed guns on the grid.</summary>
        public int Weapons;
        /// <summary>Of those turrets and controllers, how many still target neutrals or friends.</summary>
        public int NonHostileTurrets;
        /// <summary>SE's relation between the grid's owner and the victim, as a turret reads it; null
        /// for an unowned grid.</summary>
        public string Relation;
        /// <summary>The victim's personal reputation with the owner's faction.</summary>
        public int? Reputation;
    }

    /// <summary>
    /// What killed a character, as the host could read it at the moment of death: SE's last damage
    /// record on the character, the entity it names, the relation that entity's owner holds with
    /// the victim, and the armed or Factions-born grids standing near. Formats the
    /// <c>CHARACTER_KILLED</c> line (FAC-687), written once per death of a human or bench phantom.
    /// </summary>
    public sealed class KillReport
    {
        public const int MaxNeighbours = 6;
        public const double NeighbourRadiusKm = 3.0;

        public long Identity;
        public ulong Steam;
        public string Name;
        public bool Phantom;
        public string DamageType;
        public float Damage;
        public double XKm, YKm, ZKm;

        /// <summary>SE's attacker entity id from the last damage record; 0 for none.</summary>
        public long AttackerEntityId;
        /// <summary>What that entity is: block, character, tool, grid, gone (closed since), none,
        /// or the type name of anything else.</summary>
        public string AttackerKind;
        public string AttackerBlock;
        public long AttackerGridId;
        public string AttackerGridName;
        public bool AttackerSimBorn;
        public long AttackerOwner;
        public string AttackerOwnerTag;
        /// <summary>A turret or controller's own targeting: <c>neutrals</c>, <c>friends</c>, both
        /// joined by '+', <c>enemies</c>, or null for anything that is not one.</summary>
        public string AttackerTargets;
        /// <summary>A character attacker that is Factions crew: the hull it serves.</summary>
        public long AttackerCrewHull;
        public bool AttackerHuman;
        /// <summary>SE's <c>MyIDModule.GetRelationPlayerPlayer(owner, victim)</c>, the relation a
        /// turret owned by the attacker reads; null when there is no owner.</summary>
        public string SeenRelation;
        /// <summary>The victim's personal reputation with the attacker's owner faction.</summary>
        public int? Reputation;

        public readonly List<KillNeighbour> Near = new List<KillNeighbour>();

        /// <summary>The nearest <see cref="MaxNeighbours"/>, nearest first.</summary>
        public static List<KillNeighbour> Nearest(IEnumerable<KillNeighbour> all, int max)
        {
            var list = new List<KillNeighbour>(all ?? new KillNeighbour[0]);
            list.Sort((a, b) =>
            {
                int c = a.DistanceKm.CompareTo(b.DistanceKm);
                return c != 0 ? c : a.EntityId.CompareTo(b.EntityId);
            });
            if (list.Count > max) list.RemoveRange(max, list.Count - max);
            return list;
        }

        public string Format()
        {
            var inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder("CHARACTER_KILLED identity=").Append(Identity);
            if (Steam != 0) sb.Append(" steam=").Append(Steam);
            sb.Append(" name=").Append(Quote(Name));
            if (Phantom) sb.Append(" phantom=1");
            sb.Append(" type=").Append(string.IsNullOrEmpty(DamageType) ? "none" : DamageType)
              .Append(" damage=").Append(Damage.ToString("0.#", inv))
              .Append(" km=").Append(XKm.ToString("0.000", inv)).Append(',')
              .Append(YKm.ToString("0.000", inv)).Append(',').Append(ZKm.ToString("0.000", inv));
            sb.Append(" by=").Append(string.IsNullOrEmpty(AttackerKind) ? "none" : AttackerKind);
            if (AttackerEntityId != 0) sb.Append(" attacker=").Append(AttackerEntityId);
            if (!string.IsNullOrEmpty(AttackerBlock)) sb.Append(" block=").Append(AttackerBlock);
            if (AttackerGridId != 0)
            {
                sb.Append(" grid=").Append(AttackerGridId).Append(" grid_name=").Append(Quote(AttackerGridName));
                if (AttackerSimBorn) sb.Append(" sim=1");
            }
            if (AttackerCrewHull != 0) sb.Append(" crew_of=").Append(AttackerCrewHull);
            if (AttackerKind == "character") sb.Append(" human=").Append(AttackerHuman ? 1 : 0);
            if (AttackerOwner != 0)
                sb.Append(" owner=").Append(AttackerOwner).Append(" owner_tag=").Append(string.IsNullOrEmpty(AttackerOwnerTag) ? "-" : AttackerOwnerTag);
            if (!string.IsNullOrEmpty(AttackerTargets)) sb.Append(" targets=").Append(AttackerTargets);
            if (!string.IsNullOrEmpty(SeenRelation)) sb.Append(" relation=").Append(SeenRelation);
            if (Reputation.HasValue) sb.Append(" rep=").Append(Reputation.Value.ToString(inv));
            sb.Append(" near=").Append(Near.Count);
            foreach (KillNeighbour n in Near)
            {
                sb.Append(" [").Append(string.IsNullOrEmpty(n.OwnerTag) ? "-" : n.OwnerTag)
                  .Append(' ').Append(n.EntityId).Append(' ').Append(Quote(n.Name))
                  .Append(' ').Append(n.DistanceKm.ToString("0.00", inv)).Append("km")
                  .Append(" weapons=").Append(n.Weapons);
                if (n.NonHostileTurrets > 0) sb.Append(" nonhostile=").Append(n.NonHostileTurrets);
                if (!string.IsNullOrEmpty(n.Relation)) sb.Append(" rel=").Append(n.Relation);
                if (n.Reputation.HasValue) sb.Append(" rep=").Append(n.Reputation.Value.ToString(inv));
                if (n.SimBorn) sb.Append(" sim=1");
                sb.Append(']');
            }
            return sb.ToString();
        }

        /// <summary>The targeting summary of a turret's flags: which of neutrals and friends it
        /// still shoots, or <c>enemies</c> for neither.</summary>
        public static string Targets(bool neutrals, bool friends)
        {
            if (neutrals && friends) return "neutrals+friends";
            if (neutrals) return "neutrals";
            if (friends) return "friends";
            return "enemies";
        }

        private static string Quote(string s)
        {
            if (string.IsNullOrEmpty(s)) return "\"\"";
            return "\"" + s.Replace("\"", "'").Replace('\n', ' ').Replace('\r', ' ') + "\"";
        }
    }
}
