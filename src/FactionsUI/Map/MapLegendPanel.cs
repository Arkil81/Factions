using System;
using Factions.Wire;
using Sandbox.Graphics;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Map;

/// <summary>
/// The legend drawn on the map's right edge (FAC-570: MAP-1, MAP-10, HUD-7, HUD-9, HUD-10): every
/// colour, shape, picture, mark and ring the map draws, drawn with the same textures, plus the HUD
/// scanner's own markers and what SIG means.
///
/// <para><b>Drawn, not built from controls.</b> A legend is pictures with a word beside each, and the
/// pictures are composites (a stage shell with the site picture on it, three pips in a row) that no
/// stock control draws. It is laid out by measuring the words, so a row of pairs wraps rather than
/// running off the panel, and the panel's backdrop is sized from the previous frame's layout.</para>
///
/// <para><b>GUI space, not full-client space.</b> The markers on the world use the full client area
/// because they sit over projected positions; the legend sits beside the controls, and
/// <see cref="MyGuiManager.MeasureString(string, string, float)"/> answers in the safe-GUI space, so
/// drawing in that space is what makes the measured layout land where it was measured.</para>
/// </summary>
internal sealed class MapLegendPanel
{
    private const string Font = "Blue";
    private const float TextScale = 0.52f;
    private const float HeadingScale = 0.56f;
    private const float RowHeight = 0.022f;
    private const float HeadingGap = 0.005f;
    private const float IconPixels = 15f;
    private const float PairGap = 0.012f;
    private const float IconTextGap = 0.004f;
    private const float Padding = 0.01f;
    private const float ColumnGap = 0.016f;
    /// <summary>Two columns, so the whole legend fits above the controls hint at 1080p rather than
    /// running off the bottom of the screen.</summary>
    private const float Width = 0.52f;
    private const float Top = -0.47f;
    private const float RightMargin = 0.012f;

    private const string BlankTexture = "Textures\\GUI\\Blank.dds";
    private static readonly Color Backdrop = Palette.LegendBackdrop;
    private static readonly Color HeadingColour = Palette.LegendHeading;
    private static readonly Color TextColour = Palette.LegendText;
    private static readonly Color NoteColour = Palette.LegendNote;
    private static readonly Color SampleColour = Color.White;

    private float _lastHeight;

    /// <summary>The panel's left edge, in the screen's local GUI coordinates, so the screen can keep
    /// its own chrome clear of it.</summary>
    internal static float LeftEdge(Vector2 screenCentre)
    {
        return RightEdge(screenCentre) - Width;
    }

    /// <summary>The screen's own right edge in local GUI coordinates, less a margin: the safe-GUI
    /// rectangle is narrower than a widescreen display, so a constant would either waste the
    /// margin on 16:9 or fall off a 4:3 screen.</summary>
    internal static float RightEdge(Vector2 screenCentre)
    {
        Rectangle gui = MyGuiManager.GetSafeGuiRectangle();
        Rectangle full = MyGuiManager.GetSafeFullscreenRectangle();
        if (gui.Width <= 0) return 0.62f;
        float right = (full.Right - gui.Left) / (float)gui.Width - screenCentre.X;
        return Math.Min(right, 0.66f) - RightMargin;
    }

    public void Draw(Vector2 screenCentre)
    {
        float left = LeftEdge(screenCentre);
        Vector2 origin = screenCentre + new Vector2(left, Top);

        if (_lastHeight > 0f)
        {
            MyGuiManager.DrawSpriteBatch(BlankTexture, origin, new Vector2(Width, _lastHeight), Backdrop,
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP, useFullClientArea: false,
                waitTillLoaded: false, maskTexture: null, rotation: 0f, rotSpeed: 0f, ignoreBounds: true);
        }

        float columnWidth = (Width - 2 * Padding - ColumnGap) * 0.5f;
        float firstLeft = origin.X + Padding;
        float secondLeft = firstLeft + columnWidth + ColumnGap;
        Vector2 icon = MyGuiManager.GetNormalizedSizeFromScreenSize(new Vector2(IconPixels, IconPixels));

        MyGuiManager.DrawString(Font, MapLegend.Title, new Vector2(firstLeft, origin.Y + Padding), HeadingScale,
            HeadingColour, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP, useFullClientArea: false,
            maxTextWidth: float.PositiveInfinity, ignoreBounds: true);
        float columnsTop = origin.Y + Padding + RowHeight;
        var cursor = new Cursor(firstLeft, columnsTop, firstLeft + columnWidth);

        Heading(ref cursor, MapLegend.ColourHeading);
        for (int i = 0; i < MapLegend.Relations.Length; i++)
        {
            MapLegend.Relation r = MapLegend.Relations[i];
            Pair(ref cursor, icon, r.Word, at => DrawStage(at, icon, (byte)WireNodeStage.Settlement, true,
                Palette.RelationColour(r.Value)));
        }
        Break(ref cursor);
        Pair(ref cursor, icon, MapLegend.RememberedNote, at => DrawStage(at, icon,
            (byte)WireNodeStage.Settlement, true, Palette.KnowledgeColour((byte)WireRelation.Enemy, false)), NoteColour);
        Break(ref cursor);

        Heading(ref cursor, MapLegend.StageHeading);
        for (int i = 0; i < MapLegend.Stages.Length; i++)
        {
            MapLegend.Stage s = MapLegend.Stages[i];
            Pair(ref cursor, icon, s.Word, at => DrawStage(at, icon, s.Value, true, SampleColour));
        }
        Break(ref cursor);
        Pair(ref cursor, icon, MapLegend.OutlineNote, at => DrawStage(at, icon,
            (byte)WireNodeStage.Settlement, false, Palette.RelationColour(0)), NoteColour);
        Pair(ref cursor, icon, MapLegend.BlipNote, at => DrawIcon(MapRenderer.ContactBlipTexture(), at, icon,
            Palette.RelationColour(0)), NoteColour);
        Break(ref cursor);

        Heading(ref cursor, MapLegend.SiteHeading);
        for (int i = 0; i < MapLegend.Sites.Length; i++)
        {
            MapLegend.Site site = MapLegend.Sites[i];
            Pair(ref cursor, icon, site.Word, at => DrawIcon(site.Texture, at, icon, SampleColour));
        }
        Break(ref cursor);

        Heading(ref cursor, MapLegend.DefenceHeading);
        for (int i = 0; i < MapLegend.Defences.Length; i++)
        {
            MapLegend.Defence d = MapLegend.Defences[i];
            int pips = MapLegend.DefencePips(d.Band);
            Pair(ref cursor, icon, d.Word, at => DrawMarks(IconStore.Texture("echelon_dot"), pips, at, icon, SampleColour));
        }
        Break(ref cursor);
        Note(ref cursor, MapLegend.DefenceNote);
        Note(ref cursor, MapLegend.StoreNote);

        Break(ref cursor);
        float firstBottom = cursor.Y;
        cursor = new Cursor(secondLeft, columnsTop, secondLeft + columnWidth);

        Heading(ref cursor, MapLegend.FleetHeading);
        for (int i = 0; i < MapLegend.Missions.Length; i++)
        {
            MapLegend.Mission m = MapLegend.Missions[i];
            Pair(ref cursor, icon, m.Word, at => DrawIcon(
                IconStore.Texture(FleetIcons.TextureName(m.Glyph)) ?? MapRenderer.FleetFallbackTexture, at, icon, SampleColour));
        }
        Pair(ref cursor, icon, MapLegend.GridWord, at => DrawIcon(ScannerComponent.GridTexture, at, icon, SampleColour));
        Break(ref cursor);

        float secondCursorY = 0f;
        var second = cursor;
        cursor = new Cursor(firstLeft, firstBottom, firstLeft + columnWidth);
        Heading(ref cursor, MapLegend.HullHeading);
        for (int i = 0; i < MapLegend.HullBands.Length; i++)
        {
            MapLegend.HullBand band = MapLegend.HullBands[i];
            FleetEchelon.Mark mark = FleetEchelon.For(band.Min);
            string art = FleetIcons.TextureName(mark.Glyph);
            Pair(ref cursor, icon, band.Word, at => DrawMarks(art == null ? null : IconStore.Texture(art),
                mark.Count, at, icon, SampleColour));
        }
        Break(ref cursor);

        Break(ref cursor);
        firstBottom = cursor.Y;
        cursor = second;
        Heading(ref cursor, MapLegend.RingHeading);
        for (int i = 0; i < MapLegend.Rings.Length; i++)
        {
            MapLegend.Ring ring = MapLegend.Rings[i];
            Pair(ref cursor, icon, MapLegend.RingWord(ring), at => DrawRing(ring, at, icon));
            Break(ref cursor);
        }
        Note(ref cursor, MapLegend.PoleNote);

        Heading(ref cursor, MapLegend.ScannerHeading);
        for (int i = 0; i < MapLegend.ScannerKinds.Length; i++)
        {
            MapLegend.ScannerKind k = MapLegend.ScannerKinds[i];
            Pair(ref cursor, icon, k.Word, at => DrawIcon(ScannerComponent.KindTexture(k.Kind), at, icon, SampleColour));
        }
        Break(ref cursor);
        for (int i = 0; i < MapLegend.ScannerNotes.Length; i++) Note(ref cursor, MapLegend.ScannerNotes[i]);

        Break(ref cursor);
        secondCursorY = cursor.Y;
        _lastHeight = Math.Max(firstBottom, secondCursorY) - origin.Y + Padding;
    }

    // ---- Layout --------------------------------------------------------------------------------

    private struct Cursor
    {
        public readonly float Left;
        public readonly float Right;
        public float X;
        public float Y;
        /// <summary>Something has been placed on the current row, so the next heading or break has
        /// to start a new one.</summary>
        public bool RowUsed;

        public Cursor(float left, float top, float right)
        {
            Left = left;
            Right = right;
            X = left;
            Y = top;
            RowUsed = false;
        }
    }

    private static void Break(ref Cursor cursor)
    {
        if (!cursor.RowUsed) return;
        cursor.X = cursor.Left;
        cursor.Y += RowHeight;
        cursor.RowUsed = false;
    }

    private static void Heading(ref Cursor cursor, string text)
    {
        Break(ref cursor);
        cursor.Y += HeadingGap;
        MyGuiManager.DrawString(Font, text, new Vector2(cursor.Left, cursor.Y), HeadingScale, HeadingColour,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP, useFullClientArea: false,
            maxTextWidth: float.PositiveInfinity, ignoreBounds: true);
        cursor.Y += RowHeight;
    }

    /// <summary>A line of explanation, wrapped at word boundaries to the column.</summary>
    private static void Note(ref Cursor cursor, string text)
    {
        Break(ref cursor);
        string[] words = text.Split(' ');
        string line = "";
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i].Length == 0) continue;
            string candidate = line.Length == 0 ? words[i] : line + " " + words[i];
            if (line.Length > 0 && MyGuiManager.MeasureString(Font, candidate, TextScale).X > cursor.Right - cursor.Left)
            {
                NoteLine(ref cursor, line);
                line = words[i];
            }
            else
            {
                line = candidate;
            }
        }
        if (line.Length > 0) NoteLine(ref cursor, line);
    }

    private static void NoteLine(ref Cursor cursor, string text)
    {
        MyGuiManager.DrawString(Font, text, new Vector2(cursor.Left, cursor.Y), TextScale, NoteColour,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP, useFullClientArea: false,
            maxTextWidth: float.PositiveInfinity, ignoreBounds: true);
        cursor.Y += RowHeight;
    }

    /// <summary>One picture and its word, on the current row if it fits and on a new one if not.
    /// <paramref name="drawIcon"/> is handed the icon's centre.</summary>
    private static void Pair(ref Cursor cursor, Vector2 icon, string word, Action<Vector2> drawIcon,
                             Color? colour = null)
    {
        float textWidth = MyGuiManager.MeasureString(Font, word, TextScale).X;
        float width = icon.X + IconTextGap + textWidth;
        if (cursor.RowUsed && cursor.X + width > cursor.Right) Break(ref cursor);

        float centreY = cursor.Y + RowHeight * 0.5f;
        drawIcon(new Vector2(cursor.X + icon.X * 0.5f, centreY));
        MyGuiManager.DrawString(Font, word, new Vector2(cursor.X + icon.X + IconTextGap, centreY), TextScale,
            colour ?? TextColour, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER, useFullClientArea: false,
            maxTextWidth: float.PositiveInfinity, ignoreBounds: true);
        cursor.X += width + PairGap;
        cursor.RowUsed = true;
    }

    // ---- Pictures ------------------------------------------------------------------------------

    private static void DrawIcon(string texture, Vector2 centre, Vector2 size, Color colour)
    {
        if (string.IsNullOrEmpty(texture)) return;
        MyGuiManager.DrawSpriteBatch(texture, centre, size, colour,
            MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER, useFullClientArea: false,
            waitTillLoaded: false, maskTexture: null, rotation: 0f, rotSpeed: 0f, ignoreBounds: true);
    }

    /// <summary>A node marker for a stage, the way the renderer composes one: the stage shell in the
    /// relation colour with the ore picture on it. The generic rock stands for every site picture.</summary>
    private static void DrawStage(Vector2 centre, Vector2 size, byte stage, bool identified, Color colour)
    {
        string glyph = MapLegend.Sites[0].Texture;
        float glyphScale, glyphOffset;
        bool glyphDark;
        string shell = MapRenderer.StageShell(stage, identified, out glyphScale, out glyphOffset, out glyphDark);
        if (shell == null)
        {
            DrawIcon(glyph, centre, size, colour);
            return;
        }
        DrawIcon(shell, centre, size, colour);
        Color glyphColour = glyphDark ? new Color(MapRenderer.GlyphOnShell, colour.A / 255f) : colour;
        DrawIcon(glyph, new Vector2(centre.X, centre.Y - size.Y * glyphOffset), size * glyphScale, glyphColour);
    }

    /// <summary>Strength marks in a row, as the renderer spaces them over a marker, centred on the
    /// icon slot. Zero marks draws a small empty frame of nothing, which is the honest picture of a
    /// one-hull fleet.</summary>
    private static void DrawMarks(string texture, int count, Vector2 centre, Vector2 size, Color colour)
    {
        if (texture == null || count <= 0)
        {
            DrawIcon(BlankTexture, centre, size * 0.18f, colour);
            return;
        }
        Vector2 mark = size * 0.55f;
        float spacing = size.X * 0.62f;
        float first = centre.X - spacing * (count - 1) * 0.5f;
        for (int i = 0; i < count; i++)
            DrawIcon(texture, new Vector2(first + spacing * i, centre.Y), mark, colour);
    }

    private static void DrawRing(MapLegend.Ring ring, Vector2 centre, Vector2 size)
    {
        switch (ring)
        {
            case MapLegend.Ring.Selected:
                DrawIcon(MapRenderer.ReticleTexture, centre, size * 1.2f, Color.Yellow);
                return;
            case MapLegend.Ring.Planet:
                DrawIcon(MapRenderer.ReticleTexture, centre, size, MapRenderer.PlanetColour);
                return;
            case MapLegend.Ring.You:
                DrawIcon(MapRenderer.SelfTextureName, centre, size, MapRenderer.SelfColour);
                return;
        }
        // The world rings are billboards and cannot be drawn here; a short bar in the ring's colour
        // carries the one thing that tells them apart.
        DrawIcon(BlankTexture, centre, new Vector2(size.X, size.Y * 0.28f), MapRenderer.RingColour(ring));
    }
}
