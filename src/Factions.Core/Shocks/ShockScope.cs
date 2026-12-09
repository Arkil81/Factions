using System;

namespace Factions.Core
{
    /// <summary>What a modifier's scope names. Persisted as its byte value; append-only.</summary>
    public enum ShockScopeKind : byte
    {
        World = 0,
        Faction = 1,
        /// <summary>An ordered pair: <see cref="ShockScope.A"/> toward <see cref="ShockScope.B"/>.</summary>
        FactionPair = 2,
        Item = 3,
        Node = 4,
        Body = 5,
        Zone = 6,
    }

    /// <summary>
    /// Where a modifier applies: the world, a faction, an ordered faction pair, an item key, a node, a
    /// body or a zone. Compared ordinally; a reader asks with the same shape the modifier was set
    /// with.
    /// </summary>
    public struct ShockScope : IEquatable<ShockScope>
    {
        public readonly ShockScopeKind Kind;
        /// <summary>The faction tag, item key, node id, body or zone name; the pair's first tag.
        /// Null for <see cref="ShockScopeKind.World"/>.</summary>
        public readonly string A;
        /// <summary>The pair's second tag; null otherwise.</summary>
        public readonly string B;

        public ShockScope(ShockScopeKind kind, string a, string b)
        {
            Kind = kind;
            A = a;
            B = b;
        }

        public static readonly ShockScope World = new ShockScope(ShockScopeKind.World, null, null);
        public static ShockScope Faction(string tag) { return new ShockScope(ShockScopeKind.Faction, tag, null); }
        public static ShockScope Pair(string from, string toward) { return new ShockScope(ShockScopeKind.FactionPair, from, toward); }
        public static ShockScope Item(string key) { return new ShockScope(ShockScopeKind.Item, key, null); }
        public static ShockScope Node(string id) { return new ShockScope(ShockScopeKind.Node, id, null); }
        /// <summary>A node while <paramref name="owner"/> holds it: the factor lapses when it changes hands.</summary>
        public static ShockScope OwnedNode(string id, string owner) { return new ShockScope(ShockScopeKind.Node, id, owner); }
        public static ShockScope Body(string name) { return new ShockScope(ShockScopeKind.Body, name, null); }
        public static ShockScope Zone(string name) { return new ShockScope(ShockScopeKind.Zone, name, null); }

        public bool Equals(ShockScope other)
        {
            return Kind == other.Kind
                && string.Equals(A, other.A, StringComparison.Ordinal)
                && string.Equals(B, other.B, StringComparison.Ordinal);
        }

        public override bool Equals(object obj) { return obj is ShockScope && Equals((ShockScope)obj); }

        /// <summary>In-process only (a dictionary key); never persisted or rolled on.</summary>
        public override int GetHashCode()
        {
            unchecked
            {
                int h = (int)Kind * 397;
                if (A != null) h ^= A.GetHashCode();
                if (B != null) h = h * 31 + B.GetHashCode();
                return h;
            }
        }

        /// <summary><c>world</c>, <c>faction:IGSL</c>, <c>pair:IGSL&gt;SPRT</c>, <c>item:Ore/Iron</c>; a
        /// second part on another kind follows a slash (<c>faction:IGSL/aggression</c>).</summary>
        public override string ToString()
        {
            switch (Kind)
            {
                case ShockScopeKind.World: return "world";
                case ShockScopeKind.FactionPair: return "pair:" + A + ">" + B;
                default: return Kind.ToString().ToLowerInvariant() + ":" + A + (B != null ? "/" + B : "");
            }
        }
    }
}
