using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LazyTsql.Tui;

public enum SaveQueryScope { Selection, All }

/// <summary>Asks whether to save the selected text or the whole buffer, when there is a selection to choose from.</summary>
public static class SaveQueryDialog
{
    /// <summary>Returns the chosen scope, or null when cancelled.</summary>
    public static SaveQueryScope? Show(IApplication app, int selectionLength)
    {
        SaveQueryScope? result = null;
        var dialog = new Dialog
        {
            Title = "Save query",
            Width = 50,
            Height = 8,
            BorderStyle = LineStyle.Rounded,
            Data = KeyContext.SaveQuery,
            HotKeySpecifier = Theme.NoHotKey,
        };

        var scope = new OptionSelector
        {
            X = 1,
            Y = 1,
            Orientation = Orientation.Vertical,
            TabBehavior = TabBehavior.NoStop,
            Labels = [$"Selection ({selectionLength} chars)", "Whole console"],
            Value = 0,
        };
        dialog.Add(scope);

        var ok = new Button { Text = "Continue", IsDefault = true };
        var cancel = new Button { Text = "Cancel" };
        ok.Accepting += (_, e) =>
        {
            e.Handled = true;
            result = (SaveQueryScope)(scope.Value ?? 0);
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
        dialog.Initialized += (_, _) => scope.SetFocus();
        KeySequenceGuard.Run(app, dialog);
        dialog.Dispose();
        return result;
    }
}
