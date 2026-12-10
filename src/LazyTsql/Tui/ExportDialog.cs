using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LazyTsql.Tui;

public enum ExportFormat { Csv, Xlsx, Clipboard }

public enum ExportScope { Current, All }

public readonly record struct ExportOptions(ExportFormat Format, ExportScope Scope);

/// <summary>Asks which format (CSV, Excel, Clipboard) and which result set(s) to export.</summary>
public static class ExportDialog
{
    private const int LabelWidth = 11;

    /// <summary>Returns the chosen options, or null when cancelled.</summary>
    public static ExportOptions? Show(IApplication app, int currentResultIndex, int totalResultSets)
    {
        ExportOptions? result = null;
        var hasMultiple = totalResultSets > 1;
        var dialog = new Dialog
        {
            Title = "Export results",
            Width = 56,
            Height = hasMultiple ? 10 : 8,
            BorderStyle = LineStyle.Rounded,
            Data = KeyContext.Export,
            HotKeySpecifier = Theme.NoHotKey,
        };

        var format = new OptionSelector
        {
            X = LabelWidth,
            Y = 1,
            Orientation = Orientation.Horizontal,
            TabBehavior = TabBehavior.NoStop,
            Labels = ["CSV", "Excel (.xlsx)", "Clipboard"],
            Value = 0,
        };
        dialog.Add(new Label { Text = "Format:", X = 1, Y = 1, HotKeySpecifier = Theme.NoHotKey }, format);

        OptionSelector? scope = null;
        if (hasMultiple)
        {
            scope = new OptionSelector
            {
                X = LabelWidth,
                Y = 3,
                Orientation = Orientation.Horizontal,
                TabBehavior = TabBehavior.NoStop,
                Labels = [$"Current ({currentResultIndex + 1}/{totalResultSets})", $"All ({totalResultSets})"],
                Value = 0,
            };
            dialog.Add(new Label { Text = "Results:", X = 1, Y = 3, HotKeySpecifier = Theme.NoHotKey }, scope);
        }

        var ok = new Button { Text = "Export", IsDefault = true, HotKeySpecifier = Theme.NoHotKey };
        var cancel = new Button { Text = "Cancel", HotKeySpecifier = Theme.NoHotKey };

        format.ValueChanged += (_, e) =>
        {
            ok.Text = e.NewValue == (int)ExportFormat.Clipboard ? "Copy" : "Export";
        };

        ok.Accepting += (_, e) =>
        {
            e.Handled = true;
            var chosenFormat = (ExportFormat)(format.Value ?? 0);
            var chosenScope = scope is null ? ExportScope.Current : (ExportScope)(scope.Value ?? 0);
            result = new ExportOptions(chosenFormat, chosenScope);
            app.RequestStop(dialog);
        };
        cancel.Accepting += (_, e) =>
        {
            e.Handled = true;
            app.RequestStop(dialog);
        };

        dialog.AddButton(cancel);
        dialog.AddButton(ok);
        Theme.StyleDialog(dialog);
        Theme.StyleButtons(cancel, ok);
        dialog.Initialized += (_, _) => format.SetFocus();
        KeySequenceGuard.Run(app, dialog);
        dialog.Dispose();
        return result;
    }
}
