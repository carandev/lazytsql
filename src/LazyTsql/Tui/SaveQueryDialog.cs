using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LazyTsql.Tui;

public enum SaveQueryScope { Selection, LastRun, All }

/// <summary>Asks whether to save the selected text, the script last run or the whole buffer, when there is a choice.</summary>
public static class SaveQueryDialog
{
    /// <summary>
    /// Returns the chosen scope, or null when cancelled. Selection and last run are offered only when given;
    /// <paramref name="allLabel"/> names the whole buffer.
    /// </summary>
    public static SaveQueryScope? Show(IApplication app, int? selectionLength, string? lastRun, string allLabel)
    {
        var choices = Choices(selectionLength, lastRun, allLabel);
        SaveQueryScope? result = null;
        var dialog = new Dialog
        {
            Title = "Save query",
            Width = Math.Clamp(choices.Max(choice => choice.Label.Length) + 10, 50, 80),
            Height = choices.Count + 6,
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
            Labels = [.. choices.Select(choice => choice.Label)],
            Value = 0,
        };
        dialog.Add(scope);

        var ok = new Button { Text = "Continue", IsDefault = true };
        var cancel = new Button { Text = "Cancel" };
        ok.Accepting += (_, e) =>
        {
            e.Handled = true;
            result = choices[scope.Value ?? 0].Scope;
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

    internal static List<(SaveQueryScope Scope, string Label)> Choices(int? selectionLength, string? lastRun, string allLabel)
    {
        var choices = new List<(SaveQueryScope Scope, string Label)>();
        if (selectionLength is { } length) choices.Add((SaveQueryScope.Selection, $"Selection ({length} chars)"));
        if (lastRun is not null) choices.Add((SaveQueryScope.LastRun, $"Last run: {Preview(lastRun)}"));
        choices.Add((SaveQueryScope.All, allLabel));
        return choices;
    }

    /// <summary>The script's first non-blank line, shortened to fit one option.</summary>
    private static string Preview(string script)
    {
        var line = script.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;
        return line.Length > 50 ? line[..49] + "…" : line;
    }
}
