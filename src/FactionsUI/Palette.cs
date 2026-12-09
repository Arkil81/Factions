using VRageMath;

namespace FactionsUI;

/// <summary>Every colour FactionsUI draws with (UI contract, UI-24 and UI-25). A surface takes a
/// colour from here by what it means; a colour literal anywhere else in the client fails
/// <c>UiContractScanTests</c>. Ownership colours are first, so the scanner HUD and the map answer
/// "whose is it" the same way.</summary>
internal static class Palette
{
    /// <summary>Colour carries ownership, never kind — the icon carries kind. Keeping the two
    /// axes independent is what lets a glance answer "whose is it" and "what is it" separately.</summary>
    public static Color RelationColour(byte relation)
    {
        switch (relation)
        {
            case 1: return new Color(90, 160, 255);    // Own
            case 2: return Color.White;                // Neutral
            case 3: return new Color(230, 60, 60);     // Enemy
            case 4: return new Color(80, 210, 100);    // Friendly
            default: return Color.Gray;                // Unknown / claimable
        }
    }

    /// <summary>Relation colour, dimmed when the node is remembered rather than currently detected.
    ///
    /// <para>Dimming rather than recolouring is deliberate: a remembered node's *identity* is still
    /// trustworthy -- position and kind cannot go stale for something that does not move -- so it
    /// should read as the same node seen less clearly, not as a different category. What may be
    /// stale is who holds it, which is exactly what a washed-out version of the relation colour
    /// communicates.</para></summary>
    public static Color KnowledgeColour(byte relation, bool detected)
    {
        Color live = RelationColour(relation);
        if (detected) return live;
        // Toward grey rather than toward black: a darkened colour reads as a different faction on a
        // black starfield, while a desaturated one reads as the same one, unclear.
        const float Keep = 0.45f;
        byte grey = 70;
        return new Color(
            (byte)(live.R * Keep + grey * (1f - Keep)),
            (byte)(live.G * Keep + grey * (1f - Keep)),
            (byte)(live.B * Keep + grey * (1f - Keep)),
            (byte)190);
    }

    // ---- State, in a window: text on SE's dark panel ------------------------------------------

    /// <summary>Met, produced, gained.</summary>
    public static readonly Color Good = new Color(46, 204, 113);

    /// <summary>Used up, consumed.</summary>
    public static readonly Color UsedUp = new Color(231, 76, 60);

    /// <summary>Short of what is needed, or nothing on offer: the row wants the player's attention.</summary>
    public static readonly Color Attention = new Color(255, 120, 100);

    /// <summary>Secondary text: a caption under a value, a note beside it.</summary>
    public static readonly Color Muted = new Color(150, 160, 170);

    /// <summary>A separator rule between sections of a window.</summary>
    public static readonly Color Rule = new Color(77, 99, 113);

    /// <summary>Bank sales: an item the bank may never buy.</summary>
    public static readonly Color BankDontSell = new Color(240, 120, 60);

    /// <summary>Bank sales: an item sold only above a target.</summary>
    public static readonly Color BankTarget = new Color(240, 190, 60);

    /// <summary>Events tab: a news broadcast's row. Distinct from the white event rows and from the
    /// warm reds of anything wanting attention.</summary>
    public static readonly Color NewsRow = new Color(120, 205, 235);

    /// <summary>Hull picker: a hull that could not leave the yard it would be built at.</summary>
    public static readonly Color HullCannotLeave = new Color(230, 90, 60);

    // ---- State, on the HUD: text over the game world -------------------------------------------

    public static readonly Color HudReady = new Color(110, 255, 140);
    public static readonly Color HudDanger = new Color(255, 90, 80);
    public static readonly Color HudPending = new Color(235, 190, 90);
    public static readonly Color HudInfo = new Color(210, 210, 210);

    /// <summary>The line under a status heading.</summary>
    public static readonly Color HudDetail = new Color(195, 195, 195);

    /// <summary>The Expand readout while the server has not answered.</summary>
    public static readonly Color HudWaiting = new Color(200, 200, 200);

    /// <summary>The SIG readout's two ends; its middle steps are <see cref="HudInfo"/> and
    /// <see cref="HudPending"/>.</summary>
    public static readonly Color SigQuiet = new Color(120, 200, 120);
    public static readonly Color SigLitUp = new Color(235, 110, 90);

    /// <summary>A radio line's speaker name on the scanner.</summary>
    public static readonly Color Speaker = new Color(110, 170, 255);

    // ---- Ground an Expand could claim: the map's keep-out ring and the readout describing it ---

    /// <summary>Saturated, not tinted: both draw over the real world, from near-black space to a lit
    /// planet, and a muted colour holds against neither end.</summary>
    public static readonly Color GroundClear = new Color(110, 255, 140);
    public static readonly Color GroundOccupied = new Color(255, 64, 64);

    // ---- Map marks ------------------------------------------------------------------------------

    public static readonly Color MapBody = new Color(170, 195, 215);
    public static readonly Color MapSelf = new Color(120, 255, 140);

    /// <summary>A glyph drawn dark on a light shell.</summary>
    public static readonly Color MapGlyphOnShell = new Color(12, 12, 16);

    public static readonly Color MapAlarmAttack = new Color(255, 107, 74);
    public static readonly Color MapAlarmBreach = new Color(255, 45, 45);
    public static readonly Color MapDefenceHold = new Color(185, 125, 255);
    public static readonly Color MapUnprotected = new Color(255, 190, 70);

    public static readonly Color LegendBackdrop = new Color(0, 0, 0, 165);

    /// <summary>The store Ships window's side panels: dark enough to read text over, thin enough
    /// that the hull rendered behind the window still shows between them.</summary>
    public static readonly Color ShowroomBackdrop = new Color(0, 0, 0, 184);
    public static readonly Color LegendHeading = new Color(200, 215, 230);
    public static readonly Color LegendText = new Color(225, 230, 235);
    public static readonly Color LegendNote = new Color(170, 180, 190);
}
