using System;
using System.IO;
using System.Text;

namespace Factions.Wire
{
    /// <summary>
    /// Who the viewing player is to the server (FAC-575 part 1). Every surface that spends a
    /// faction's treasury or components, or sets its standing intent, is open only to a registered
    /// player faction's leader (or an admin); every surface that shows a faction's estate needs the
    /// player to be in one. The client used to learn which applied by clicking and being refused.
    /// The byte values are the wire's; a value is never renumbered.
    /// </summary>
    public enum WireViewerRole : byte
    {
        /// <summary>In no SE faction at all.</summary>
        NoFaction = 0,
        /// <summary>In an SE player faction Factions has not registered: it has never held a node.</summary>
        Unregistered = 1,
        /// <summary>In an NPC faction, which a player can never act for.</summary>
        NpcFaction = 2,
        /// <summary>A member of a registered player faction who may read but not command it.</summary>
        Member = 3,
        /// <summary>A leader or founder of a registered player faction, or a server admin in one:
        /// the server's <c>PlayerAuthority.MayCommand</c>.</summary>
        Leader = 4,
    }

    /// <summary>One <see cref="WireMessageKind.ViewerStanding"/>: the role and the faction it is
    /// about. Sent when a client links and again whenever either changes.</summary>
    public struct WireViewerStanding
    {
        public WireViewerRole Role;
        /// <summary>The SE faction's tag, or empty for <see cref="WireViewerRole.NoFaction"/>.</summary>
        public string FactionTag;
        /// <summary>Whether the player leads their SE faction (or is an admin), registered or not. The
        /// role says <see cref="WireViewerRole.Leader"/> only for a registered faction; this is what a
        /// leader of an unregistered one needs to know, since Expand registers it.</summary>
        public bool Leads;

        public bool Equals(WireViewerStanding other)
        {
            return Role == other.Role && Leads == other.Leads
                   && string.Equals(FactionTag ?? "", other.FactionTag ?? "", StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The role rule and the sentences each role is told. In Factions.Wire so the server's
    /// refusals and the client's disabled-button reasons are one text, and so the rule is
    /// unit-tested without SE. C# 7.3, ASCII only.
    /// </summary>
    public static class ViewerText
    {
        /// <summary>
        /// The role of a player, from what the server reads of them. <paramref name="seFactionTag"/>
        /// is their SE faction's tag or null; <paramref name="registered"/> whether Factions knows
        /// that tag, and <paramref name="registeredAsPlayer"/> whether it knows it as a player
        /// faction; <paramref name="sePlayerMade"/> whether SE calls it player-made;
        /// <paramref name="mayCommand"/> the leader-or-admin answer.
        /// </summary>
        public static WireViewerRole Role(string seFactionTag, bool registered, bool registeredAsPlayer,
                                          bool sePlayerMade, bool mayCommand)
        {
            if (string.IsNullOrEmpty(seFactionTag)) return WireViewerRole.NoFaction;
            if (registered && !registeredAsPlayer) return WireViewerRole.NpcFaction;
            if (!registered) return sePlayerMade ? WireViewerRole.Unregistered : WireViewerRole.NpcFaction;
            return mayCommand ? WireViewerRole.Leader : WireViewerRole.Member;
        }

        /// <summary>Why a surface that needs a registered player faction cannot work for this
        /// player, or null when it can (a member or a leader).</summary>
        public static string FactionBlocked(WireViewerRole role, string tag)
        {
            switch (role)
            {
                case WireViewerRole.NoFaction:
                    return "You are not in a faction. Join or found a player faction on the terminal's Factions tab first.";
                case WireViewerRole.Unregistered:
                    return "Your faction " + Tag(tag) + " holds no node yet, so Factions does not track it. "
                           + "It is registered with its first node: Expand, or accept a claim offer.";
                case WireViewerRole.NpcFaction:
                    return Tag(tag) + " is an NPC faction. These controls are for player factions only.";
                default:
                    return null;
            }
        }

        /// <summary>Why this player may not spend or command for their faction, or null when they
        /// may. A member is told who can; everyone else is told what they lack first.</summary>
        public static string CommandBlocked(WireViewerRole role, string tag)
        {
            string blocked = FactionBlocked(role, tag);
            if (blocked != null) return blocked;
            return role == WireViewerRole.Member ? LeaderOnly(tag) : null;
        }

        /// <summary>The sentence a member is refused with, by the server and the client alike.</summary>
        public static string LeaderOnly(string tag)
        {
            return "Only a leader of " + Tag(tag) + " can spend its treasury or components, or change what it is set to spend.";
        }

        /// <summary>Why this player may not create a node with Expand, or null when they may. Expand is
        /// the one purchase open to an unregistered faction, because it registers it; so it asks
        /// whether the player leads their SE faction, not the role.</summary>
        public static string ExpandBlocked(WireViewerRole role, string tag, bool leads)
        {
            if (role == WireViewerRole.NoFaction || role == WireViewerRole.NpcFaction) return FactionBlocked(role, tag);
            return leads ? null : "Only a leader of " + Tag(tag) + " can create a node for it.";
        }

        /// <summary>Why this player may not buy a node from an NPC faction, or null when they may. Open
        /// to an unregistered faction for Expand's reason -- the purchase registers it -- so it asks
        /// whether the player leads their SE faction, not the role.</summary>
        public static string BuyNodeBlocked(WireViewerRole role, string tag, bool leads)
        {
            if (role == WireViewerRole.NoFaction || role == WireViewerRole.NpcFaction) return FactionBlocked(role, tag);
            return leads ? null : "Only a leader of " + Tag(tag) + " can buy a node for it.";
        }

        /// <summary>Short form for a window's idle line: who the player is acting as.</summary>
        public static string ActingAs(WireViewerRole role, string tag)
        {
            switch (role)
            {
                case WireViewerRole.Member: return "Viewing as a member of " + Tag(tag) + "; only a leader can change anything";
                case WireViewerRole.Leader: return "Acting for " + Tag(tag);
                default: return FactionBlocked(role, tag) ?? "";
            }
        }

        private static string Tag(string tag)
        {
            return "[" + (string.IsNullOrEmpty(tag) ? "?" : tag) + "]";
        }
    }

    public static partial class FactionsWire
    {
        public static byte[] WriteViewerStanding(WireViewerStanding standing)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.ViewerStanding);
                w.Write((byte)standing.Role);
                w.Write(standing.FactionTag ?? "");
                w.Write(standing.Leads);
                return ms.ToArray();
            }
        }

        public static bool TryReadViewerStanding(byte[] data, out WireViewerStanding standing)
        {
            standing = default(WireViewerStanding);
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.ViewerStanding) return false;
                    byte role = r.ReadByte();
                    if (role > (byte)WireViewerRole.Leader) return false;
                    standing.Role = (WireViewerRole)role;
                    standing.FactionTag = r.ReadString();
                    standing.Leads = r.ReadBoolean();
                    return true;
                }
            }
            catch { return false; }
        }
    }
}
