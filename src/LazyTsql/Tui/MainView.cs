using System.Collections.ObjectModel;
using LazyTsql.Cli;
using LazyTsql.Core;
using LazyTsql.Core.Completion;
using LazyTsql.Core.Editing;
using LazyTsql.Core.Execution;
using LazyTsql.Core.Schema;
using LazyTsql.Infrastructure;
using LazyTsql.Tui.Vim;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using LazyTsql.Core.Connections;

// TextView is marked obsolete in favor of tui-cs/Editor; kept until that editor is evaluated for SQL highlighting.
#pragma warning disable CS0618

namespace LazyTsql.Tui;

/// <summary>
/// lazygit-style layout: numbered panels on the left (connections, files, schema), editor and results on the right,
/// a message log at the bottom and context key hints in the status bar.
/// </summary>
public sealed class MainView : Runnable
{
    private const int ConnectionsPanel = 0, FilesPanel = 1, SchemaPanel = 2, QueryPanel = 3, ResultsPanel = 4, MessagesPanel = 5;

    private readonly Func<DatabaseProvider, IDatabaseConnector> _connectors;
    private readonly IBacpacTool _bacpac;
    private readonly FileConnectionStore _store;
    private readonly ActivityLog _activity;
    private bool _activityFailed;
    private readonly OperationQueue _operations = new();
    // Live connections by profile name, shared by every tab connected to that profile; a tab only keeps the name.
    private readonly Dictionary<string, Connection> _connections = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<string> _connectionNames = [];
    private readonly FrameView[] _panels;
    private readonly ListView _connectionsList;
    private readonly TreeView<FileNode> _files;
    private readonly TreeView<SchemaNode> _schema;
    private readonly SqlEditor _editor;
    private readonly TableView _results;
    private readonly TextView _messages;
    private readonly Label _hints;

    private IReadOnlyList<ConnectionProfile> _profiles = [];
    private int _maxRows = new QueryOptions().MaxRows;
    private bool _quitConfirmed;
    // Set while result edits are being saved, so the changes being saved cannot change underneath.
    private bool _savingEdits;
    // The queries open in the editor; the editor shows the current one and keeps the others' text here.
    private readonly QueryTabs _tabs;
    // The folders the files panel shows: the saved ones, plus a script's folder for this session only.
    private readonly List<FileNode> _fileRoots = [];
    private readonly FolderStore _folders;
    // Panel sizes from Alt+arrows, kept in the state directory for the next session.
    private readonly string _layoutPath = Path.Combine(StateDirectory.Resolve(Environment.GetEnvironmentVariable), "layout");
    // Whether the editor is in vim mode, kept for the next session: "vim", or anything else for the plain editor.
    private readonly string _editorModePath = Path.Combine(StateDirectory.Resolve(Environment.GetEnvironmentVariable), "editor");
    private PanelLayout _layout = new();
    private readonly SystemClipboard _clipboard = SystemClipboard.Default();
    private readonly PasteRecovery _pasteRecovery = new();
    // Keys held by the paste recovery and given back, replayed one per UI turn so a dialog one opens gets the rest.
    private readonly Queue<Key> _replay = new();
    private readonly HashSet<Key> _replaying = new(ReferenceEqualityComparer.Instance);
    private bool _draining, _recoveryArmed;
    private DateTime _recoveryDeadline;
    // A console autosaves itself a while after the last keystroke, so a crash or a forgotten Ctrl+S loses little.
    private static readonly TimeSpan ConsoleAutosaveDelay = TimeSpan.FromSeconds(15);
    private bool _consoleAutosaveArmed;
    private DateTime _consoleAutosaveDeadline;
    // The / search of the files panel: the query while typing (null otherwise), its matches for n/N, and where it started.
    private string? _fileQuery;
    private IReadOnlyList<FileNode> _fileMatches = [];
    private int _fileMatch;
    private FileNode? _fileSearchStart;
    private CancellationTokenSource? _fileSearchCancellation;

    public MainView(Func<DatabaseProvider, IDatabaseConnector> connectors, IBacpacTool bacpac, FileConnectionStore store, ActivityLog activity, FolderStore folders)
    {
        _activity = activity;
        _folders = folders;
        _connectors = connectors;
        _bacpac = bacpac;
        _store = store;

        _connectionsList = new ListView { Width = Dim.Fill(), Height = Dim.Fill() };
        _connectionsList.SetSource(_connectionNames);

        _files = new TreeView<FileNode>
        {
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            AllowLetterBasedNavigation = false,
            Style = new TreeStyle { ShowBranchLines = false, ExpandableSymbol = new System.Text.Rune('▸'), CollapseableSymbol = new System.Text.Rune('▾') },
            TreeBuilder = new DelegateTreeBuilder<FileNode>(node => node.Children(), node => node.IsDirectory),
        };

        _schema = new TreeView<SchemaNode>
        {
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            AllowLetterBasedNavigation = false,
            Style = new TreeStyle { ShowBranchLines = false, ExpandableSymbol = new System.Text.Rune('▸'), CollapseableSymbol = new System.Text.Rune('▾') },
            TreeBuilder = new DelegateTreeBuilder<SchemaNode>(GetChildren, node => node.CanExpand),
        };

        _editor = new SqlEditor { Width = Dim.Fill(), Height = Dim.Fill(), Text = "SELECT @@VERSION;" };
        _tabs = new QueryTabs(_editor.Text);
        _results = new TableView { Width = Dim.Fill(), Height = Dim.Fill(), FullRowSelect = false };
        _results.Style.ExpandLastColumn = false;
        _results.Style.ShowHorizontalHeaderOverline = false;
        _results.Style.ShowHorizontalBottomLine = false;
        _results.Style.HeaderScheme = Theme.TableHeader;
        _results.Style.AlwaysShowHeaders = true;
        _messages = new BoundedTextView { Width = Dim.Fill(), Height = Dim.Fill(), ReadOnly = true, WordWrap = true };

        var connectionsPanel = Panel("[1] Connections", _connectionsList, 0, 0, Dim.Percent(28), Dim.Percent(20));
        var filesPanel = Panel("[2] Files · o to add", _files, 0, Pos.Bottom(connectionsPanel), Dim.Percent(28), Dim.Percent(30));
        var schemaPanel = Panel("[3] Schema", _schema, 0, Pos.Bottom(filesPanel), Dim.Percent(28), Dim.Fill(1));
        var editorPanel = Panel("[4] Query", _editor, Pos.Right(connectionsPanel), 0, Dim.Fill(), Dim.Percent(38));
        var messagesPanel = Panel("[6] Messages", _messages, Pos.Right(schemaPanel), Pos.AnchorEnd(8), Dim.Fill(), 7);
        var resultsPanel = Panel("[5] Results", _results, Pos.Right(schemaPanel), Pos.Bottom(editorPanel), Dim.Fill(), Dim.Fill(8));
        _panels = [connectionsPanel, filesPanel, schemaPanel, editorPanel, resultsPanel, messagesPanel];
        // Added after the editor, so focusing the panel still focuses the editor.
        var lineNumbers = new LineNumbers(_editor) { X = 0, Y = 0 };
        _editor.X = Pos.Right(lineNumbers);
        editorPanel.Add(lineNumbers);
        LoadLayout();

        _hints = new Label { X = 1, Y = Pos.AnchorEnd(1), Width = Dim.Fill(1), Height = 1 };
        _hints.SetScheme(Theme.Hints);
        foreach (var panel in _panels) panel.HasFocusChanged += (_, _) => UpdateHints();
        _editor.ContentsChanged += (_, _) => UpdateEditorTitle();
        _editor.ContentsChanged += (_, _) => ArmConsoleAutosave();
        _editor.EnableCompletion(() => CurrentConnection() is { } connection ? (connection.Catalog, connection.Session.CurrentDatabase) : null);
        _editor.Autocomplete.Scheme = Theme.Popup;
        _editor.Vim.Changed += UpdateHints;
        // Run after the key that typed them, outside the editor's key handling: some replace the editor's text.
        _editor.Vim.CommandEntered += command => OnUi(() => RunVimCommand(command));
        _editor.Vim.Yanked += text => Copy(text);
        _editor.Vim.Error += message => Log($"✗ {message}");
        LoadEditorMode();

        SetScheme(Theme.Content);
        Add(connectionsPanel, filesPanel, schemaPanel, editorPanel, resultsPanel, messagesPanel, _hints);
        Initialized += (_, _) =>
        {
            App!.Keyboard.KeyDown += OnGlobalKeyDown;
            if (App.Driver?.GetInputProcessor() is { } input) input.AnsiSequenceSwallowed += OnSequenceSwallowed;
            KeySequenceGuard.Skipped += OnSequenceSkipped;
            // The footer follows dialogs too; update after the session stack has changed.
            App.SessionBegun += (_, _) => OnUi(UpdateHints);
            App.SessionEnded += (_, _) => OnUi(() =>
            {
                RestoreNavigationFocus();
                UpdateHints();
            });
            ReloadConnections();
            UpdateHints();
        };
    }

    /// <summary>Shows a script in its tab: the one it is already open in, an untouched untitled one, or a new one.</summary>
    public void OpenScript(ScriptFile script, string text)
    {
        StoreTab();
        _tabs.Open(script, text);
        ShowTab();
    }

    /// <summary>Shows a folder's scripts in the files panel, the folder itself expanded at the top.</summary>
    /// <summary>Shows the folders saved in earlier sessions.</summary>
    public void ShowSavedFolders()
    {
        try
        {
            foreach (var folder in _folders.Load()) AddFolder(folder, save: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log($"Could not read {_folders.Path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Adds a folder to the files panel, expanded and selected; <paramref name="save"/> keeps it for the next sessions.
    /// A folder already shown is only selected.
    /// </summary>
    public void AddFolder(string directory, bool save)
    {
        var node = FileNode.Directory(FolderStore.Normalize(directory));
        if (!_fileRoots.Contains(node))
        {
            _fileRoots.Add(node);
            _files.AddObject(node);
            _files.Expand(node);
        }

        if (save)
        {
            try
            {
                _folders.Add(node.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                Log($"✗ Could not save the folder list in {_folders.Path}: {ex.Message}");
            }
        }

        // Before the screen is laid out the tree has no height, and scrolling to the folder would hide the ones above it.
        if (IsInitialized) _files.GoTo(node);
        _fileMatches = [];
        UpdateFileSearch();
    }

    /// <summary>d on a folder at the top of the files panel removes it from the panel and the saved list, not from disk.</summary>
    private void RemoveFolder()
    {
        if (_files.SelectedObject is not { } node || !_fileRoots.Contains(node))
        {
            Log("Select a folder at the top level of [2] to remove it.");
            return;
        }

        if (!ConfirmDialog.Show(App!, "Remove folder", $"Remove {node.Path} from the files panel?\nThe folder and its files stay on disk.", "Remove", confirmIsDefault: false)) return;
        try
        {
            _folders.Remove(node.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Log($"✗ Could not save the folder list in {_folders.Path}: {ex.Message}");
        }

        _fileRoots.Remove(node);
        _files.Remove(node);
        _fileMatches = [];
        UpdateFileSearch();
        Log($"Removed {node.Path} from [2].");
    }

    /// <summary>Runs the update check off the UI thread once the screen is up; a notice goes to the messages panel.</summary>
    public void CheckForUpdatesOnStart(Func<CancellationToken, Task<string?>> check) =>
        Initialized += (_, _) => _ = Task.Run(async () =>
        {
            if (await check(CancellationToken.None) is not { } notice) return;
            OnUi(() =>
            {
                Log(notice);
                _panels[MessagesPanel].Title = "[6] Messages · update available";
            });
        });

    public void ConnectOnStart(string connectionString, string displayName, DatabaseProvider provider) =>
        Initialized += (_, _) => Connect(connectionString, displayName, SqlDialect.For(provider));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            KeySequenceGuard.Skipped -= OnSequenceSkipped;
            _operations.Dispose();
            foreach (var connection in _connections.Values) connection.Session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        base.Dispose(disposing);
    }

    /// <summary>Every way out (q, Ctrl+Q, the Esc quit key) asks first.</summary>
    protected override bool OnIsRunningChanging(bool oldIsRunning, bool newIsRunning)
    {
        if (newIsRunning || _quitConfirmed) return base.OnIsRunningChanging(oldIsRunning, newIsRunning);
        // Ask after the stop request unwinds instead of nesting a modal inside it.
        OnUi(Quit);
        return true;
    }

    private void Quit()
    {
        StoreTab();
        var scripts = _tabs.Dirty.Select(tab => tab.Name).ToList();
        var dirty = scripts.Count > 0 || PendingEdits > 0;
        var question = "Quit lazytsql?";
        if (scripts.Count > 0) question += $"\nUnsaved changes in {string.Join(", ", scripts)} will be lost.";
        if (PendingEdits > 0) question += $"\n{Count(PendingEdits, "unsaved change")} to the results will be lost.";
        if (_quitConfirmed || !ConfirmDialog.Show(App!, "Quit", question, "Quit", confirmIsDefault: !dirty)) return;
        _quitConfirmed = true;
        App?.RequestStop(this);
    }

    private static FrameView Panel(string title, View content, Pos x, Pos y, Dim width, Dim height)
    {
        var frame = new FrameView { Title = title, X = x, Y = y, Width = width, Height = height, BorderStyle = LineStyle.Rounded, HotKeySpecifier = Theme.NoHotKey };
        frame.Add(content);
        Theme.StylePanel(frame, content);
        return frame;
    }

    private void OnGlobalKeyDown(object? sender, Key key)
    {
        if (!_replaying.Contains(key) && RecoverPaste(key))
        {
            key.Handled = true;
            return;
        }

        if (key == Key.V.WithCtrl && PasteFromClipboard())
        {
            key.Handled = true;
            return;
        }

        // Dialogs own the keyboard while they are open; only help is answered for them here.
        if (App?.TopRunnableView is View { Data: KeyContext dialog } top && top != this)
        {
            var typing = top.MostFocused is TextField or TextView;
            if (dialog != KeyContext.Help && (key == Key.F1 || (key.AsRune.Value == '?' && !typing)))
            {
                key.Handled = true;
                HelpDialog.Show(App, dialog);
            }

            return;
        }

        if (App?.TopRunnableView != this) return;

        if (_fileQuery is not null && _files.HasFocus)
        {
            key.Handled = true;
            SearchFilesKey(key);
            return;
        }

        var inEditor = _editor.HasFocus;
        var handled = true;

        if (key == Key.F5 || key == Key.E.WithCtrl) RunQuery();
        else if (_editor.VimEnabled && VimPanelDirection(key, inEditor && _editor.Vim.Mode == VimMode.Insert) is { } direction) MoveToPanel(direction);
        else if (key == (_editor.VimEnabled ? Key.C.WithCtrl : Key.K.WithCtrl)) CancelQuery();
        else if (key == Key.F1) HelpDialog.Show(App!, PanelContext());
        else if (key == Key.F2) SetVimMode(!_editor.VimEnabled);
        else if (key == Key.S.WithCtrl) SaveScript();
        // Alt+S too: most terminals send Ctrl+Shift+S as plain Ctrl+S.
        else if (key == Key.S.WithCtrl.WithShift || key == Key.S.WithAlt) SaveQueryToFile();
        else if (key == Key.C.WithAlt) ChangeConnection();
        else if (key == Key.D.WithAlt) ChangeDatabase();
        else if (key == Key.O.WithCtrl) PromptOpenScript();
        else if (key == Key.W.WithCtrl) CloseTab();
        else if (key == Key.T.WithCtrl) NewTab();
        else if (key == Key.PageDown.WithAlt) SwitchTab(+1);
        else if (key == Key.PageUp.WithAlt) SwitchTab(-1);
        else if (key == Key.Q.WithCtrl) Quit();
        // Esc first closes the completion popup; the editor handles that.
        // In vim mode Esc is vim's (back to normal mode); Alt+1-6 leave the editor.
        else if (key == Key.Esc && inEditor && !_editor.Autocomplete.Visible && !_editor.VimEnabled) FocusPanel(ResultsPanel);
        // Esc is also Terminal.Gui's quit key. Left to it, the confirmation opens inside a stop that was already vetoed,
        // and confirming did not quit; asking here, like q does, quits on the first confirmation.
        else if (key == Key.Esc && !inEditor) Quit();
        else if (key == Key.CursorDown.WithAlt) ResizePanel(+1);
        else if (key == Key.CursorUp.WithAlt) ResizePanel(-1);
        else if (key == Key.CursorRight.WithAlt) ResizeLeftColumn(+1);
        else if (key == Key.CursorLeft.WithAlt) ResizeLeftColumn(-1);
        else if (key.IsAlt && PanelIndex(key.NoAlt) is { } altPanel) FocusPanel(altPanel);
        else if (!inEditor && VimMotion(key) is { } motion) _panels[CurrentPanel()].SubViews.First().NewKeyDownEvent(motion);
        else if (inEditor) handled = false;
        else if (PanelIndex(key) is { } panel) FocusPanel(panel);
        else if (key == Key.Q) Quit();
        else if (key.AsRune.Value == '+') ResizePanel(+1);
        else if (key.AsRune.Value == '-') ResizePanel(-1);
        else if (key == Key.Tab) FocusPanel((CurrentPanel() + 1) % _panels.Length);
        else if (key.AsRune.Value == '?') HelpDialog.Show(App!, PanelContext());
        else if (_connectionsList.HasFocus && key == Key.Enter) ConnectSelected();
        else if (_connectionsList.HasFocus && key == Key.A) EditConnection(null);
        else if (_connectionsList.HasFocus && key == Key.E) EditConnection(SelectedProfile());
        else if (_connectionsList.HasFocus && key == Key.D) DeleteConnection();
        else if (_files.HasFocus && key == Key.Enter) OpenSelectedFile();
        else if (_files.HasFocus && key == Key.R) ReloadFiles();
        else if (_files.HasFocus && key == Key.O) OpenFolder();
        else if (_files.HasFocus && key == Key.D) RemoveFolder();
        else if (_files.HasFocus && key.AsRune.Value == '/' && _fileRoots.Count > 0) StartFileSearch();
        else if (_files.HasFocus && key.AsRune.Value is 'n' or 'N' && _fileMatches.Count > 0) ShowFileMatch(FileSearch.Step(_fileMatch, key.AsRune.Value == 'n' ? 1 : -1, _fileMatches.Count));
        else if (_schema.HasFocus && key == Key.S) SelectTopFromTable();
        else if (_schema.HasFocus && key == Key.E) OpenDefinition();
        else if (_schema.HasFocus && key == Key.R) ReloadSchema();
        else if (_schema.HasFocus && key == Key.X) ExportBacpac();
        else if (_schema.HasFocus && key == Key.I) ImportBacpac();
        else if (_schema.HasFocus && key == Key.Enter) ToggleSchemaNode();
        else if (_results.HasFocus && (key == Key.E || key == Key.Enter)) EditCell();
        else if (_results.HasFocus && key == Key.S) SaveEdits();
        else if (_results.HasFocus && key.AsRune.Value == 'u') RevertCell();
        else if (_results.HasFocus && key.AsRune.Value == 'U') RevertAllEdits();
        else if (_results.HasFocus && key.AsRune.Value == ']') ShowResultSet(_tabs.Current.ResultIndex + 1);
        else if (_results.HasFocus && key.AsRune.Value == '[') ShowResultSet(_tabs.Current.ResultIndex - 1);
        else if (_results.HasFocus && key == Key.X) ExportResultSet();
        else if (_results.HasFocus && key.AsRune.Value == 'y') CopyCells();
        else if (_results.HasFocus && key == Key.M) ChangeRowLimit();
        else if (_results.HasFocus && key == Key.F) FollowForeignKey();
        else handled = false;

        key.Handled = handled;
    }

    /// <summary>
    /// Ctrl+h/j/k/l in vim mode. Terminals send Ctrl+H as Ctrl+Backspace and Ctrl+J as Ctrl+Enter; terminals that tell
    /// the keys apart send the letters. While insert mode is actually editing text, that ambiguous pair keeps its
    /// normal editing meaning (delete word back, newline) instead of switching panels; the letter keys still move.
    /// </summary>
    private static char? VimPanelDirection(Key key, bool editingText)
    {
        if (key == Key.H.WithCtrl || (!editingText && key == Key.Backspace.WithCtrl)) return 'h';
        if (key == Key.J.WithCtrl || (!editingText && key == Key.Enter.WithCtrl)) return 'j';
        if (key == Key.K.WithCtrl) return 'k';
        if (key == Key.L.WithCtrl) return 'l';
        return null;
    }

    private void MoveToPanel(char direction)
    {
        if (PanelNavigation.Next([.. _panels.Select(panel => panel.Frame)], CurrentPanel(), direction) is { } panel) FocusPanel(panel);
    }

    /// <summary>Vim motions translated to the arrow keys each view already binds, so behavior matches the arrows exactly.</summary>
    private static Key? VimMotion(Key key)
    {
        if (key == Key.D.WithCtrl) return Key.PageDown;
        if (key == Key.U.WithCtrl) return Key.PageUp;
        if (key.IsCtrl || key.IsAlt) return null;
        return key.AsRune.Value switch
        {
            'j' => Key.CursorDown,
            'k' => Key.CursorUp,
            'h' => Key.CursorLeft,
            'l' => Key.CursorRight,
            'g' => Key.Home,
            'G' => Key.End,
            _ => null,
        };
    }

    /// <summary>Keys for the focused panel, or for the open dialog, like lazygit's bottom line.</summary>
    private void ResizePanel(int direction)
    {
        _layout.Resize(PanelContext(), direction);
        ApplyLayout();
    }

    private void ResizeLeftColumn(int direction)
    {
        _layout.ResizeLeft(direction);
        ApplyLayout();
    }

    private void LoadLayout()
    {
        try
        {
            if (File.Exists(_layoutPath)) _layout = PanelLayout.Parse(File.ReadAllText(_layoutPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The default sizes are fine.
        }

        ApplyLayout(save: false);
    }

    /// <summary>Sizes the panels from <see cref="_layout"/>; schema and results take what the others leave.</summary>
    private void ApplyLayout(bool save = true)
    {
        var (connections, files, schema, query, results, messages) = (_panels[ConnectionsPanel], _panels[FilesPanel], _panels[SchemaPanel], _panels[QueryPanel], _panels[ResultsPanel], _panels[MessagesPanel]);
        foreach (var left in new[] { connections, files, schema }) left.Width = Dim.Percent(_layout.Left);
        connections.Height = Dim.Percent(_layout.Connections);
        files.Height = Dim.Percent(_layout.Files);
        query.Height = Dim.Percent(_layout.Query);
        messages.Y = Pos.AnchorEnd(_layout.MessagesRows + 1);
        messages.Height = _layout.MessagesRows;
        results.Height = Dim.Fill(_layout.MessagesRows + 1);
        SetNeedsLayout();
        if (!save) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_layoutPath)!);
            File.WriteAllText(_layoutPath, _layout.ToString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sizes still apply for this session.
        }
    }

    private void UpdateHints()
    {
        if (App?.TopRunnableView is View { Data: KeyContext dialog } top && top != this) _hints.Text = KeyHelp.Footer(dialog);
        // The panel, not the editor: while focus moves into the panel the editor does not have it yet.
        else _hints.Text = _editor.VimEnabled && CurrentPanel() == QueryPanel ? VimStatus() : KeyHelp.Footer(PanelContext());
    }

    /// <summary>Vim's bottom line: the command being typed, or the mode and the keys of an unfinished command.</summary>
    private string VimStatus()
    {
        var vim = _editor.Vim;
        if (vim.Mode == VimMode.Command) return vim.CommandLine + "▏";
        var mode = vim.Mode switch
        {
            VimMode.Insert => "-- INSERT --",
            VimMode.Visual => "-- VISUAL --",
            VimMode.VisualLine => "-- VISUAL LINE --",
            _ => "-- NORMAL --",
        };
        var pending = vim.PendingKeys.Length > 0 ? $" {vim.PendingKeys}" : string.Empty;
        return $"{mode}{pending} │ {KeyHelp.Footer(KeyContext.Vim)}";
    }

    private void LoadEditorMode()
    {
        try
        {
            if (File.Exists(_editorModePath) && File.ReadAllText(_editorModePath).Trim() == "vim") _editor.SetVimEnabled(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The plain editor, then.
        }
    }

    /// <summary>F2 and :set vim/novim switch vim mode and keep the choice for the next session.</summary>
    private void SetVimMode(bool enabled)
    {
        _editor.SetVimEnabled(enabled);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_editorModePath)!);
            File.WriteAllText(_editorModePath, enabled ? "vim" : "default");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"✗ Could not keep the editor mode: {ex.Message}");
        }

        Log(enabled ? "Vim mode on: Esc normal mode, i insert, v visual, : commands; F2 turns it off." : "Vim mode off.");
        UpdateHints();
    }

    /// <summary>Runs a <c>:</c> command from vim mode.</summary>
    private void RunVimCommand(string text)
    {
        if (ExCommand.Parse(text) is not { } command)
        {
            Log($"✗ E492: Not an editor command: {text}");
            return;
        }

        var path = command.Argument.Length > 0 ? command.Path : null;
        switch (command.Name)
        {
            case ExCommandName.Write:
                SaveScript(path, command.Force);
                break;
            case ExCommandName.WriteQuit:
                if (SaveScript(path, command.Force)) CloseTabOrQuit(force: true);
                break;
            case ExCommandName.Exit:
                StoreTab();
                if (!_tabs.Current.HasUnsavedText || SaveScript(path, command.Force)) CloseTabOrQuit(force: true);
                break;
            case ExCommandName.Quit:
                CloseTabOrQuit(command.Force);
                break;
            case ExCommandName.QuitAll:
                Quit();
                break;
            case ExCommandName.Edit when path is null:
                Log("✗ E32: No file name");
                break;
            case ExCommandName.Edit or ExCommandName.TabNew when path is not null:
                OpenScriptFile(path);
                break;
            case ExCommandName.TabNew:
                NewTab();
                break;
            case ExCommandName.TabNext:
                SwitchTab(+1);
                break;
            case ExCommandName.TabPrevious:
                SwitchTab(-1);
                break;
            case ExCommandName.Set when command.Argument is "vim" or "novim":
                SetVimMode(command.Argument == "vim");
                break;
            case ExCommandName.Set:
                Log($"✗ E518: Unknown option: {command.Argument}");
                break;
            case ExCommandName.Run:
                RunQuery();
                break;
            case ExCommandName.Cancel:
                CancelQuery();
                break;
        }
    }

    /// <summary>:q closes the tab, refusing unsaved text unless forced; on the last tab it quits, which asks first.</summary>
    private void CloseTabOrQuit(bool force)
    {
        StoreTab();
        if (!force && _tabs.Current.HasUnsavedText)
        {
            Log("✗ E37: No write since last change (add ! to override)");
            return;
        }

        if (_tabs.Count == 1) Quit();
        else DiscardTab();
    }

    private KeyContext PanelContext() => CurrentPanel() switch
    {
        ConnectionsPanel => KeyContext.Connections,
        FilesPanel => _fileQuery is null ? KeyContext.Files : KeyContext.FileSearch,
        SchemaPanel => KeyContext.Schema,
        QueryPanel => _editor.VimEnabled ? KeyContext.Vim : KeyContext.Query,
        ResultsPanel => KeyContext.Results,
        _ => KeyContext.Messages,
    };

    private static int? PanelIndex(Key key) =>
        key.AsRune.Value is >= '1' and <= '6' and var digit ? digit - '1' : null;

    private int CurrentPanel() => Math.Max(0, Array.FindIndex(_panels, p => p.HasFocus));

    private void FocusPanel(int index) => _panels[index].SubViews.First().SetFocus();

    private void ReloadConnections()
    {
        try
        {
            _profiles = _store.Load();
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException)
        {
            Log($"Could not read {_store.Path}: {ex.Message}");
            _profiles = [];
        }

        _connectionNames.Clear();
        foreach (var profile in _profiles) _connectionNames.Add(profile.IsProduction ? $"⚠ {profile.Name} (production)" : profile.Name);
        if (_profiles.Count > 0) _connectionsList.SelectedItem = 0;
        if (_profiles.Count == 0) Log("No saved connections. Focus [1] and press 'a' to add one.");
    }

    private ConnectionProfile? SelectedProfile()
    {
        var index = _connectionsList.SelectedItem ?? 0;
        return index < _profiles.Count ? _profiles[index] : null;
    }

    private void SelectProfile(string name)
    {
        var index = _profiles.ToList().FindIndex(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) _connectionsList.SelectedItem = index;
    }

    private void EditConnection(ConnectionProfile? existing)
    {
        if (ConnectionDialog.Show(App!, existing) is not { } profile) return;
        try
        {
            _store.Upsert(profile, replacing: existing?.Name);
            ReloadConnections();
            SelectProfile(profile.Name);
            Log(existing is null ? $"Saved connection '{profile.Name}'. Press Enter to connect." : $"Updated connection '{profile.Name}'.");
        }
        catch (IOException ex)
        {
            Log($"✗ Could not save {_store.Path}: {ex.Message}");
        }
    }

    private void DeleteConnection()
    {
        if (SelectedProfile() is not { } profile) return;
        if (!ConfirmDialog.Show(App!, "Delete connection", $"Delete '{profile.Name}'?", "Delete", confirmIsDefault: false)) return;
        try
        {
            _store.Remove(profile.Name);
            ReloadConnections();
            Log($"Deleted connection '{profile.Name}'.");
        }
        catch (IOException ex)
        {
            Log($"✗ Could not save {_store.Path}: {ex.Message}");
        }
    }

    private void ConnectSelected()
    {
        if (SelectedProfile() is not { } profile) return;
        try
        {
            // Already on another connection: keep its tab as it is and connect this one in a new tab instead.
            if (_tabs.Current.ConnectionName is { } current && !current.Equals(profile.Name, StringComparison.OrdinalIgnoreCase)) NewTab();
            Connect(ConnectionStringResolver.Resolve(profile.ConnectionString, Environment.GetEnvironmentVariable), profile.Name, profile.Dialect);
        }
        catch (InvalidOperationException ex)
        {
            Log(ex.Message);
        }
    }

    /// <summary>
    /// Alt+C: picks a saved connection from the editor and reconnects the current tab to it in place, keeping its
    /// text — unlike <see cref="ConnectSelected"/>, which opens a new tab when the current one is already connected.
    /// </summary>
    private void ChangeConnection()
    {
        if (_profiles.Count == 0)
        {
            Log("No saved connections. Focus [1] and press 'a' to add one.");
            return;
        }

        var labels = _profiles.Select(p => p.IsProduction ? $"⚠ {p.Name} (production)" : p.Name).ToList();
        var current = _tabs.Current.ConnectionName;
        var selected = current is null ? 0 : Math.Max(0, _profiles.ToList().FindIndex(p => p.Name.Equals(current, StringComparison.OrdinalIgnoreCase)));
        if (ListPickerDialog.Show(App!, "Change connection", "Connect", labels, selected) is not { } index) return;

        var profile = _profiles[index];
        if (profile.Name.Equals(current, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Connect(ConnectionStringResolver.Resolve(profile.ConnectionString, Environment.GetEnvironmentVariable), profile.Name, profile.Dialect);
        }
        catch (InvalidOperationException ex)
        {
            Log(ex.Message);
        }
    }

    /// <summary>Connects the current tab to <paramref name="displayName"/>; other tabs on that profile pick it up too.</summary>
    private void Connect(string connectionString, string displayName, SqlDialect dialect)
    {
        var tab = _tabs.Current;
        RunInBackground(async token =>
        {
            OnUi(() => Log($"Connecting to {displayName}…"));
            var session = await _connectors(dialect.Provider).OpenAsync(ConnectionResolver.ForOpen(connectionString, dialect.Provider), token);
            IReadOnlyList<string> databases;
            try
            {
                databases = await SchemaDatabasesAsync(session, token);
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }

            _connections.TryGetValue(displayName, out var previous);
            var catalog = new SchemaCatalog { Databases = databases };
            var connection = new Connection(session, connectionString, catalog, dialect);
            // Closures capture this Connection directly: a later reconnect replaces the dictionary entry, and a load
            // still in flight for the old one writes into a catalog nothing references any more, which is harmless.
            catalog.ObjectsNeeded += database => LoadCatalogObjects(connection, database);
            catalog.ColumnsNeeded += (database, table) => LoadCatalogColumns(connection, database, table);
            catalog.ForeignKeysNeeded += database => LoadCatalogForeignKeys(connection, database);
            _connections[displayName] = connection;
            if (previous is not null) await previous.Session.DisposeAsync();

            OnUi(() =>
            {
                // What was typed since the tab last showed is only in the editor: keep it, so an edited tab is never
                // taken for an untouched one nor shown again with its older text.
                if (tab == _tabs.Current) StoreTab();
                tab.ConnectionName = displayName;
                // A tab nobody typed in yet opens straight on that connection's console, like DataGrip's default file.
                if (tab.IsUntouchedUntitled)
                {
                    var (console, text) = ScriptFile.Open(ConnectionConsole.PathFor(displayName));
                    (tab.Script, tab.Text, tab.SavedText) = (console, text, text);
                }

                Log($"Connected to {displayName} ({Engine(dialect)} {session.ServerVersion}), database {session.CurrentDatabase}.");
                if (tab != _tabs.Current) return;
                ShowTab();
                // Several databases: pick the one to work in right away, starting on the first that is not a system one.
                if (databases.Count > 1) ChooseDatabase(tab, connection, afterConnect: true);
                else FocusPanel(QueryPanel);
            });
        }, cancellable: true, queued: $"connecting to {displayName}");
    }

    /// <summary>Alt+D: switches the current tab's connection to another database; tabs on the same connection follow.</summary>
    private void ChangeDatabase()
    {
        if (CurrentConnection() is not { } connection)
        {
            Log("Not connected. Pick a connection in [1] and press Enter, or Alt+C.");
            return;
        }

        if (connection.Session.ConfiguredDatabase is { } configured)
        {
            Log($"This connection is scoped to {configured}; edit it with 'e' in [1] to reach other databases.");
            return;
        }

        ChooseDatabase(_tabs.Current, connection, afterConnect: false);
    }

    /// <summary>
    /// Asks which database to use. Right after connecting it starts on the first non-system database, and cancelling
    /// leaves the schema panel to pick from; otherwise it starts on the current one.
    /// </summary>
    private void ChooseDatabase(QueryTab tab, Connection connection, bool afterConnect)
    {
        var databases = connection.Catalog.Databases;
        if (databases.Count == 0) return;
        var provider = connection.Dialect.Provider;
        var current = connection.Session.CurrentDatabase;
        var selected = afterConnect
            ? DatabaseChoice.DefaultIndex(databases, current, provider)
            : Math.Max(0, databases.ToList().IndexOf(current));
        var labels = databases.Select(name => DatabaseChoice.IsSystem(name, provider) ? $"{name} (system)" : name).ToList();
        if (ListPickerDialog.Show(App!, $"Database · {tab.ConnectionName}", "Use", labels, selected) is not { } index)
        {
            if (afterConnect) FocusPanel(SchemaPanel);
            return;
        }

        var database = databases[index];
        FocusPanel(QueryPanel);
        RunInBackground(async token =>
        {
            var session = RequireSession(tab);
            if (session.CurrentDatabase == database) return;
            await UseDatabaseAsync(session, database, token);
            OnUi(() =>
            {
                UpdateEditorTitle();
                Log($"Using database {database}.");
            });
        }, cancellable: true, queued: $"switching to {database}");
    }

    /// <summary>A connection scoped to a database shows only that one; otherwise every accessible database.</summary>
    private static async Task<IReadOnlyList<string>> SchemaDatabasesAsync(IDatabaseSession session, CancellationToken token) =>
        session.ConfiguredDatabase is { } database ? [database] : await session.GetDatabasesAsync(token);

    private void ShowDatabases(IReadOnlyList<string> databases, IDatabaseSession session)
    {
        _schema.ClearObjects();
        _schema.AddObjects(databases.Select(name => (SchemaNode)new DatabaseNode(name)));
        if (session.ConfiguredDatabase is not null && _schema.Objects?.FirstOrDefault() is { } only) _schema.Expand(only);
    }

    private IEnumerable<SchemaNode> GetChildren(SchemaNode node)
    {
        if (node.Children is not null) return node.Children;
        if (!node.IsLoading)
        {
            node.IsLoading = true;
            LoadChildren(node);
        }

        return [new MessageNode("loading…")];
    }

    private void LoadChildren(SchemaNode node)
    {
        var tab = _tabs.Current;
        RunInBackground(async token =>
        {
            var session = RequireSession(tab);
            List<SchemaNode> children = node switch
            {
                DatabaseNode database => await LoadDatabaseAsync(session, database.Name, token),
                ObjectNode table => [.. (await UseDatabaseAsync(session, table.Database, token)
                    .ContinueWith(_ => session.GetColumnsAsync(table.Database, table.Value, token), token).Unwrap())
                    .Select(c => (SchemaNode)new ColumnNode(c))],
                _ => [],
            };

            if (children.Count == 0) children.Add(new MessageNode("(empty)"));
            OnUi(() =>
            {
                node.Children = children;
                node.IsLoading = false;
                _schema.RefreshObject(node);
                UpdateEditorTitle();
            });
        }, onError: () => node.IsLoading = false);
    }

    private static async Task<List<SchemaNode>> LoadDatabaseAsync(IDatabaseSession session, string database, CancellationToken token)
    {
        await UseDatabaseAsync(session, database, token);
        var objects = await session.GetObjectsAsync(database, token);
        return objects
            .GroupBy(o => o.Kind)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var folder = new FolderNode(g.Key, g.ToList());
                folder.Children = g.Select(o => (SchemaNode)new ObjectNode(database, o)).ToList();
                return (SchemaNode)folder;
            })
            .ToList();
    }

    private static Task UseDatabaseAsync(IDatabaseSession session, string database, CancellationToken token) =>
        session.CurrentDatabase == database ? Task.CompletedTask : session.ChangeDatabaseAsync(database, token);

    /// <summary>Loads completion names in the background; suggestions refresh when they arrive.</summary>
    private void LoadCatalogObjects(Connection connection, string database)
    {
        RunInBackground(async token =>
        {
            IReadOnlyList<DbObject> objects = [.. await connection.Session.GetObjectsAsync(database, token), .. await connection.Session.GetSynonymsAsync(database, token)];
            OnUi(() =>
            {
                connection.Catalog.SetObjects(database, objects);
                _editor.RefreshCompletion();
            });
        }, onError: () => connection.Catalog.SetObjects(database, []));
    }

    private void LoadCatalogColumns(Connection connection, string database, DbObject table)
    {
        RunInBackground(async token =>
        {
            var columns = await connection.Session.GetColumnsAsync(database, table, token);
            OnUi(() =>
            {
                connection.Catalog.SetColumns(database, table, columns);
                _editor.RefreshCompletion();
            });
        }, onError: () => connection.Catalog.SetColumns(database, table, []));
    }

    private void LoadCatalogForeignKeys(Connection connection, string database)
    {
        RunInBackground(async token =>
        {
            var foreignKeys = await connection.Session.GetForeignKeysAsync(database, token);
            OnUi(() =>
            {
                connection.Catalog.SetForeignKeys(database, foreignKeys);
                _editor.RefreshCompletion();
            });
        }, onError: () => connection.Catalog.SetForeignKeys(database, []));
    }

    private void ToggleSchemaNode()
    {
        if (_schema.SelectedObject is not { CanExpand: true } node) return;
        if (_schema.IsExpanded(node)) _schema.Collapse(node);
        else _schema.Expand(node);
    }

    private void ReloadSchema()
    {
        var tab = _tabs.Current;
        if (CurrentConnection() is not { } connection) return;
        RunInBackground(async token =>
        {
            var databases = await SchemaDatabasesAsync(connection.Session, token);
            OnUi(() =>
            {
                connection.Catalog.Clear();
                connection.Catalog.Databases = databases;
                if (tab == _tabs.Current) ShowDatabases(databases, connection.Session);
                Log($"Schema reloaded: {databases.Count} databases.");
            });
        });
    }

    private void SelectTopFromTable()
    {
        if (_schema.SelectedObject is not ObjectNode { HasColumns: true } table) return;
        var dialect = CurrentConnection()?.Dialect ?? SqlDialect.SqlServer;
        // Postgres has no cross-database names and limits with LIMIT; SQL Server qualifies with the database and uses TOP.
        OpenInNewTab(dialect.Provider == DatabaseProvider.Postgres
            ? $"SELECT * FROM {table.Value.QualifiedNameFor(dialect)} LIMIT 100;"
            : $"SELECT TOP (100) * FROM [{table.Database}].{table.Value.QualifiedName};");
        RunQuery();
    }

    private void OpenDefinition()
    {
        if (_schema.SelectedObject is not ObjectNode { HasColumns: false } routine) return;
        var tab = _tabs.Current;
        RunInBackground(async token =>
        {
            var session = RequireSession(tab);
            await UseDatabaseAsync(session, routine.Database, token);
            var definition = await session.GetDefinitionAsync(routine.Value, token);
            OnUi(() =>
            {
                OpenInNewTab(definition.Trim());
                FocusPanel(QueryPanel);
            });
        });
    }

    private void RunQuery()
    {
        // The tab this query belongs to: it may no longer be the one shown once this background run finishes.
        var tab = _tabs.Current;
        if (tab.ConnectionName is null)
        {
            Log("Not connected. Pick a connection in [1] and press Enter.");
            return;
        }

        var script = string.IsNullOrEmpty(_editor.SelectedText) ? _editor.Text : _editor.SelectedText;
        if (string.IsNullOrWhiteSpace(script)) return;
        if (_savingEdits)
        {
            Log("Saving the result edits; run the query when it finishes.");
            return;
        }

        if (PendingEdits > 0 && !ConfirmDialog.Show(App!, "Unsaved edits", $"Run the query and discard {Count(PendingEdits, "unsaved change")} to the results?", "Discard", confirmIsDefault: false)) return;

        if (!ConfirmUnsafeStatements(tab, script)) return;

        ReleaseResults(tab);
        tab.LastRunScript = script;
        _panels[ResultsPanel].Title = _operations.IsBusy ? "[5] Results · queued…" : "[5] Results · running…";

        RunInBackground(async token =>
        {
            // The connection and database are the ones it runs on, which an operation queued before it may have changed.
            var session = RequireSession(tab);
            var target = $"{tab.ConnectionName} › {session.CurrentDatabase}";
            OnUi(() =>
            {
                if (tab == _tabs.Current) _panels[ResultsPanel].Title = "[5] Results · running…";
                WriteActivity($"Running on {target}:\n{script}");
                Log("Running…");
            });
            var resultSets = new List<ShownResult>();
            var total = TimeSpan.Zero;
            await foreach (var result in ScriptRunner.RunAsync(session, script, new QueryOptions(_maxRows), token))
            {
                resultSets.AddRange(result.ResultSets.Select((set, i) => new ShownResult(set, session, result.Batch, i, session.CurrentDatabase)));
                total += result.Elapsed;
                OnUi(() => LogBatch(result));
            }

            OnUi(() =>
            {
                tab.ResultSets = resultSets;
                if (tab == _tabs.Current)
                {
                    ShowResultSet(0);
                    UpdateEditorTitle();
                }

                Log($"Done in {total.TotalMilliseconds:0} ms.");
            });
        }, cancellable: true, onError: () => { if (tab == _tabs.Current) _panels[ResultsPanel].Title = "[5] Results"; }, queued: "the query");
    }

    private void CancelQuery()
    {
        if (_operations.Cancel()) Log("Cancel requested.");
    }

    /// <summary>Warns before running an UPDATE or DELETE with no WHERE clause, since it would touch every row.</summary>
    private bool ConfirmUnsafeStatements(QueryTab tab, string script)
    {
        var unsafeStatements = DestructiveStatementScanner.FindUnsafeStatements(script, DialectFor(tab.ConnectionName));
        if (unsafeStatements.Count == 0) return true;

        var isProduction = _profiles.FirstOrDefault(p => p.Name.Equals(tab.ConnectionName, StringComparison.OrdinalIgnoreCase))?.IsProduction ?? false;
        var statements = string.Join(", ", unsafeStatements.Select(s => $"{s.Verb} (line {s.Line})"));
        var title = isProduction ? "No WHERE clause — PRODUCTION connection" : "No WHERE clause";
        var message = $"{Count(unsafeStatements.Count, "statement")} with no WHERE clause will affect every row: {statements}.\n\nRun anyway?";
        return ConfirmDialog.Show(App!, title, message, "Run anyway", confirmIsDefault: false);
    }

    /// <summary>
    /// Drops the shown results before a run, so the old and the new rows are never held together. After a large result
    /// the heap is compacted, which gives its memory back to the system instead of keeping it for the next run.
    /// </summary>
    private void ReleaseResults(QueryTab tab)
    {
        var rows = tab.ResultSets.Sum(shown => (long)shown.Set.Rows.Count);
        tab.ResultSets = [];
        if (tab == _tabs.Current) ShowResultSet(0);
        if (rows >= 100_000) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>Shows a result set of the current tab in the results panel; call only while it is the one in view.</summary>
    private void ShowResultSet(int index)
    {
        var tab = _tabs.Current;
        if (tab.ResultSets.Count == 0)
        {
            _results.Table = null;
            _panels[ResultsPanel].Title = "[5] Results";
            return;
        }

        tab.ResultIndex = Math.Clamp(index, 0, tab.ResultSets.Count - 1);
        _results.Table = new ResultSetTableSource(tab.ResultSets[tab.ResultIndex].Set);
        ShowEdits(tab.ResultSets[tab.ResultIndex]);
    }

    /// <summary>Shows the pending edits of the shown result set: new values in their color, and their count in the title.</summary>
    private void ShowEdits(ShownResult shown)
    {
        var tab = _tabs.Current;
        if (tab.ResultSets.ElementAtOrDefault(tab.ResultIndex) != shown || _results.Table is not ResultSetTableSource source) return;

        source.Edits = shown.Edits;
        _results.Style.ColumnStyles.Clear();
        if (shown.Edits is { } edits)
        {
            for (var i = 0; i < shown.Set.Columns.Count; i++)
            {
                var column = i;
                _results.Style.GetOrCreateColumnStyle(column).ColorGetter = cell => edits.IsPending(cell.RowIndex, column) ? Theme.PendingCell : null;
            }
        }

        var count = shown.Set.Rows.Count;
        var rows = shown.Set.IsTruncated ? $"first {count} rows" : Count(count, "row");
        var position = tab.ResultSets.Count > 1 ? $" {tab.ResultIndex + 1}/{tab.ResultSets.Count} [ ]" : string.Empty;
        var pending = shown.Edits is { Count: > 0 } changed ? $" · {Count(changed.Count, "unsaved change")} (s save)" : string.Empty;
        _panels[ResultsPanel].Title = $"[5] Results{position} · {rows}{pending}";
        _results.SetNeedsDraw();
    }

    private (int Row, int Column) SelectedCell() => _results.Value?.SelectedCell is { } cell ? (cell.Y, cell.X) : (-1, -1);

    private int PendingEdits => _tabs.Current.ResultSets.Sum(shown => shown.Edits?.Count ?? 0);

    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>
    /// The shown result set when its cells can be edited. Its source columns are read the first time, compiling its
    /// query in the database it ran in; then the selected cell opens for editing.
    /// </summary>
    private void EditCell()
    {
        if (EditableResult() is not { } shown) return;
        if (shown.Edits is { } edits)
        {
            EditCell(shown, edits);
            return;
        }

        // EditableResult already checked the results are the current connection's, whose dialect writes the edits.
        var dialect = CurrentConnection()?.Dialect ?? SqlDialect.SqlServer;
        RunInBackground(async token =>
        {
            IReadOnlyList<SourceColumn> source;
            try
            {
                source = await shown.Session.DescribeResultAsync(shown.Database, shown.Batch, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                OnUi(() => Log($"✗ These results cannot be edited: {ex.Message}"));
                return;
            }

            OnUi(() =>
            {
                shown.Edits ??= ResultEdits.Create(shown.Set, source, shown.Database, dialect);
                ShowEdits(shown);
                if (_tabs.Current.ResultSets.ElementAtOrDefault(_tabs.Current.ResultIndex) == shown && _results.HasFocus) EditCell(shown, shown.Edits);
            });
        });
    }

    private void EditCell(ShownResult shown, ResultEdits edits)
    {
        var (row, column) = SelectedCell();
        if (row < 0 || row >= shown.Set.Rows.Count || column < 0 || column >= shown.Set.Columns.Count) return;
        if (edits.ReadOnlyReason(column) is { } reason)
        {
            Log(reason);
            return;
        }

        var current = edits.Value(row, column);
        if (current is string text && text.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            Log("This value has several lines; change it with an UPDATE in the editor.");
            return;
        }

        // The same dialect the edits were built with, so the value parses as the column's engine does.
        var dialect = CurrentConnection()?.Dialect ?? SqlDialect.SqlServer;
        if (!CellEditDialog.Show(App!, shown.Set.Columns[column].Name, edits.TypeName(column), dialect, current, out var value)) return;
        edits.Set(row, column, value);
        ShowEdits(shown);
    }

    private ShownResult? EditableResult()
    {
        var tab = _tabs.Current;
        if (tab.ResultSets.Count == 0)
        {
            Log("Nothing to edit. Run a query first.");
            return null;
        }

        var shown = tab.ResultSets[tab.ResultIndex];
        if (_savingEdits)
        {
            Log("Saving the result edits; wait for it to finish.");
            return null;
        }

        if (shown.Session != CurrentConnection()?.Session)
        {
            Log("These results came from another connection. Run the query again to edit them.");
            return null;
        }

        if (shown.Index != 0 || !shown.Batch.IsSingleQuery)
        {
            Log("Only the results of a lone SELECT can be edited. Select it in the editor and run just that.");
            return null;
        }

        return shown;
    }

    /// <summary>
    /// f in the results: opens and runs a SELECT of the row the selected cell's foreign key references, in a new tab.
    /// The columns are described as for editing, compiling the query in the database it ran in, and the foreign keys
    /// are those of the column's database; a column in several keys asks which to follow.
    /// </summary>
    private void FollowForeignKey()
    {
        var tab = _tabs.Current;
        if (tab.ResultSets.ElementAtOrDefault(tab.ResultIndex) is not { } shown)
        {
            Log("No results. Run a query first.");
            return;
        }

        if (CurrentConnection() is not { } connection || shown.Session != connection.Session)
        {
            Log("These results came from another connection. Run the query again to follow its foreign keys.");
            return;
        }

        if (shown.Index != 0 || !shown.Batch.IsSingleQuery)
        {
            Log("Only the results of a lone SELECT can follow a foreign key. Select it in the editor and run just that.");
            return;
        }

        var (row, column) = SelectedCell();
        if (row < 0 || row >= shown.Set.Rows.Count || column < 0 || column >= shown.Set.Columns.Count) return;
        var dialect = connection.Dialect;
        RunInBackground(async token =>
        {
            IReadOnlyList<SourceColumn> source;
            try
            {
                source = shown.Source ?? await shown.Session.DescribeResultAsync(shown.Database, shown.Batch, token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                OnUi(() => Log($"✗ Cannot tell which table these results come from: {ex.Message}"));
                return;
            }

            OnUi(() => shown.Source ??= source);
            if (ForeignKeyNavigation.Source(shown.Set, source, column, shown.Database, out var problem) is not var (_, database))
            {
                OnUi(() => Log(problem!));
                return;
            }

            var keys = await shown.Session.GetForeignKeysAsync(database, token);
            var targets = ForeignKeyNavigation.Targets(shown.Set, source, row, column, shown.Database, keys, dialect, out problem);
            // Postgres names have no database, so the SELECT runs in the one the table is in.
            if (targets.Count > 0 && dialect.Provider == DatabaseProvider.Postgres) await UseDatabaseAsync(shown.Session, database, token);
            OnUi(() =>
            {
                connection.Catalog.SetForeignKeys(database, keys);
                if (targets.Count == 0)
                {
                    Log(problem!);
                    return;
                }

                var target = targets[0];
                if (targets.Count > 1)
                {
                    if (ListPickerDialog.Show(App!, "Follow foreign key", "Open", [.. targets.Select(t => t.Description)], 0) is not { } index) return;
                    target = targets[index];
                }

                OpenInNewTab(target.Sql);
                RunQuery();
            });
        }, cancellable: true, queued: "following the foreign key");
    }

    private void RevertCell()
    {
        if (_savingEdits || _tabs.Current.ResultSets.ElementAtOrDefault(_tabs.Current.ResultIndex) is not { Edits: { } edits } shown) return;
        var (row, column) = SelectedCell();
        edits.Revert(row, column);
        ShowEdits(shown);
    }

    private void RevertAllEdits()
    {
        if (_savingEdits || _tabs.Current.ResultSets.ElementAtOrDefault(_tabs.Current.ResultIndex) is not { Edits: { Count: > 0 } edits } shown) return;
        if (!ConfirmDialog.Show(App!, "Undo edits", $"Undo {Count(edits.Count, "unsaved change")} to these results?", "Undo", confirmIsDefault: false)) return;
        edits.RevertAll();
        ShowEdits(shown);
    }

    /// <summary>
    /// Shows the script that saves the pending edits and runs it once confirmed. It saves every change or none; on
    /// failure the changes stay pending, so they can be fixed and saved again.
    /// </summary>
    private void SaveEdits()
    {
        if (_tabs.Current.ResultSets.ElementAtOrDefault(_tabs.Current.ResultIndex) is not { Edits: { Count: > 0 } edits })
        {
            Log("No changes to save. Press e on a cell to edit it.");
            return;
        }

        if (EditableResult() is not { } shown) return;
        var script = edits.Script();
        var count = edits.Count;
        var question = $"Run this on {_tabs.Current.ConnectionName} to save {Count(count, "change")}?\nIt saves all of them or none.";
        if (!ConfirmDialog.ShowScript(App!, "Save edits", question, script, "Run")) return;

        _savingEdits = true;
        WriteActivity($"Saving result edits on {_tabs.Current.ConnectionName}:\n{script}");
        Log("Saving…");
        RunInBackground(async token =>
        {
            var result = await shown.Session.ExecuteAsync(new Core.Batches.SqlBatch(script, 1), new QueryOptions(0), token);
            OnUi(() =>
            {
                _savingEdits = false;
                LogBatch(result);
                if (result.HasErrors)
                {
                    Log("✗ Nothing was saved; the changes are still pending.");
                    return;
                }

                edits.Commit();
                ShowEdits(shown);
                Log($"Saved {Count(count, "change")}.");
            });
        }, onError: () => _savingEdits = false);
    }

    private void ExportResultSet()
    {
        var tab = _tabs.Current;
        if (tab.ResultSets.Count == 0)
        {
            Log("Nothing to export. Run a query first.");
            return;
        }

        if (ExportDialog.Show(App!, tab.ResultIndex, tab.ResultSets.Count) is not { } options) return;

        var targets = options.Scope == ExportScope.All
            ? tab.ResultSets.ToList()
            : [tab.ResultSets[tab.ResultIndex]];

        var truncated = targets.Where(t => t.Set.IsTruncated).ToList();
        if (truncated.Count > 0)
        {
            var currentSession = CurrentConnection()?.Session;
            if (truncated.Any(t => t.Session != currentSession))
            {
                Log("✗ The connection changed since this result was fetched. Run the query again to export every row.");
                return;
            }

            var message = truncated.Count == 1
                ? $"The grid holds the first {truncated[0].Set.Rows.Count} rows. Exporting every row\nruns the batch at line {truncated[0].Batch.StartLine} again."
                : $"{truncated.Count} result sets are truncated. Exporting every row\nruns their batches again.";
            if (!ConfirmDialog.Show(App!, "Export every row", message, "Run again", confirmIsDefault: false))
            {
                return;
            }
        }

        switch (options.Format)
        {
            case ExportFormat.Clipboard:
                CopyResultSets(targets);
                return;
            case ExportFormat.Xlsx:
                ExportXlsx(targets);
                return;
            case ExportFormat.Csv:
                ExportCsv(targets);
                return;
        }
    }

    private void ExportXlsx(List<ShownResult> targets)
    {
        var suggested = Path.Combine(Environment.CurrentDirectory, $"results-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx");
        if (FilePicker.Show(App!, "Export Excel (.xlsx)", "Export", suggested, ".xlsx") is not { } path) return;

        if (targets.All(t => !t.Set.IsTruncated))
        {
            try
            {
                using var file = File.Create(path);
                Output.XlsxResultWriter.Write(file, [.. targets.Select(t => t.Set)]);
                var totalRows = targets.Sum(t => (long)t.Set.Rows.Count);
                Log(targets.Count == 1
                    ? $"Exported {totalRows} rows to {path}."
                    : $"Exported {targets.Count} result sets ({totalRows} rows) to {path}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                DeletePartial(path);
                Log($"✗ Export failed: {ex.Message}");
            }
            return;
        }

        RunInBackground(async token =>
        {
            OnUi(() => Log("Exporting every row… (Ctrl+K cancels)"));
            try
            {
                long count = 0;
                await using var file = File.Create(path);
                using var workbook = new Output.XlsxWorkbookWriter(file);
                for (var i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    var sheetName = targets.Count == 1 ? "Results" : $"Result {i + 1}";
                    var sink = workbook.AddSheet(sheetName);
                    if (!target.Set.IsTruncated)
                    {
                        sink.Begin(target.Set.Columns);
                        foreach (var row in target.Set.Rows) sink.Row(row);
                        count += target.Set.Rows.Count;
                    }
                    else
                    {
                        count += await target.Session.StreamResultSetAsync(target.Batch, target.Index, sink, new QueryOptions(), token);
                    }
                }

                OnUi(() => Log(targets.Count == 1
                    ? $"Exported {count} rows to {path}."
                    : $"Exported {targets.Count} result sets ({count} rows) to {path}."));
            }
            catch (Exception ex)
            {
                DeletePartial(path);
                if (ex is OperationCanceledException || token.IsCancellationRequested) throw new OperationCanceledException(token);
                OnUi(() => Log($"✗ Export failed: {ex.Message}"));
            }
        }, cancellable: true, queued: "the export");
    }

    private void ExportCsv(List<ShownResult> targets)
    {
        var suggested = Path.Combine(Environment.CurrentDirectory, $"results-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
        if (FilePicker.Show(App!, "Export CSV", "Export", suggested, ".csv") is not { } path) return;

        string PathFor(int index)
        {
            if (targets.Count == 1) return path;
            var dir = Path.GetDirectoryName(path) ?? string.Empty;
            var name = Path.GetFileNameWithoutExtension(path);
            var ext = Path.GetExtension(path);
            return Path.Combine(dir, $"{name}-{index + 1}{ext}");
        }

        if (targets.All(t => !t.Set.IsTruncated))
        {
            var written = new List<string>();
            try
            {
                long totalRows = 0;
                for (var i = 0; i < targets.Count; i++)
                {
                    var targetPath = PathFor(i);
                    written.Add(targetPath);
                    using var writer = CsvFile(targetPath);
                    Output.CsvResultWriter.Write(writer, targets[i].Set);
                    totalRows += targets[i].Set.Rows.Count;
                }

                Log(targets.Count == 1
                    ? $"Exported {totalRows} rows to {path}."
                    : $"Exported {targets.Count} result sets ({totalRows} rows) to {Path.GetDirectoryName(path)}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                foreach (var p in written) DeletePartial(p);
                Log($"✗ Export failed: {ex.Message}");
            }
            return;
        }

        RunInBackground(async token =>
        {
            OnUi(() => Log("Exporting every row… (Ctrl+K cancels)"));
            var written = new List<string>();
            try
            {
                long count = 0;
                for (var i = 0; i < targets.Count; i++)
                {
                    var target = targets[i];
                    var targetPath = PathFor(i);
                    written.Add(targetPath);
                    await using var writer = CsvFile(targetPath);
                    if (!target.Set.IsTruncated)
                    {
                        Output.CsvResultWriter.Write(writer, target.Set);
                        count += target.Set.Rows.Count;
                    }
                    else
                    {
                        count += await target.Session.StreamResultSetAsync(target.Batch, target.Index, new Output.CsvRowWriter(writer), new QueryOptions(), token);
                    }
                }

                OnUi(() => Log(targets.Count == 1
                    ? $"Exported {count} rows to {path}."
                    : $"Exported {targets.Count} result sets ({count} rows) to {Path.GetDirectoryName(path)}."));
            }
            catch (Exception ex)
            {
                foreach (var p in written) DeletePartial(p);
                if (ex is OperationCanceledException || token.IsCancellationRequested) throw new OperationCanceledException(token);
                OnUi(() => Log($"✗ Export failed: {ex.Message}"));
            }
        }, cancellable: true, queued: "the export");
    }

    /// <summary>Copies the result(s) as CSV, the same text an export writes but without the byte order mark.</summary>
    private void CopyResultSets(List<ShownResult> targets)
    {
        if (targets.All(t => !t.Set.IsTruncated))
        {
            var text = new StringWriter();
            long totalRows = 0;
            for (var i = 0; i < targets.Count; i++)
            {
                if (i > 0) text.Write('\n');
                Output.CsvResultWriter.Write(text, targets[i].Set);
                totalRows += targets[i].Set.Rows.Count;
            }
            Log(CopyCsv(text.ToString(), totalRows, targets.Count));
            return;
        }

        RunInBackground(async token =>
        {
            OnUi(() => Log("Copying every row… (Ctrl+K cancels)"));
            try
            {
                var text = new StringWriter();
                long count = 0;
                for (var i = 0; i < targets.Count; i++)
                {
                    if (i > 0) text.Write('\n');
                    var target = targets[i];
                    if (!target.Set.IsTruncated)
                    {
                        Output.CsvResultWriter.Write(text, target.Set);
                        count += target.Set.Rows.Count;
                    }
                    else
                    {
                        count += await target.Session.StreamResultSetAsync(target.Batch, target.Index, new Output.CsvRowWriter(text), new QueryOptions(), token);
                    }
                }
                var result = CopyCsv(text.ToString(), count, targets.Count);
                OnUi(() => Log(result));
            }
            catch (Exception ex)
            {
                // Cancelling stops the command on the server, which SqlClient may report as an error.
                if (ex is OperationCanceledException || token.IsCancellationRequested) throw new OperationCanceledException(token);
                OnUi(() => Log($"✗ Copy failed: {ex.Message}"));
            }
        }, cancellable: true, queued: "the copy");
    }

    private string CopyCsv(string csv, long rows, int resultSets = 1) =>
        Copy(csv)
            ? (resultSets == 1 ? $"Copied {rows} rows to the clipboard as CSV." : $"Copied {resultSets} result sets ({rows} rows) to the clipboard as CSV.")
            : CopyFailed;

    /// <summary>Copies the selected cell, or the cells selected with Shift+arrows as tab-separated rows, showing pending edits.</summary>
    private void CopyCells()
    {
        if (_tabs.Current.ResultSets.ElementAtOrDefault(_tabs.Current.ResultIndex) is not { } shown || shown.Set.Rows.Count == 0) return;
        var cells = _results.GetAllSelectedCells().Select(cell => (Row: cell.Y, Column: cell.X))
            .Where(cell => cell.Row < shown.Set.Rows.Count && cell.Column < shown.Set.Columns.Count).ToList();
        if (cells.Count == 0) return;
        var text = Output.CellCopy.Text(cells, (row, column) => shown.Edits is { } edits ? edits.Value(row, column) : shown.Set.Rows[row][column]);
        Log(!Copy(text) ? CopyFailed : cells.Count == 1 ? "Copied the cell to the clipboard." : $"Copied {cells.Count} cells to the clipboard.");
    }

    /// <summary>Puts the text on the system clipboard, or Terminal.Gui's where no tool is known (Windows).</summary>
    private bool Copy(string text) => _clipboard.Write(text) || App?.Clipboard?.TrySetClipboardData(text) == true;

    private const string CopyFailed = "✗ Could not copy: no clipboard tool found. Install wl-clipboard, xclip or xsel.";

    /// <summary>Exports the database of the selected schema node (or the current one) with sqlpackage.</summary>
    private void ExportBacpac()
    {
        if (CurrentConnection() is not { } connection)
        {
            Log("Not connected. Pick a connection in [1] and press Enter.");
            return;
        }

        if (connection.Dialect.Provider != DatabaseProvider.SqlServer)
        {
            Log(BacpacOnly);
            return;
        }

        var database = _schema.SelectedObject switch
        {
            DatabaseNode node => node.Name,
            ObjectNode node => node.Database,
            _ => connection.Session.CurrentDatabase,
        };
        var suggested = Path.Combine(Environment.CurrentDirectory, $"{database}-{DateTime.Now:yyyyMMdd-HHmmss}.bacpac");
        if (FilePicker.Show(App!, $"Export {database}", "Export", suggested, ".bacpac") is not { } path) return;

        RunSqlPackage($"Exporting {database} to {path}…", $"Exported {database} to {path}.", token =>
            _bacpac.ExportAsync(connection.ConnectionString, database, path, line => OnUi(() => Log(line)), token), onCancel: null);
    }

    /// <summary>Imports a .bacpac as a new database with sqlpackage, then reloads the schema.</summary>
    private void ImportBacpac()
    {
        if (CurrentConnection() is not { } connection)
        {
            Log("Not connected. Pick a connection in [1] and press Enter.");
            return;
        }

        if (connection.Dialect.Provider != DatabaseProvider.SqlServer)
        {
            Log(BacpacOnly);
            return;
        }

        if (FilePicker.Show(App!, "Import .bacpac", "Import", Environment.CurrentDirectory + Path.DirectorySeparatorChar, ".bacpac") is not { } path) return;
        if (!File.Exists(path))
        {
            Log($"✗ File not found: {path}");
            return;
        }

        if (NameDialog.Show(App!, "Import .bacpac", "New database name (it must not exist or be empty):", NameDialog.DefaultDatabaseName(path)) is not { } database) return;

        RunSqlPackage($"Importing {path} as {database}…", $"Imported {path} as {database}.", async token =>
        {
            await _bacpac.ImportAsync(connection.ConnectionString, database, path, line => OnUi(() => Log(line)), token);
            OnUi(ReloadSchema);
        }, onCancel: $"The database {database} may exist partially imported.");
    }

    /// <summary>Runs sqlpackage in the background with its output in Messages; Ctrl+K cancels it.</summary>
    private void RunSqlPackage(string starting, string done, Func<CancellationToken, Task> run, string? onCancel)
    {
        RunInBackground(async token =>
        {
            OnUi(() => Log($"{starting} (Ctrl+K cancels)"));
            try
            {
                await run(token);
                OnUi(() => Log(done));
            }
            catch (BacpacException ex)
            {
                OnUi(() => Log($"✗ {ex.Message}"));
            }
            catch (OperationCanceledException) when (onCancel is not null)
            {
                OnUi(() => Log(onCancel));
                throw;
            }
        }, cancellable: true, queued: "sqlpackage");
    }

    private static void DeletePartial(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // The BOM lets Excel detect UTF-8, so accents and ñ survive opening the file.
    private static StreamWriter CsvFile(string path) =>
        new(path, append: false, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    private void ChangeRowLimit()
    {
        if (RowLimitDialog.Show(App!, _maxRows) is not { } limit) return;
        _maxRows = limit;
        Log(limit == 0 ? "Row limit: every row. Applies to the next run." : $"Row limit: {limit} rows. Applies to the next run.");
    }

    private void LogBatch(BatchResult result)
    {
        foreach (var message in result.Messages)
        {
            var line = result.Batch.StartLine + Math.Max(message.LineNumber, 1) - 1;
            Log(message.IsError ? $"✗ Msg {message.Number}, Level {message.Severity}, Line {line}: {message.Text}" : message.Text);
        }

        if (result.RecordsAffected >= 0) Log($"({result.RecordsAffected} rows affected)");
    }

    private void UpdateEditorTitle()
    {
        var tab = _tabs.Current;
        var dirty = tab.Script is not null && _editor.Text != tab.SavedText;
        var name = tab.Script is null && _tabs.Count == 1 ? string.Empty : $" · {tab.Name}{(dirty ? "*" : string.Empty)}";
        var connection = tab.ConnectionName is { } connectionName && _connections.TryGetValue(connectionName, out var current)
            ? $" · {connectionName} › {current.Session.CurrentDatabase}"
            : string.Empty;
        _panels[QueryPanel].Title = $"[4] Query{_tabs.Position}{name}{connection}";
    }

    /// <summary>Keeps the editor's text and cursor in the current tab, before another one shows or tabs are checked.</summary>
    private void StoreTab()
    {
        _tabs.Current.Text = _editor.Text;
        _tabs.Current.Cursor = _editor.InsertionPoint;
    }

    /// <summary>
    /// After <see cref="ConsoleAutosaveDelay"/> of no further edits, every dirty console tab saves itself — not just
    /// the current one, since switching tabs inside the delay would otherwise leave the one armed for stranded.
    /// </summary>
    private void ArmConsoleAutosave()
    {
        if (!_tabs.Current.IsConsole || App is null) return;
        _consoleAutosaveDeadline = DateTime.UtcNow + ConsoleAutosaveDelay;
        if (_consoleAutosaveArmed) return;
        _consoleAutosaveArmed = true;
        App.AddTimeout(ConsoleAutosaveDelay, CheckConsoleAutosave);
    }

    private bool CheckConsoleAutosave()
    {
        var left = _consoleAutosaveDeadline - DateTime.UtcNow;
        if (left > TimeSpan.Zero)
        {
            App?.AddTimeout(left, CheckConsoleAutosave);
            return false;
        }

        _consoleAutosaveArmed = false;
        _tabs.Current.Text = _editor.Text;
        foreach (var tab in _tabs.All.Where(tab => tab.IsConsole && tab.IsDirty)) AutosaveConsole(tab);
        return false;
    }

    /// <summary>Writes a console tab's text to disk without announcing it, the way an explicit Ctrl+S does.</summary>
    private void AutosaveConsole(QueryTab tab)
    {
        if (tab.Script is not { } script) return;
        try
        {
            script.Save(tab.Text);
            tab.SavedText = tab.Text;
            if (tab == _tabs.Current) UpdateEditorTitle();
        }
        catch (IOException)
        {
            // Best-effort: a problem worth telling the user about will show up on the next explicit Ctrl+S.
        }
    }

    /// <summary>Puts the current tab's text, cursor and last results in the editor and results panel.</summary>
    private void ShowTab()
    {
        var tab = _tabs.Current;
        if (_editor.Text != tab.Text) _editor.Text = tab.Text;
        _editor.InsertionPoint = tab.Cursor;
        // Another text: vim starts over in normal mode, with no undo steps from the tab before.
        _editor.ForgetVimHistory();
        if (_editor.VimEnabled) _editor.Vim.Reset();
        ShowResultSet(tab.ResultIndex);
        // The editor highlights and completes in the dialect of the connection the tab is on.
        _editor.Dialect = DialectFor(tab.ConnectionName);
        if (CurrentConnection() is { } connection) ShowDatabases(connection.Catalog.Databases, connection.Session);
        else _schema.ClearObjects();
        UpdateEditorTitle();
        _editor.SetNeedsDraw();
    }

    /// <summary>Alt+PageDown and Alt+PageUp show the next and previous query, like ] and [ do for result sets.</summary>
    private void SwitchTab(int step)
    {
        if (_tabs.Count == 1) return;
        StoreTab();
        _tabs.Select(_tabs.Index + step);
        ShowTab();
        FocusPanel(QueryPanel);
    }

    /// <summary>Ctrl+T opens an empty untitled query.</summary>
    private void NewTab()
    {
        StoreTab();
        _tabs.Add();
        ShowTab();
        FocusPanel(QueryPanel);
    }

    /// <summary>Generated SQL opens in a new tab, so it never replaces a query.</summary>
    private void OpenInNewTab(string text)
    {
        // Generated SQL belongs to the connection it was made from, so its tab runs there too.
        var connection = _tabs.Current.ConnectionName;
        StoreTab();
        _tabs.Open(null, text).ConnectionName = connection;
        ShowTab();
    }

    /// <summary>Ctrl+W closes the current query, asking first when it has unsaved text; the last leaves an empty one.</summary>
    private void CloseTab()
    {
        StoreTab();
        var tab = _tabs.Current;
        if (tab.HasUnsavedText && !ConfirmDialog.Show(App!, "Unsaved changes", $"Discard unsaved changes in {tab.Name}?", "Discard", confirmIsDefault: false)) return;
        DiscardTab();
    }

    private void DiscardTab()
    {
        var tab = _tabs.Current;
        _tabs.Close();
        ShowTab();
        if (tab.Script is { } script) Log($"Closed {script.Path}.");
    }

    private void PromptOpenScript()
    {
        var directory = _tabs.Current.Script is not { } current ? Environment.CurrentDirectory : Path.GetDirectoryName(current.Path)!;
        if (FilePicker.Show(App!, "Open script", "Open", directory + Path.DirectorySeparatorChar, ".sql") is not { } path) return;
        OpenScriptFile(path);
    }

    /// <summary>Enter on a script opens it; on a folder it expands or collapses.</summary>
    private void OpenSelectedFile()
    {
        if (_files.SelectedObject is not { } node) return;
        if (node.IsDirectory)
        {
            if (_files.IsExpanded(node)) _files.Collapse(node);
            else _files.Expand(node);
        }
        else
        {
            OpenScriptFile(node.Path);
        }
    }

    /// <summary>
    /// Ctrl+V in a text input pastes the system clipboard through the same path as a terminal paste. Terminal.Gui reads
    /// the clipboard only with xclip, which cannot see a Wayland session's clipboard; when no tool can read it, the key
    /// is left to Terminal.Gui (which handles Windows itself).
    /// </summary>
    private bool PasteFromClipboard()
    {
        if (App?.Navigation?.GetFocused() is not (TextView { ReadOnly: false } or TextField)) return false;
        if (_clipboard.Read() is not { Length: > 0 } text) return false;
        App.RaisePasteEvent(text);
        return true;
    }

    /// <summary>
    /// After a dialog closes, Terminal.Gui 2.5 records the view under it as focused using its direct focused subview
    /// (a panel) instead of its most focused one (the editor). Keys still reach the editor through the focus chain, but
    /// a terminal paste goes to the recorded view, which has nothing to paste into, and was lost until focus moved.
    /// Focusing the real view again records it.
    /// </summary>
    private void RestoreNavigationFocus()
    {
        if (App?.TopRunnableView is not View top || top.MostFocused is not { } focused || App.Navigation?.GetFocused() == focused) return;
        focused.HasFocus = false;
        focused.SetFocus();
    }

    /// <summary>
    /// Feeds a key to the <see cref="PasteRecovery"/>; true when it took the key, to replay later or as pasted text. While
    /// earlier keys wait to be replayed, later ones queue behind them so the order is kept.
    /// </summary>
    private bool RecoverPaste(Key key)
    {
        if (_replay.Count > 0)
        {
            _replay.Enqueue(key);
            return true;
        }

        var outcome = _pasteRecovery.Feed(key);
        if (!outcome.Held && outcome.Release.Count == 0 && outcome.Paste is null) return false;
        ApplyRecovery(outcome, outcome.Held ? null : key);
        return true;
    }

    private void OnSequenceSwallowed(object? sender, string sequence)
    {
        _pasteRecovery.Swallowed(sequence);
        ArmRecovery();
    }

    private void OnSequenceSkipped() => ApplyRecovery(_pasteRecovery.End(), null);

    private void ApplyRecovery(PasteRecovery.Outcome outcome, Key? pass)
    {
        if (outcome.Paste is { Length: > 0 } text) App?.RaisePasteEvent(text);
        foreach (var key in outcome.Release) _replay.Enqueue(key);
        if (pass is not null) _replay.Enqueue(pass);
        if (_replay.Count > 0 && !_draining)
        {
            _draining = true;
            QueueDrain();
        }

        ArmRecovery();
    }

    private void DrainReplay()
    {
        if (!_replay.TryDequeue(out var held))
        {
            _draining = false;
            return;
        }

        // Queued before the replay, so a dialog this key opens runs the next one inside its own loop.
        QueueDrain();
        var key = new Key(held) { Handled = false };
        _replaying.Add(key);
        try
        {
            App?.Keyboard.RaiseKeyDownEvent(key);
        }
        finally
        {
            _replaying.Remove(key);
        }
    }

    /// <summary>On the next UI turn: Invoke runs right away on the UI thread, which replayed the keys backwards.</summary>
    private void QueueDrain() => App?.AddTimeout(TimeSpan.Zero, () =>
    {
        DrainReplay();
        return false;
    });

    /// <summary>One timer at a time follows the recovery's wait; each key that extends it moves the deadline.</summary>
    private void ArmRecovery()
    {
        if (_pasteRecovery.Wait is not { } wait || App is null) return;
        _recoveryDeadline = DateTime.UtcNow + wait;
        if (_recoveryArmed) return;
        _recoveryArmed = true;
        App.AddTimeout(wait, CheckRecovery);
    }

    private bool CheckRecovery()
    {
        var left = _recoveryDeadline - DateTime.UtcNow;
        if (_pasteRecovery.Wait is not null && left > TimeSpan.Zero)
        {
            App?.AddTimeout(left, CheckRecovery);
            return false;
        }

        _recoveryArmed = false;
        ApplyRecovery(_pasteRecovery.Expire(), null);
        return false;
    }

    private void StartFileSearch()
    {
        _fileQuery = string.Empty;
        _fileMatches = [];
        _fileSearchStart = _files.SelectedObject;
        UpdateFileSearch();
    }

    /// <summary>Keys while typing a / search: text extends the query, Enter keeps the match, Esc goes back.</summary>
    private void SearchFilesKey(Key key)
    {
        if (key == Key.Esc || (key == Key.Backspace && _fileQuery!.Length == 0))
        {
            _fileSearchCancellation?.Cancel();
            _fileQuery = null;
            _fileMatches = [];
            if (_fileSearchStart is { } start) _files.GoTo(start);
        }
        else if (key == Key.Enter)
        {
            _fileQuery = null;
        }
        else if (key == Key.Backspace)
        {
            _fileQuery = _fileQuery![..^1];
            Search();
        }
        else if (!key.IsCtrl && !key.IsAlt && key.AsRune.Value >= ' ')
        {
            _fileQuery += key.AsRune.ToString();
            Search();
        }

        UpdateFileSearch();

        // Off the UI thread, so typing never waits for the disk; each key cancels the search of the previous one.
        void Search()
        {
            _fileSearchCancellation?.Cancel();
            var cancellation = _fileSearchCancellation = new CancellationTokenSource();
            var (roots, query) = (_fileRoots.ToList(), _fileQuery!);
            _fileMatches = [];
            _ = Task.Run(() =>
            {
                IReadOnlyList<FileNode> matches = [.. roots.SelectMany(root => FileSearch.Matches(root, query, cancellation.Token))];
                OnUi(() =>
                {
                    if (cancellation.IsCancellationRequested || _fileQuery != query) return;
                    _fileMatches = matches;
                    if (matches.Count > 0) ShowFileMatch(0);
                    else UpdateFileSearch();
                });
            });
        }
    }

    /// <summary>Selects a match, expanding the folders above it.</summary>
    private void ShowFileMatch(int index)
    {
        _fileMatch = index;
        var match = _fileMatches[index];
        if (FileSearch.RootOf(_fileRoots, match) is { } root)
        {
            foreach (var folder in FileSearch.Ancestors(root, match)) _files.Expand(folder);
        }

        _files.GoTo(match);
        UpdateFileSearch();
    }

    /// <summary>The files panel title shows the query while typing and the match position while n/N can move.</summary>
    private void UpdateFileSearch()
    {
        var position = _fileMatches.Count > 0 ? $" {_fileMatch + 1}/{_fileMatches.Count}" : _fileQuery is { Length: > 0 } ? " no match" : string.Empty;
        _panels[FilesPanel].Title = _fileQuery is not null ? $"[2] Files · /{_fileQuery}{position}"
            : _fileMatches.Count > 0 ? $"[2] Files ·{position}" : _fileRoots.Count == 0 ? "[2] Files · o to add" : "[2] Files";
        UpdateHints();
    }

    /// <summary>Picks a folder to add to the files panel, starting from the selected one.</summary>
    private void OpenFolder()
    {
        var start = (_files.SelectedObject is { IsDirectory: true } selected ? selected.Path : null) ?? _fileRoots.FirstOrDefault()?.Path ?? Environment.CurrentDirectory;
        if (FilePicker.ShowFolder(App!, "Add folder", "Add", start.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar) is not { } folder) return;
        AddFolder(folder, save: true);
        Log($"Added {folder} to [2]; it stays there in the next sessions until you remove it with d.");
    }

    private void ReloadFiles()
    {
        _files.RebuildTree();
        _files.SetNeedsDraw();
    }

    private void OpenScriptFile(string path)
    {
        try
        {
            var (script, text) = ScriptFile.Open(path);
            OpenScript(script, text);
            Log(File.Exists(script.Path) ? $"Opened {script.Path}." : $"New file {script.Path}; Ctrl+S creates it.");
            FocusPanel(QueryPanel);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log($"✗ Could not open {path}: {ex.Message}");
        }
    }

    /// <summary>Saves the open script, asking for a path the first time.</summary>
    /// <summary>
    /// Saves the current tab, asking for a path the first time; with <paramref name="path"/> (:w path) it saves there,
    /// refusing to replace another existing file unless <paramref name="overwrite"/>. True when it saved.
    /// </summary>
    private bool SaveScript(string? path = null, bool overwrite = false)
    {
        var tab = _tabs.Current;
        var script = tab.Script;
        try
        {
            if (path is not null)
            {
                var target = ScriptFile.Open(path).Script;
                if (File.Exists(target.Path) && target.Path != script?.Path && !overwrite)
                {
                    Log($"✗ E13: File exists (add ! to override): {target.Path}");
                    return false;
                }

                script = target;
            }
            else if (script is null)
            {
                var suggested = Path.Combine(Environment.CurrentDirectory, "query.sql");
                if (FilePicker.Show(App!, "Save script", "Save", suggested, ".sql") is not { } picked) return false;
                script = ScriptFile.Open(picked).Script;
                if (File.Exists(script.Path) && !ConfirmDialog.Show(App!, "Save script", $"Overwrite {script.Name}?", "Overwrite", confirmIsDefault: false)) return false;
            }

            var text = _editor.Text;
            script.Save(text);
            tab.Script = script;
            tab.Text = text;
            tab.SavedText = text;
            UpdateEditorTitle();
            Log($"Saved {script.Path}.");
            // A script saved as a new file shows up in the files panel.
            ReloadFiles();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log($"✗ Could not save: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Ctrl+Shift+S: writes the selection, or the whole console/script, to a file the user picks — unlike
    /// <see cref="SaveScript"/>, this never retargets the current tab, so a console stays the console. Starts
    /// browsing from a saved folder, when there is one, instead of the current directory.
    /// </summary>
    private void SaveQueryToFile()
    {
        var tab = _tabs.Current;
        var selection = string.IsNullOrEmpty(_editor.SelectedText) ? null : _editor.SelectedText;
        // The last run only counts as a choice when it differs from what the other two would save.
        var lastRun = tab.LastRunScript is { } run && run != selection && run != _editor.Text ? run : null;
        var scope = SaveQueryScope.All;
        if (selection is not null || lastRun is not null)
        {
            if (SaveQueryDialog.Show(App!, selection?.Length, lastRun, tab.IsConsole ? "Whole console" : "Whole query") is not { } chosen) return;
            scope = chosen;
        }

        var text = scope switch
        {
            SaveQueryScope.Selection => selection!,
            SaveQueryScope.LastRun => lastRun!,
            _ => _editor.Text,
        };
        var folders = _folders.Load();
        string startDirectory;
        if (folders.Count == 0)
        {
            startDirectory = Environment.CurrentDirectory;
        }
        else if (folders.Count == 1)
        {
            startDirectory = folders[0];
        }
        else
        {
            if (ListPickerDialog.Show(App!, "Save to folder", "Choose", [.. folders], 0) is not { } index) return;
            startDirectory = folders[index];
        }

        var suggested = Path.Combine(startDirectory, "query.sql");
        if (FilePicker.Show(App!, "Save query", "Save", suggested, ".sql") is not { } picked) return;
        try
        {
            var script = ScriptFile.Open(picked).Script;
            if (File.Exists(script.Path) && !ConfirmDialog.Show(App!, "Save query", $"Overwrite {script.Name}?", "Overwrite", confirmIsDefault: false)) return;
            script.Save(text);
            Log($"Saved {script.Path}.");
            ReloadFiles();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log($"✗ Could not save: {ex.Message}");
        }
    }

    /// <summary>The live connection of <paramref name="tab"/>, resolved by name so a reconnect is picked up even by a
    /// query already queued when it happens.</summary>
    private IDatabaseSession RequireSession(QueryTab tab) =>
        tab.ConnectionName is { } name && _connections.TryGetValue(name, out var connection) ? connection.Session : throw new InvalidOperationException("Not connected.");

    /// <summary>The current tab's live connection, or null when it is not connected to one.</summary>
    private Connection? CurrentConnection() =>
        _tabs.Current.ConnectionName is { } name && _connections.TryGetValue(name, out var connection) ? connection : null;

    /// <summary>The dialect of the connection a tab is on; SQL Server until that tab connects.</summary>
    private SqlDialect DialectFor(string? connectionName) =>
        connectionName is not null && _connections.TryGetValue(connectionName, out var connection) ? connection.Dialect : SqlDialect.SqlServer;

    private static string Engine(SqlDialect dialect) => dialect.Provider == DatabaseProvider.Postgres ? "PostgreSQL" : "SQL Server";

    private const string BacpacOnly = "✗ export/import (.bacpac) is SQL Server only.";

    /// <summary>
    /// A live connection: its session, the connection string sqlpackage needs (it opens its own), its catalog, and the
    /// dialect its SQL is written in.
    /// </summary>
    private sealed record Connection(IDatabaseSession Session, string ConnectionString, SchemaCatalog Catalog, SqlDialect Dialect);

    /// <summary>Every message also goes to the activity log on disk.</summary>
    private void Log(string text)
    {
        WriteActivity(text);
        _messages.Text = string.IsNullOrEmpty(_messages.Text) ? text : $"{_messages.Text}\n{text}";
        _messages.MoveEnd();
    }

    /// <summary>A log that cannot be written is reported once; the work goes on.</summary>
    private void WriteActivity(string text)
    {
        if (_activity.Write("tui", text) || _activityFailed) return;
        _activityFailed = true;
        Log($"Could not write the activity log in {_activity.Directory}.");
    }

    private void OnUi(Action action) => App?.Invoke(action);

    /// <summary>Runs database work off the UI thread; one operation at a time across every connection, not just this one.</summary>
    /// <summary>
    /// Queues work on the connection after the operations asked before it. A <paramref name="cancellable"/> one stops on
    /// Ctrl+K, waiting or running; one with a <paramref name="queued"/> label says so when it has to wait.
    /// </summary>
    private void RunInBackground(Func<CancellationToken, Task> work, bool cancellable = false, Action? onError = null, string? queued = null)
    {
        if (queued is not null && _operations.IsBusy) Log($"Queued: {queued} starts when the current operation ends (Ctrl+K cancels).");
        _ = Run();

        async Task Run()
        {
            try
            {
                await _operations.Run(work, cancellable).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                OnUi(() =>
                {
                    onError?.Invoke();
                    Log(ex is OperationCanceledException ? "Cancelled." : $"✗ {ex.Message}");
                });
            }
        }
    }
}
