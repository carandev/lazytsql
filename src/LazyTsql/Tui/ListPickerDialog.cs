using System.Collections.ObjectModel;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace LazyTsql.Tui;

/// <summary>Picks one line out of a short list, such as a saved connection or folder, by index.</summary>
public static class ListPickerDialog
{
    /// <summary>Returns the chosen index, or null when cancelled. <paramref name="items"/> must not be empty.</summary>
    public static int? Show(IApplication app, string title, string acceptLabel, IReadOnlyList<string> items, int selected)
    {
        int? result = null;
        var rows = Math.Clamp(items.Count, 1, 12);
        var dialog = new Dialog
        {
            Title = title,
            Width = Math.Max(30, items.Max(item => item.Length) + 8),
            Height = rows + 8,
            BorderStyle = LineStyle.Rounded,
            Data = KeyContext.ListPicker,
            HotKeySpecifier = Theme.NoHotKey,
        };

        var list = new ListView { X = 1, Y = 1, Width = Dim.Fill(2), Height = rows };
        list.SetSource(new ObservableCollection<string>(items));
        list.SelectedItem = Math.Clamp(selected, 0, items.Count - 1);

        void Accept()
        {
            if (list.SelectedItem is { } index && index >= 0 && index < items.Count)
            {
                result = index;
                app.RequestStop(dialog);
            }
        }

        list.KeyDown += (_, key) =>
        {
            if (key == Key.Enter) Accept();
            else return;
            key.Handled = true;
        };

        var accept = new Button { Text = acceptLabel, IsDefault = true };
        var cancel = new Button { Text = "Cancel" };
        accept.Accepting += (_, e) =>
        {
            e.Handled = true;
            Accept();
        };
        cancel.Accepting += (_, e) =>
        {
            e.Handled = true;
            app.RequestStop(dialog);
        };

        dialog.Add(list);
        dialog.AddButton(cancel);
        dialog.AddButton(accept);
        Theme.StyleDialog(dialog);
        Theme.StyleButtons(cancel, accept);
        dialog.Initialized += (_, _) => list.SetFocus();
        KeySequenceGuard.Run(app, dialog);
        dialog.Dispose();
        return result;
    }
}
