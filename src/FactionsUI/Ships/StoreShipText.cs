using System;
using System.Globalization;
using System.Text;
using Factions.Wire;

namespace FactionsUI.Ships;

/// <summary>
/// The words the store's Ships window shows for an offer. SE-free, so the test suite reads the same
/// text a player does.
/// </summary>
internal static class StoreShipText
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>The details panel for one offer: name, where the design came from, who sells it,
    /// and the numbers a buyer chooses on.</summary>
    internal static string Details(WireStoreShip s)
    {
        var b = new StringBuilder();
        b.Append(!string.IsNullOrEmpty(s.Label) ? s.Label : s.PrefabId ?? "").AppendLine();
        b.Append(Origin(s)).AppendLine();
        if (!string.IsNullOrEmpty(s.Family) && s.Version > 0)
            b.Append("Version ").Append(s.Version.ToString(Invariant)).Append(" of ").Append(s.Family).AppendLine();
        b.AppendLine();

        b.Append("Seller: ").Append(Seller(s)).AppendLine();
        b.Append("Price: ").Append(Factions.Wire.UiText.Credits(s.Price));
        b.Append("    For sale: ").Append(s.Count.ToString(Invariant)).AppendLine();
        b.AppendLine();

        b.Append("Grid: ").Append(string.IsNullOrEmpty(s.GridSize) ? "unknown" : s.GridSize).AppendLine();
        b.Append("PCU: ").Append(s.Pcu.ToString("N0", Invariant));
        b.Append("    Blocks: ").Append(s.Blocks.ToString("N0", Invariant)).AppendLine();
        b.Append("Cargo: ").Append(Cargo(s.CargoLiters)).AppendLine();
        b.Append("Propulsion: ").Append(string.IsNullOrEmpty(s.Propulsion) ? "none known" : s.Propulsion).AppendLine();
        b.Append("Damage: ").Append(s.Dps > 0 ? s.Dps.ToString("N0", Invariant) + " per second" : "unarmed");
        return b.ToString();
    }

    /// <summary>Who made the design, in one line.</summary>
    internal static string Origin(WireStoreShip s)
    {
        switch ((WireDesignOrigin)s.Origin)
        {
            case WireDesignOrigin.BaseGame:
                return "Design: Space Engineers (base game)";
            case WireDesignOrigin.Mod:
                return "Design: from the mod " + (string.IsNullOrEmpty(s.OriginName) ? "(unnamed)" : s.OriginName);
            case WireDesignOrigin.PlayerDesign:
            {
                var b = new StringBuilder("Design: scanned from ");
                b.Append(string.IsNullOrEmpty(s.OriginName) ? "a player's ship" : s.OriginName);
                if (!string.IsNullOrEmpty(s.DesignerFactionTag)) b.Append(" [").Append(s.DesignerFactionTag).Append(']');
                if (s.DesignedUtcTicks > 0)
                {
                    var when = new DateTime(s.DesignedUtcTicks, DateTimeKind.Utc);
                    b.Append(", ").Append(when.ToLocalTime().ToString("yyyy-MM-dd", Invariant));
                }
                return b.ToString();
            }
            default:
                return "Design: origin unknown";
        }
    }

    internal static string Seller(WireStoreShip s)
    {
        bool name = !string.IsNullOrEmpty(s.SellerName);
        bool tag = !string.IsNullOrEmpty(s.SellerTag);
        if (name && tag) return s.SellerName + " [" + s.SellerTag + "]";
        if (name) return s.SellerName;
        if (tag) return "[" + s.SellerTag + "]";
        return "unknown";
    }

    /// <summary>Litres up to ten thousand, then kL or ML: a container ship runs to millions.</summary>
    internal static string Cargo(long liters)
    {
        if (liters <= 0) return "none";
        if (liters < 10000) return liters.ToString("N0", Invariant) + " L";
        if (liters < 10000000) return (liters / 1000.0).ToString("N0", Invariant) + " kL";
        return (liters / 1000000.0).ToString("0.#", Invariant) + " ML";
    }

    internal static string CategoryName(byte category)
    {
        switch ((WireBlockCategory)category)
        {
            case WireBlockCategory.Armor: return "Armor";
            case WireBlockCategory.Thrusters: return "Thrusters";
            case WireBlockCategory.Gyroscopes: return "Gyroscopes";
            case WireBlockCategory.Weapons: return "Weapons";
            case WireBlockCategory.Power: return "Power";
            case WireBlockCategory.Cargo: return "Cargo";
            case WireBlockCategory.Gas: return "Gas: tanks, generators, vents";
            case WireBlockCategory.Production: return "Production";
            case WireBlockCategory.Tools: return "Tools";
            case WireBlockCategory.Control: return "Cockpits and control";
            case WireBlockCategory.Conveyors: return "Conveyors";
            default: return "Other";
        }
    }
}
