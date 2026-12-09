using System;

namespace Factions.Core
{
    /// <summary>Why <see cref="PlayerBuildArgs.Parse"/> refused a command line.</summary>
    public enum PlayerBuildArgsError
    {
        None,
        /// <summary>No design named, or a third word that is not a count.</summary>
        Usage,
        /// <summary>The retired role form: <c>&lt;role&gt; &lt;prefabId&gt;</c> or
        /// <c>&lt;nodeId&gt; &lt;role&gt; &lt;prefabId&gt;</c>.</summary>
        RetiredRole,
        /// <summary>A station id followed by a count, with no design between them.</summary>
        NodeWithoutDesign,
    }

    /// <summary>
    /// The words of <c>!factions station queue build [nodeId] &lt;prefabId&gt; [count]</c>, read into
    /// a node, a design and a count. Pure and SE-free so the ambiguous cases are unit-tested.
    ///
    /// <para><b>The ambiguity, and the rule that settles it.</b> Two words can be
    /// <c>&lt;nodeId&gt; &lt;prefabId&gt;</c> or <c>&lt;prefabId&gt; &lt;count&gt;</c>. A trailing word
    /// is a count when it is all digits <i>and</i> is not a design the faction may build. Node ids
    /// are <c>N</c> plus digits and never all digits, and a design named only in digits is still
    /// read as the design, so no existing command line changes meaning. A station id followed by a
    /// count (<c>N005 7</c>) names no design and is refused with the full shape rather than read as a
    /// design called <c>N005</c>.</para>
    ///
    /// <para>The role form retired with FAC-448 is still refused with the new shape: a role in the
    /// first word of two, or in the first or second word of three, when that word is not itself a
    /// design and the line does not otherwise read as node, design, count.</para>
    /// </summary>
    public struct PlayerBuildArgs
    {
        /// <summary>Null when the caller should resolve the nearest owned Shipyard.</summary>
        public string NodeId;
        public string PrefabId;
        /// <summary>As typed; 0 when no count was given. Clamp with
        /// <see cref="ShipyardManager.ClampBuildCount"/>.</summary>
        public int Count;
        public PlayerBuildArgsError Error;

        /// <param name="isKnownPrefab">Whether a word is a design this faction may build. Null treats
        /// every word as unknown.</param>
        /// <param name="isNode">Whether a word is a station id. Null treats every word as not one.</param>
        public static PlayerBuildArgs Parse(string arg1, string arg2, string arg3,
            Func<string, bool> isKnownPrefab, Func<string, bool> isNode)
        {
            var result = new PlayerBuildArgs();
            if (string.IsNullOrEmpty(arg1))
            {
                result.Error = PlayerBuildArgsError.Usage;
                return result;
            }

            if (arg3 != null)
            {
                int count3;
                if (IsCount(arg3, isKnownPrefab, out count3))
                {
                    if (IsRetiredRole(arg2, isKnownPrefab))
                    {
                        result.Error = PlayerBuildArgsError.RetiredRole;
                        return result;
                    }
                    result.NodeId = arg1;
                    result.PrefabId = arg2;
                    result.Count = count3;
                    return result;
                }
                result.Error = IsRetiredRole(arg1, isKnownPrefab) || IsRetiredRole(arg2, isKnownPrefab)
                    ? PlayerBuildArgsError.RetiredRole
                    : PlayerBuildArgsError.Usage;
                return result;
            }

            if (arg2 != null)
            {
                if (IsRetiredRole(arg1, isKnownPrefab))
                {
                    result.Error = PlayerBuildArgsError.RetiredRole;
                    return result;
                }
                int count2;
                if (IsCount(arg2, isKnownPrefab, out count2))
                {
                    if (isNode != null && isNode(arg1) && !Known(arg1, isKnownPrefab))
                    {
                        result.Error = PlayerBuildArgsError.NodeWithoutDesign;
                        return result;
                    }
                    result.PrefabId = arg1;
                    result.Count = count2;
                    return result;
                }
                result.NodeId = arg1;
                result.PrefabId = arg2;
                return result;
            }

            result.PrefabId = arg1;
            return result;
        }

        /// <summary>All ASCII digits and not a known design. A count too large for an int reads as
        /// <see cref="int.MaxValue"/>; the clamp brings it down to the cap.</summary>
        public static bool IsCount(string word, Func<string, bool> isKnownPrefab, out int count)
        {
            count = 0;
            if (string.IsNullOrEmpty(word)) return false;
            for (int i = 0; i < word.Length; i++)
                if (word[i] < '0' || word[i] > '9') return false;
            if (Known(word, isKnownPrefab)) return false;
            long value;
            count = long.TryParse(word, out value) && value <= int.MaxValue ? (int)value : int.MaxValue;
            return true;
        }

        private static bool IsRetiredRole(string word, Func<string, bool> isKnownPrefab)
        {
            if (string.IsNullOrEmpty(word)) return false;
            if (Array.IndexOf(ShipyardManager.PlayerQueueRoles, word) < 0) return false;
            return !Known(word, isKnownPrefab);
        }

        private static bool Known(string word, Func<string, bool> isKnownPrefab)
        {
            return isKnownPrefab != null && isKnownPrefab(word);
        }
    }
}
