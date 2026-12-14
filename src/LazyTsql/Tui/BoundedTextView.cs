using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

// TextView is marked obsolete in favor of tui-cs/Editor; kept until that editor is evaluated.
#pragma warning disable CS0618

namespace LazyTsql.Tui;

/// <summary>
/// A read-only TextView that draws only the rows the viewport actually shows. Terminal.Gui 2.5's TextView draws
/// every line up to the end of the text on each redraw, no matter the height, so a view that keeps growing (such as
/// the messages log) got a little slower with every line added to it, until a redraw took whole seconds — the same
/// issue <see cref="SqlEditor"/> works around for the query editor.
/// </summary>
public sealed class BoundedTextView : TextView
{
    protected override bool OnDrawingContent(DrawContext? context)
    {
        SetAttributeForRole(Enabled ? VisualRole.Editable : VisualRole.Disabled);
        var (right, bottom) = (Viewport.Width, Viewport.Height);
        var row = 0;
        for (var idxRow = Viewport.Y; idxRow < Lines && row < bottom; idxRow++, row++)
        {
            var line = GetLine(idxRow);
            var end = 0;
            Move(0, row);
            foreach (var glyph in EditorLayout.Visible([.. line.Select(cell => cell.Grapheme)], Viewport.X, right, TabWidth))
            {
                var (idxCol, col) = (glyph.Index, glyph.Column);
                if (ReadOnly) OnDrawReadOnlyColor(line, idxCol, idxRow);
                else OnDrawNormalColor(line, idxCol, idxRow);

                // A tab is spaces; a wide glyph cut by the left edge shows as a space, like the base view.
                var text = line[idxCol].Grapheme;
                if (text == "\t" || col < 0)
                {
                    for (var i = Math.Max(col, 0); i < col + glyph.Width && i < right; i++) AddRune(i, row, (System.Text.Rune)' ');
                }
                else
                {
                    AddStr(col, row, text);
                }

                end = col + glyph.Width;
            }

            if (end < right)
            {
                SetAttributeForRole(ReadOnly ? VisualRole.ReadOnly : VisualRole.Editable);
                Blank(Math.Max(end, 0), row, right, row + 1);
            }
        }

        if (row < bottom)
        {
            SetAttributeForRole(ReadOnly ? VisualRole.ReadOnly : VisualRole.Editable);
            Blank(0, row, right, bottom);
        }

        return false;
    }

    private void Blank(int left, int top, int right, int bottom)
    {
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++) AddRune(x, y, (System.Text.Rune)' ');
        }
    }
}
