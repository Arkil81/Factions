using System;
using System.Collections.Generic;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using VRageMath;

namespace FactionsUI;

/// <summary>
/// Sizes a <see cref="MyGuiControlTable"/>'s columns from the measured width of their text (UI-23).
/// The only place in the plugin that calls <see cref="MyGuiControlTable.SetCustomColumnWidths"/>;
/// <c>UiContractScanTests</c> fails for any other.
///
/// <para><b>Why measured.</b> SE draws a cell's text at the table's text scale and clips it to the
/// column, without an ellipsis unless the cell asks for one. A width chosen by hand is wrong as soon as
/// the text differs from what its author tried, and the clipped text does not say it is clipped.</para>
///
/// <para><b>What is measured.</b> A column's natural width is its widest text, header (the table
/// style's header font) or cell (its row font), at <see cref="MyGuiControlTable.TextScaleWithLanguage"/>,
/// plus the column's own margins, the cell's margins, a cell icon, or a control's width where the cell
/// holds one. SE's <c>SetCustomColumnWidths</c> takes fractions of the rows area, which is the
/// table's width less its left padding, the scrollbar margins and the scrollbar, the scrollbar counted
/// whether or not it is showing (SE reserves it either way).</para>
///
/// <para><b>How the row width is shared.</b> A pinned column keeps the width it was pinned to. When
/// the natural widths fit, the rest of the row is shared in proportion to them, so the longest text
/// gets most of the room the window has to spare. When they do not fit, the widest columns are cut
/// down to one common width, none below its header (or the minimum its caller set), so the clipping
/// falls on the longest text and a short value such as a time or a status stays whole. If even the
/// headers do not fit, every column is scaled down alike.</para>
///
/// <para><b>Steady while data streams.</b> The natural width of a column only grows during the
/// lifetime of this object, so a refresh that shortens the text does not move the columns; they move
/// only when longer text appears than has been shown. <see cref="Refresh"/> refits only when the rows
/// were rebuilt, which <see cref="TableRows.Changed"/> already limits to a change in content.
/// <see cref="Reset"/> forgets the widths, for a table whose columns change meaning.</para>
/// </summary>
internal sealed class ColumnFit
{
    /// <summary>Added to every measured width: the measure is rounded to whole pixels, and SE clips a
    /// glyph that reaches the column's edge.</summary>
    private const float Slack = 0.003f;

    private readonly MyGuiControlTable _table;
    private readonly Dictionary<int, float> _pinned = new Dictionary<int, float>();
    private readonly Dictionary<int, float> _minimum = new Dictionary<int, float>();
    private float[] _natural = new float[0];

    private bool _dirty = true;
    private int _drawnCount = -1;
    private MyGuiControlTable.Row _drawnFirst;
    private MyGuiControlTable.Row _drawnLast;
    private float _drawnWidth = -1f;
    private int _drawnHeaders = -1;

    internal ColumnFit(MyGuiControlTable table)
    {
        _table = table;
    }

    internal MyGuiControlTable Table => _table;

    /// <summary>Holds <paramref name="column"/> at <paramref name="width"/> (screen-normalised), for a
    /// marker or spacer column whose width does not come from its text.</summary>
    internal ColumnFit Pin(int column, float width)
    {
        _pinned[column] = width;
        _dirty = true;
        return this;
    }

    /// <summary>Never narrows <paramref name="column"/> below <paramref name="width"/>
    /// (screen-normalised) when the row is short of room. Its header is always a floor.</summary>
    internal ColumnFit Minimum(int column, float width)
    {
        _minimum[column] = width;
        _dirty = true;
        return this;
    }

    /// <summary>Forgets the widths shown so far and refits at the next <see cref="Refresh"/>.</summary>
    internal void Reset()
    {
        _natural = new float[0];
        _dirty = true;
    }

    /// <summary>Refits when the rows, the headers or the table's width changed since the last fit.
    /// Cheap when nothing did: a rebuild always replaces the row objects, so comparing the first and
    /// the last row and the count is enough to see one.</summary>
    internal void Refresh()
    {
        if (_table == null) return;
        List<MyGuiControlTable.Row> rows = _table.Rows;
        int count = rows.Count;
        MyGuiControlTable.Row first = count > 0 ? rows[0] : null;
        MyGuiControlTable.Row last = count > 0 ? rows[count - 1] : null;
        int headers = HeaderSignature();
        if (!_dirty && count == _drawnCount && ReferenceEquals(first, _drawnFirst)
            && ReferenceEquals(last, _drawnLast) && _table.Size.X == _drawnWidth && headers == _drawnHeaders)
            return;
        _dirty = false;
        _drawnCount = count;
        _drawnFirst = first;
        _drawnLast = last;
        _drawnWidth = _table.Size.X;
        _drawnHeaders = headers;
        Apply();
    }

    private int HeaderSignature()
    {
        int signature = _table.ColumnsCount;
        List<MyGuiControlTable.ColumnMetaData> columns = _table.Columns;
        for (int i = 0; i < columns.Count; i++)
            signature = signature * 31 + (columns[i].Name != null ? columns[i].Name.Length : 0) + (columns[i].Visible ? 1 : 0);
        return signature;
    }

    private void Apply()
    {
        int n = _table.ColumnsCount;
        if (n <= 0) return;
        List<MyGuiControlTable.ColumnMetaData> columns = _table.Columns;
        if (columns.Count < n) return;

        MyGuiControlTable.StyleDefinition style = MyGuiControlTable.GetVisualStyle(_table.VisualStyle);
        float scrollbar = _table.ScrollBar != null ? _table.ScrollBar.Size.X : 0f;
        float rowsWidth = _table.Size.X - (style.Padding.Left + style.ScrollbarMargin.HorizontalSum + scrollbar);
        if (rowsWidth <= 0f) return;

        if (_natural.Length != n)
        {
            float[] grown = new float[n];
            Array.Copy(_natural, grown, Math.Min(n, _natural.Length));
            _natural = grown;
        }

        float scale = _table.TextScaleWithLanguage;
        float[] floor = new float[n];
        for (int i = 0; i < n; i++)
        {
            MyGuiControlTable.ColumnMetaData column = columns[i];
            float margins = column.Margin.Left + column.Margin.Right + Slack;
            float header = column.Name != null && column.Name.Length > 0
                ? MyGuiManager.MeasureString(style.HeaderFontNormal, column.Name, scale).X + margins
                : margins;
            float minimum;
            floor[i] = _minimum.TryGetValue(i, out minimum) ? Math.Max(header, minimum) : header;
            float widest = Math.Max(floor[i], CellsWidth(i, style.RowFontNormal, scale, column));
            _natural[i] = Math.Max(_natural[i], widest);
        }

        float[] width = new float[n];
        float pinnedSum = 0f, naturalSum = 0f, floorSum = 0f;
        for (int i = 0; i < n; i++)
        {
            if (!columns[i].Visible) continue;
            float pin;
            if (_pinned.TryGetValue(i, out pin)) { width[i] = pin; pinnedSum += pin; continue; }
            naturalSum += _natural[i];
            floorSum += floor[i];
        }

        float room = Math.Max(0f, rowsWidth - pinnedSum);
        if (naturalSum > 0f)
        {
            if (naturalSum <= room)
            {
                float grow = room / naturalSum;
                for (int i = 0; i < n; i++)
                    if (Flexes(i, columns)) width[i] = _natural[i] * grow;
            }
            else if (floorSum < room)
            {
                float cap = WidestFitting(columns, floor, room);
                for (int i = 0; i < n; i++)
                    if (Flexes(i, columns)) width[i] = Math.Max(floor[i], Math.Min(_natural[i], cap));
            }
            else
            {
                for (int i = 0; i < n; i++)
                    if (Flexes(i, columns)) width[i] = floorSum > 0f ? floor[i] * (room / floorSum) : 0f;
            }
        }

        float[] fractions = new float[n];
        for (int i = 0; i < n; i++) fractions[i] = width[i] / rowsWidth;
        _table.SetCustomColumnWidths(fractions);
    }

    /// <summary>The largest width every flexing column can be capped at, never below its floor, with
    /// the row still fitting in <paramref name="room"/>. Only the columns wider than the cap give up
    /// width, so a short value keeps its text whole and the clipping falls on the longest ones.</summary>
    private float WidestFitting(List<MyGuiControlTable.ColumnMetaData> columns, float[] floor, float room)
    {
        float low = 0f, high = 0f;
        for (int i = 0; i < _natural.Length; i++)
            if (Flexes(i, columns) && _natural[i] > high) high = _natural[i];
        for (int step = 0; step < 32; step++)
        {
            float mid = (low + high) * 0.5f;
            float sum = 0f;
            for (int i = 0; i < _natural.Length; i++)
                if (Flexes(i, columns)) sum += Math.Max(floor[i], Math.Min(_natural[i], mid));
            if (sum > room) high = mid;
            else low = mid;
        }
        return low;
    }

    private bool Flexes(int column, List<MyGuiControlTable.ColumnMetaData> columns)
    {
        return columns[column].Visible && !_pinned.ContainsKey(column);
    }

    /// <summary>The widest cell in <paramref name="index"/>, with its margins: SE offsets the text by
    /// the column's and the cell's left margin (doubled beside an icon) and ends it at the right ones.</summary>
    private float CellsWidth(int index, string font, float scale, MyGuiControlTable.ColumnMetaData column)
    {
        float widest = 0f;
        List<MyGuiControlTable.Row> rows = _table.Rows;
        for (int r = 0; r < rows.Count; r++)
        {
            MyGuiControlTable.Row row = rows[r];
            if (row == null || index >= row.CellCount) continue;
            MyGuiControlTable.Cell cell = row.GetCell(index);
            if (cell == null) continue;
            float w;
            if (cell.Control != null)
            {
                w = cell.Control.Size.X + Slack;
            }
            else
            {
                if (cell.Text == null) continue;
                float left = column.Margin.Left + cell.Margin.Left;
                float icon = 0f;
                if (cell.Icon.HasValue)
                {
                    icon = cell.Icon.Value.SizeGui.X;
                    left *= 2f;
                }
                float text = cell.Text.Length > 0 ? MyGuiManager.MeasureString(font, cell.Text, scale).X : 0f;
                w = left + icon + text + column.Margin.Right + cell.Margin.Right + Slack;
            }
            if (w > widest) widest = w;
        }
        return widest;
    }
}
