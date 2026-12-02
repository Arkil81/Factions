using System;
using Factions.Wire;

namespace FactionsUI;

/// <summary>
/// A node's name from a message that carries only its id (FAC-572). A campaign's staging node, a
/// shipyard reply naming a node: the wire sends "N007" because the server does not repeat names it
/// has already sent elsewhere. The client has two caches that hold names -- the faction's own nodes
/// from Assets and every known node from the map -- and this asks both before giving up.
///
/// <para>Falls back to <see cref="UiText.Place"/>, never to the id: an id is a tooltip, not a
/// name.</para>
/// </summary>
internal static class PlaceNames
{
    /// <summary>The display name of <paramref name="nodeId"/>, or "unnamed node".</summary>
    public static string Of(string nodeId)
    {
        return UiText.Place(Find(nodeId), nodeId);
    }

    /// <summary>The display name if either cache holds one, else null.</summary>
    public static string Find(string nodeId)
    {
        if (string.IsNullOrEmpty(nodeId)) return null;
        try
        {
            Assets.AssetsComponent assets = Assets.AssetsComponent.Instance;
            if (assets != null)
                foreach (Assets.AssetsWorld.AssetNode n in assets.World.Nodes)
                    if (string.Equals(n.Id, nodeId, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(n.DisplayName))
                        return n.DisplayName;

            Map.MapComponent map = Map.MapComponent.Instance;
            if (map != null)
                foreach (Map.MapWorld.MapNode n in map.World.Nodes)
                    if (string.Equals(n.Id, nodeId, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrEmpty(n.DisplayName))
                        return n.DisplayName;
        }
        catch (Exception)
        {
            // A cache rebuilt under us mid-enumeration: no name this frame, which reads as
            // "unnamed node" and is right on the next refresh.
        }
        return null;
    }

    /// <summary>
    /// Replaces each node id in a server sentence with the node's name where the client knows it:
    /// "Queued at N007." -> "Queued at Kessler Yard." For replies whose text the client cannot
    /// rebuild from fields. An id the caches do not know is left as it is.
    /// </summary>
    public static string InText(string text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var sb = new System.Text.StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == 'N' && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                && i + 1 < text.Length && char.IsDigit(text[i + 1]))
            {
                int j = i + 1;
                while (j < text.Length && char.IsDigit(text[j])) j++;
                if (j == text.Length || !char.IsLetterOrDigit(text[j]))
                {
                    string id = text.Substring(i, j - i);
                    string name = Find(id);
                    sb.Append(name ?? id);
                    i = j;
                    continue;
                }
            }
            sb.Append(text[i]);
            i++;
        }
        return sb.ToString();
    }
}
