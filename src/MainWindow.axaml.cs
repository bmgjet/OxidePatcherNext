using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.TextMate;
using Mono.Cecil;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Patcher.Common;
using Oxide.Patcher.Docs;
using Oxide.Patcher.Fields;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Modifiers;
using Oxide.Patcher.Patching;
using Oxide.Patcher.Ui;
using TextMateSharp.Grammars;
using TextMateInstallation = AvaloniaEdit.TextMate.TextMate.Installation;

namespace Oxide.Patcher;

public partial class MainWindow : Window
{
    private static readonly RegistryOptions TextMateRegistry = new(ThemeName.DarkPlus);
    private const string RawEditorKey = "raw-project-editor";
    private readonly PatcherSession _session = new();
    private readonly PatcherSettings _settings;
    private readonly Dictionary<object, TabEntry> _tabs = new();
    private readonly List<TextMateInstallation> _textMateInstallations = new();
    private bool _busy;
    private string _logProgressLabel = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        Opened += (_, _) => FitToWorkingArea();
        _settings = PatcherSettings.Load();

        SearchBox.TextChanged += (_, _) => RefreshTree();
        FlaggedOnlyCheck.IsCheckedChanged += (_, _) => RefreshTree();
        ObjectTree.SelectionChanged += ObjectTree_SelectionChanged;
        ObjectTree.AddHandler(PointerPressedEvent, ObjectTree_PointerPressed, RoutingStrategies.Tunnel);
        FlaggedList.SelectionChanged += FlaggedList_SelectionChanged;
        PatcherContext.LogMessage += OnEngineLog;
        PatcherContext.ErrorReported += OnEngineError;
        KeyDown += MainWindow_KeyDown;
        Closed += MainWindow_Closed;

        UpdateActionState();
    }

    private void FitToWorkingArea()
    {
        Screen? screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null)
        {
            return;
        }

        PixelRect area = screen.WorkingArea;
        double scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        double maxWidth = Math.Max(MinWidth, area.Width / scale - 24);
        double maxHeight = Math.Max(MinHeight, area.Height / scale - 24);

        Width = Math.Min(Width, maxWidth);
        Height = Math.Min(Height, maxHeight);

        int pixelWidth = (int)Math.Round(Width * scale);
        int pixelHeight = (int)Math.Round(Height * scale);
        int x = area.X + Math.Max(0, (area.Width - pixelWidth) / 2);
        int y = area.Y + Math.Max(0, (area.Height - pixelHeight) / 2);
        Position = new PixelPoint(x, y);
    }

    public async Task OpenProjectAsync(string path, string? serverFolder = null)
    {
        if (_busy)
        {
            return;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowAsync(this, ex.Message, "Invalid project path", true);
            return;
        }

        if (!File.Exists(fullPath))
        {
            await MessageDialog.ShowAsync(this, $"The project file does not exist:\n{fullPath}", "Project not found", true);
            return;
        }

        bool needsServerFolder = false;
        SetBusy(true, $"Opening {Path.GetFileName(fullPath)}...");

        try
        {
            await Task.Run(() => _session.Load(fullPath, serverFolder));

            _settings.AddRecentProject(fullPath);
            if (Directory.Exists(_session.EffectiveTargetDirectory))
            {
                _settings.AddRecentServerFolder(_session.EffectiveTargetDirectory);
            }

            _settings.Save();
            UpdateProjectHeader();
            RefreshTree();
            RefreshFlaggedList();
            RenderVerification(_session.LastVerification);
            AppendLog($"Opened project: {fullPath}");

            int flagged = CountFlagged();
            StatusText.Text = _session.Loader == null
                ? "Project loaded, but its server folder is missing."
                : $"Project opened. {flagged} flagged item(s).";

            needsServerFolder = _session.Project != null && _session.Loader == null;
        }
        catch (Exception ex)
        {
            AppendLog($"ERROR: {ex.Message}");
            StatusText.Text = "The project could not be opened.";
            await MessageDialog.ShowAsync(this, ex.Message, "Open project failed", true);
        }
        finally
        {
            SetBusy(false);
        }

        if (needsServerFolder)
        {
            await PromptForServerFolderAsync();
        }
    }

    private async void OpenProject_Click(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open Oxide project",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Oxide project")
                {
                    Patterns = new[] { "*.opj" }
                }
            }
        });

        if (files.Count > 0)
        {
            await OpenProjectAsync(files[0].Path.LocalPath);
        }
    }

    private async void GithubOpj_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        string? path = await GithubOpjWindow.ShowAsync(this);
        if (path == null)
        {
            return;
        }

        AppendLog($"Downloaded GitHub project: {path}");
        await OpenProjectAsync(path);
    }

    private void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (_session.Project == null)
        {
            StatusText.Text = "No project is open.";
            return;
        }

        _session.Save();
        _settings.Save();
        AppendLog("Project saved.");
        StatusText.Text = "Project saved.";
    }

    private async void SaveAs_Click(object? sender, RoutedEventArgs e)
    {
        if (_session.Project == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project before saving it.", "No project", true);
            return;
        }

        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save project as",
            SuggestedFileName = string.IsNullOrWhiteSpace(_session.ProjectPath)
                ? "Rust.opj"
                : Path.GetFileName(_session.ProjectPath),
            DefaultExtension = "opj",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("Oxide project")
                {
                    Patterns = new[] { "*.opj" }
                }
            }
        });

        if (file == null)
        {
            return;
        }

        string path = file.Path.LocalPath;
        if (!path.EndsWith(".opj", StringComparison.OrdinalIgnoreCase))
        {
            path += ".opj";
        }

        SetBusy(true, "Saving project as...");
        try
        {
            await Task.Run(() => _session.SaveAs(path));
            _settings.AddRecentProject(path);
            _settings.Save();
            UpdateProjectHeader();
            AppendLog($"Project saved as: {path}");
            StatusText.Text = $"Project saved as {path}.";
        }
        catch (Exception ex)
        {
            AppendLog($"ERROR: {ex.Message}");
            StatusText.Text = "Save As failed.";
            await MessageDialog.ShowAsync(this, ex.Message, "Save As failed", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ChangeServerFolder_Click(object? sender, RoutedEventArgs e)
    {
        await ChangeServerFolderAsync();
    }

    private async Task ChangeServerFolderAsync()
    {
        if (_session.Project == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project before changing its server folder.", "No project", true);
            return;
        }

        string? folder = await PickServerFolderAsync("Select the Rust managed folder");
        if (folder == null)
        {
            return;
        }

        await ApplyServerFolderAsync(folder);
    }

    private async Task ApplyServerFolderAsync(string folder)
    {
        if (_session.Project == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project before changing its server folder.", "No project", true);
            return;
        }

        SetBusy(true, "Changing server folder...");
        try
        {
            await Task.Run(() => _session.ChangeServerFolder(folder));
            _settings.AddRecentServerFolder(folder);
            _settings.Save();
            UpdateProjectHeader();
            RefreshTree();
            RefreshFlaggedList();
            RenderVerification(_session.LastVerification);
            StatusText.Text = $"Server folder set to {_session.EffectiveTargetDirectory}.";
            AppendLog($"Server folder changed to: {_session.EffectiveTargetDirectory}");
        }
        catch (Exception ex)
        {
            AppendLog($"ERROR: {ex.Message}");
            StatusText.Text = "The server folder could not be changed.";
            await MessageDialog.ShowAsync(this, ex.Message, "Change server folder failed", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void UpdateServer_Click(object? sender, RoutedEventArgs e)
    {
        await UpdateServerAsync();
    }

    private async Task UpdateServerAsync()
    {
        bool hasProject = _session.Project != null;
        SteamCmdUpdateResult? result = await SteamCmdWindow.ShowAsync(
            this,
            _settings,
            hasProject ? _session.EffectiveTargetDirectory : null,
            hasProject);

        if (result == null)
        {
            return;
        }

        AppendLog($"SteamCMD update finished with exit code {result.ExitCode}.");
        if (result.Success)
        {
            StatusText.Text = $"Rust server updated on the {result.Branch} branch.";
            if (result.UseManagedDirectory &&
                !string.IsNullOrWhiteSpace(result.ManagedDirectory) &&
                _session.Project != null)
            {
                await ApplyServerFolderAsync(result.ManagedDirectory);
            }
        }
        else
        {
            StatusText.Text = $"Rust server update failed with exit code {result.ExitCode}.";
        }
    }

    private async Task PromptForServerFolderAsync()
    {
        string target = _session.Project?.TargetDirectory ?? string.Empty;
        string message = string.IsNullOrWhiteSpace(target)
            ? "This project does not specify a server folder. Select the folder that contains the server's managed assemblies now?"
            : $"The server folder '{target}' does not exist. Select the folder that contains the server's managed assemblies now?";

        bool choose = await MessageDialog.ShowAsync(this, message, "Server folder required", confirm: true);
        if (choose)
        {
            await ChangeServerFolderAsync();
        }
    }

    private async void AddAssembly_Click(object? sender, RoutedEventArgs e)
    {
        if (_session.Project == null || _session.ProjectPath == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project before adding an assembly.", "No project", true);
            return;
        }

        if (_session.Loader == null)
        {
            await MessageDialog.ShowAsync(this, "Set a valid server folder before adding assemblies.", "Server folder required", true);
            return;
        }

        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add assembly to project",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("Assemblies")
                {
                    Patterns = new[] { "*.dll", "*.exe" }
                }
            }
        });

        if (files.Count == 0)
        {
            return;
        }

        string selected = files[0].Path.LocalPath;
        string fileName = Path.GetFileName(selected);
        string targetDirectory = _session.EffectiveTargetDirectory;
        string selectedDirectory = Path.GetDirectoryName(selected) ?? string.Empty;

        if (!string.Equals(
                Path.GetFullPath(selectedDirectory).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(targetDirectory).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
        {
            bool copy = await MessageDialog.ShowAsync(
                this,
                $"The selected assembly is outside the project's server folder.\n\nCopy it to:\n{targetDirectory}?",
                "Copy assembly",
                confirm: true);

            if (!copy)
            {
                return;
            }

            try
            {
                File.Copy(selected, Path.Combine(targetDirectory, fileName), true);
            }
            catch (Exception ex)
            {
                await MessageDialog.ShowAsync(this, ex.Message, "Copy failed", true);
                return;
            }
        }

        _session.AddManifest(fileName);
        UpdateProjectHeader();
        RefreshTree();
        RefreshFlaggedList();
        RenderVerification(_session.LastVerification);
        StatusText.Text = $"Added assembly {fileName}.";
        AppendLog($"Added assembly to project: {fileName}");
    }

    private async void AddHook_Click(object? sender, RoutedEventArgs e)
    {
        await AddHookAsync();
    }

    private async Task AddHookAsync()
    {
        if (_session.Project == null || _session.Loader == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project with a valid server folder before adding a hook.", "No project assemblies", true);
            return;
        }

        Hook? hook = await NewHookWindow.ShowAsync(this, _session);
        if (hook == null)
        {
            return;
        }

        Manifest? manifest = _session.Project.GetManifest(hook.AssemblyName);
        if (manifest == null)
        {
            await MessageDialog.ShowAsync(this, $"The assembly '{hook.AssemblyName}' is not part of this project.", "Add hook failed", true);
            return;
        }

        if (manifest.Hooks.Any(h => string.Equals(h.Name, hook.Name, StringComparison.OrdinalIgnoreCase)))
        {
            await MessageDialog.ShowAsync(this, $"A hook named '{hook.Name}' already exists in {manifest.AssemblyName}.", "Duplicate hook", true);
            return;
        }

        manifest.Hooks.Add(hook);
        _session.Save();
        UpdateProjectHeader();
        RefreshTree();
        RefreshFlaggedList();
        ShowHook(hook);
        StatusText.Text = $"Added hook {hook.Name}.";
        AppendLog($"Added hook '{hook.Name}' to {manifest.AssemblyName}.");
    }

    private async void BrowseTypes_Click(object? sender, RoutedEventArgs e)
    {
        await BrowseTypesAsync();
    }

    private async Task BrowseTypesAsync()
    {
        if (_session.Project == null || _session.Loader == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project with a valid server folder before browsing assemblies.", "No project assemblies", true);
            return;
        }

        TypeBrowserResult? result = await TypeBrowserWindow.ShowAsync(this, _session);
        if (result == null)
        {
            return;
        }

        Manifest manifest = result.Manifest;
        if (result.Action == TypeBrowserAction.AddField)
        {
            string name = UniqueFieldName(manifest);
            Field field = new(result.Type, manifest.AssemblyName)
            {
                Name = name
            };
            manifest.Fields.Add(field);
            _session.Save();
            UpdateProjectHeader();
            RefreshTree();
            RefreshFlaggedList();
            ShowField(field);
            StatusText.Text = $"Added injected field {field.TypeName}::{field.Name}.";
            AppendLog($"Added injected field '{field.TypeName}::{field.Name}'.");
            return;
        }

        Modifier? modifier = result.Member switch
        {
            TypeDefinition type => new Modifier(type, manifest.AssemblyName),
            MethodDefinition method => new Modifier(method, manifest.AssemblyName),
            FieldDefinition field => new Modifier(field, manifest.AssemblyName),
            PropertyDefinition property => new Modifier(property, manifest.AssemblyName),
            _ => null
        };

        if (modifier == null)
        {
            await MessageDialog.ShowAsync(this, "Select a loaded type or member before adding a modifier.", "Add modifier failed", true);
            return;
        }

        if (manifest.Modifiers.Any(m => string.Equals(m.Name, modifier.Name, StringComparison.OrdinalIgnoreCase)))
        {
            await MessageDialog.ShowAsync(this, $"A modifier named '{modifier.Name}' already exists in {manifest.AssemblyName}.", "Duplicate modifier", true);
            return;
        }

        manifest.Modifiers.Add(modifier);
        _session.Save();
        UpdateProjectHeader();
        RefreshTree();
        RefreshFlaggedList();
        ShowModifier(modifier);
        StatusText.Text = $"Added modifier {modifier.Name}.";
        AppendLog($"Added modifier '{modifier.Name}' to {manifest.AssemblyName}.");
    }

    private static string UniqueFieldName(Manifest manifest)
    {
        string name = "NewField";
        int index = 1;
        while (manifest.Fields.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            name = $"NewField{++index}";
        }

        return name;
    }

    private async void SearchHooks_Click(object? sender, RoutedEventArgs e)
    {
        await SearchHooksAsync();
    }

    private async Task SearchHooksAsync()
    {
        if (_session.Project == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project before searching hooks.", "No project", true);
            return;
        }

        Hook? hook = await HookSearchWindow.ShowAsync(this, _session, SearchBox.Text?.Trim());
        if (hook != null)
        {
            ShowHook(hook);
            StatusText.Text = $"Selected hook {hook.Name}.";
        }
    }

    private async void FindMethod_Click(object? sender, RoutedEventArgs e)
    {
        await FindMethodAsync();
    }

    private async Task FindMethodAsync()
    {
        if (_session.Project == null || _session.Loader == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project with a valid server folder before searching methods.", "No project assemblies", true);
            return;
        }

        MethodLookup? lookup = await FindMethodWindow.ShowAsync(this, _session, SearchBox.Text?.Trim());
        if (lookup == null)
        {
            return;
        }

        await OpenMethodTabAsync(lookup);
    }

    private async void RawEditor_Click(object? sender, RoutedEventArgs e)
    {
        await OpenRawEditorAsync();
    }

    private async Task OpenRawEditorAsync()
    {
        if (_session.Project == null || _session.ProjectPath == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project before using the raw editor.", "No project", true);
            return;
        }

        if (_tabs.TryGetValue(RawEditorKey, out TabEntry? existing))
        {
            EditorTabs.SelectedItem = existing.Tab;
            return;
        }

        string path = _session.ProjectPath;
        string text;
        try
        {
            text = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex)
        {
            await MessageDialog.ShowAsync(this, ex.Message, "Read project failed", true);
            return;
        }

        OpenTab(RawEditorKey, $"Raw OPJ - {Path.GetFileName(path)}", BuildRawProjectEditor(text));
        StatusText.Text = $"Editing raw project JSON for {path}.";
        AppendLog($"Opened raw project JSON: {path}");
    }

    private Control BuildRawProjectEditor(string jsonText)
    {
        TextBox searchBox = new() { Watermark = "Find in project JSON" };
        Button findButton = new() { Content = "Find Next" };
        TextBox lineBox = new() { Watermark = "Line", Width = 90 };
        Button goToLineButton = new() { Content = "Go to Line" };
        int lastErrorLine = 0;
        TextBlock statusText = new()
        {
            Text = "Edit the project JSON directly, then validate or save. Saving reloads the project.",
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        };

        TextEditor editor = CreateCodeBox(jsonText, json: true);
        editor.IsReadOnly = false;
        editor.MinHeight = 300;

        Grid searchBar = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"),
            Margin = new Thickness(0, 0, 0, 8)
        };
        searchBox.Margin = new Thickness(0, 0, 8, 0);
        searchBar.Children.Add(searchBox);
        Grid.SetColumn(findButton, 1);
        searchBar.Children.Add(findButton);
        lineBox.Margin = new Thickness(8, 0, 8, 0);
        Grid.SetColumn(lineBox, 2);
        searchBar.Children.Add(lineBox);
        Grid.SetColumn(goToLineButton, 3);
        searchBar.Children.Add(goToLineButton);

        void GoToRequestedLine()
        {
            if (int.TryParse(lineBox.Text?.Trim(), out int lineNumber))
            {
                GoToRawLine(editor, lineNumber, statusText);
            }
            else
            {
                statusText.Text = "Enter a valid line number.";
                statusText.Foreground = new SolidColorBrush(Color.Parse("#E0A956"));
                lineBox.Focus();
            }
        }

        Grid body = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto")
        };
        body.Children.Add(searchBar);
        Grid.SetRow(editor, 1);
        body.Children.Add(editor);
        Grid.SetRow(statusText, 2);
        body.Children.Add(statusText);

        findButton.Click += (_, _) => FindNextRawMatch(editor, searchBox, statusText);
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                FindNextRawMatch(editor, searchBox, statusText);
            }
        };
        goToLineButton.Click += (_, _) => GoToRequestedLine();
        lineBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                GoToRequestedLine();
            }
        };
        statusText.DoubleTapped += (_, _) =>
        {
            if (lastErrorLine > 0)
            {
                GoToRawLine(editor, lastErrorLine, statusText);
            }
        };

        Button validate = new() { Content = "Validate" };
        validate.Click += (_, _) =>
        {
            statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
            if (ValidateRawProject(editor.Text ?? string.Empty, out string error, out int errorLine))
            {
                lastErrorLine = 0;
                statusText.Text = "Project JSON is valid.";
                statusText.Foreground = new SolidColorBrush(Color.Parse("#55B86A"));
            }
            else
            {
                lastErrorLine = errorLine;
                statusText.Text = errorLine > 0
                    ? $"{error}  Double-click this message or use Go to Line."
                    : error;
                statusText.Foreground = new SolidColorBrush(Color.Parse("#F75464"));
                if (errorLine > 0)
                {
                    lineBox.Text = errorLine.ToString();
                }
            }
        };

        Button save = new() { Content = "Save", Classes = { "primary" } };
        save.Click += async (_, _) => await SaveRawProjectAsync(editor, statusText);

        return BuildEditorLayout(
            "Raw Project JSON",
            string.IsNullOrWhiteSpace(_session.ProjectPath) ? "Current project" : _session.ProjectPath!,
            body,
            false,
            validate,
            save);
    }

    private static bool FindNextRawMatch(TextEditor editor, TextBox searchBox, TextBlock statusText)
    {
        string query = searchBox.Text?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            statusText.Text = "Enter search text.";
            statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
            return false;
        }

        string text = editor.Text ?? string.Empty;
        int start = editor.SelectionStart + editor.SelectionLength;
        if (start >= text.Length)
        {
            start = 0;
        }

        int index = text.IndexOf(query, start, StringComparison.OrdinalIgnoreCase);
        if (index < 0 && start > 0)
        {
            index = text.IndexOf(query, 0, StringComparison.OrdinalIgnoreCase);
        }

        if (index < 0)
        {
            statusText.Text = $"No match for '{query}'.";
            statusText.Foreground = new SolidColorBrush(Color.Parse("#E0A956"));
            return false;
        }

        editor.Select(index, query.Length);
        editor.ScrollToLine(editor.Document.GetLineByOffset(index).LineNumber);
        editor.Focus();
        statusText.Text = $"Match found at offset {index}.";
        statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        return true;
    }

    private static void GoToRawLine(TextEditor editor, int lineNumber, TextBlock statusText)
    {
        if (lineNumber < 1 || lineNumber > editor.Document.LineCount)
        {
            statusText.Text = $"Line {lineNumber} is outside the document (1-{editor.Document.LineCount}).";
            statusText.Foreground = new SolidColorBrush(Color.Parse("#E0A956"));
            return;
        }

        var line = editor.Document.GetLineByNumber(lineNumber);
        editor.CaretOffset = line.Offset;
        editor.ScrollToLine(lineNumber);
        editor.Focus();
        statusText.Text = $"Moved to line {lineNumber}.";
        statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
    }

    private static bool ValidateRawProject(string jsonText, out string error) =>
        ValidateRawProject(jsonText, out error, out _);

    private static bool ValidateRawProject(string jsonText, out string error, out int errorLine)
    {
        errorLine = 0;
        try
        {
            JToken token = JToken.Parse(jsonText);
            if (token.Type != JTokenType.Object)
            {
                error = "The project JSON must be a JSON object.";
                return false;
            }

            Project? project = JsonConvert.DeserializeObject<Project>(jsonText, Project.JsonSettings);
            if (project == null)
            {
                error = "The project JSON could not be deserialized.";
                return false;
            }

            error = string.Empty;
            return true;
        }
        catch (JsonReaderException ex)
        {
            errorLine = ex.LineNumber > 0 && ex.LineNumber <= int.MaxValue ? (int)ex.LineNumber : 0;
            error = $"Invalid project JSON: {ex.Message}";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Invalid project JSON: {ex.Message}";
            return false;
        }
    }

    private async Task SaveRawProjectAsync(TextEditor editor, TextBlock statusText)
    {
        if (_session.Project == null || _session.ProjectPath == null)
        {
            statusText.Text = "No project is open.";
            statusText.Foreground = new SolidColorBrush(Color.Parse("#F75464"));
            return;
        }

        string text = editor.Text ?? string.Empty;
        if (!ValidateRawProject(text, out string error))
        {
            statusText.Text = error;
            statusText.Foreground = new SolidColorBrush(Color.Parse("#F75464"));
            return;
        }

        string path = _session.ProjectPath;
        statusText.Text = "Saving raw project JSON...";
        statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        try
        {
            await File.WriteAllTextAsync(path, text);
            await Task.Run(() => _session.Load(path));
            CloseTabsExcept(RawEditorKey);
            UpdateProjectHeader();
            RefreshTree();
            RefreshFlaggedList();
            RenderVerification(_session.LastVerification);
            statusText.Text = $"Saved and reloaded {path}.";
            statusText.Foreground = new SolidColorBrush(Color.Parse("#55B86A"));
            StatusText.Text = "Raw project saved and reloaded.";
            AppendLog($"Saved raw project JSON: {path}");
        }
        catch (Exception ex)
        {
            statusText.Text = $"Save failed: {ex.Message}";
            statusText.Foreground = new SolidColorBrush(Color.Parse("#F75464"));
            AppendLog($"ERROR: {ex.Message}");
            await MessageDialog.ShowAsync(this, ex.Message, "Save raw project failed", true);
        }
    }

    private void CloseTabsExcept(object keepKey)
    {
        foreach (object key in _tabs.Keys.Where(key => !Equals(key, keepKey)).ToList())
        {
            CloseTab(key);
        }
    }

    private async Task OpenMethodTabAsync(MethodLookup lookup)
    {
        TextBox sourceBox = new()
        {
            Text = "Decompiling...",
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 12,
            Background = new SolidColorBrush(Color.Parse("#1E1F22")),
            Foreground = new SolidColorBrush(Color.Parse("#CDD0D6")),
            BorderThickness = new Thickness(0)
        };

        OpenTab(
            lookup.Method,
            $"{lookup.Type.Name}.{lookup.Method.Name}",
            BuildMethodView(lookup, sourceBox));

        StatusText.Text = "Decompiling method...";
        string source = await Decompiler.GetSourceCode(lookup.Method);
        sourceBox.Text = source;
        StatusText.Text = $"Opened method {lookup.Type.Name}.{lookup.Method.Name}.";
    }

    private static Control BuildMethodView(MethodLookup lookup, TextBox sourceBox)
    {
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            Margin = new Thickness(18)
        };

        TextBlock heading = new()
        {
            Text = $"{lookup.Type.Name}.{lookup.Method.Name}",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED")),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        root.Children.Add(heading);

        StackPanel meta = new()
        {
            Spacing = 4,
            Margin = new Thickness(0, 10, 0, 12)
        };
        Grid.SetRow(meta, 1);
        meta.Children.Add(MetaRow("Assembly", lookup.Manifest.AssemblyName));
        meta.Children.Add(MetaRow("Type", lookup.Type.FullName));
        meta.Children.Add(MetaRow("Method", lookup.Method.Name));
        meta.Children.Add(MetaRow("Signature", lookup.Signature));
        meta.Children.Add(MetaRow("Static", lookup.Method.IsStatic ? "Yes" : "No"));
        meta.Children.Add(MetaRow("Has body", lookup.Method.HasBody ? "Yes" : "No"));
        root.Children.Add(meta);

        TextBox ilBox = new()
        {
            Text = Decompiler.DecompileToIL(lookup.Method.Body) ?? "The method has no body.",
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 12,
            Background = new SolidColorBrush(Color.Parse("#1E1F22")),
            Foreground = new SolidColorBrush(Color.Parse("#CDD0D6")),
            BorderThickness = new Thickness(0)
        };

        TabControl tabs = new();
        tabs.Items.Add(new TabItem { Header = "IL", Content = ilBox });
        tabs.Items.Add(new TabItem { Header = "C#", Content = sourceBox });
        Grid.SetRow(tabs, 2);
        root.Children.Add(tabs);

        return root;
    }

    private static Control MetaRow(string label, string value)
    {
        Grid row = new() { ColumnDefinitions = new ColumnDefinitions("110,*") };
        row.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"))
        });
        TextBlock valueBlock = new()
        {
            Text = value,
            Foreground = new SolidColorBrush(Color.Parse("#D5D8DD")),
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(valueBlock, 1);
        row.Children.Add(valueBlock);
        return row;
    }

    private async void Verify_Click(object? sender, RoutedEventArgs e)
    {
        await VerifyProjectAsync();
    }

    private async Task VerifyProjectAsync()
    {
        if (_session.Loader == null)
        {
            StatusText.Text = "No project assemblies are loaded.";
            return;
        }

        SetBusy(true, "Verifying project...");
        try
        {
            VerificationResult result = await Task.Run(() => _session.Verify());
            RenderVerification(result);
            RefreshTree();
            RefreshFlaggedList();
            StatusText.Text = result.HasChanges
                ? "Verification found changes. Flagged items were updated."
                : "Verification complete. No changes detected.";
        }
        catch (Exception ex)
        {
            AppendLog($"ERROR: {ex.Message}");
            StatusText.Text = "Verification failed.";
            await MessageDialog.ShowAsync(this, ex.Message, "Verification failed", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void GenerateDocs_Click(object? sender, RoutedEventArgs e)
    {
        if (_session.Project == null)
        {
            await MessageDialog.ShowAsync(this, "Open a project before generating docs.", "No project", true);
            return;
        }

        string suggested = string.IsNullOrWhiteSpace(_settings.DocsPath) ? "docs.json" : Path.GetFileName(_settings.DocsPath);
        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Generate docs",
            SuggestedFileName = suggested,
            DefaultExtension = "json",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("JSON file")
                {
                    Patterns = new[] { "*.json" }
                }
            }
        });

        if (file == null)
        {
            return;
        }

        string outputPath = file.Path.LocalPath;
        _settings.DocsPath = outputPath;
        _settings.Save();

        SetBusy(true, "Generating docs...");
        BeginLogProgress("Generating docs...");
        try
        {
            await _session.GenerateDocsAsync(outputPath, AppendLog, ReportLogProgress);
            StatusText.Text = $"Docs written to {outputPath}.";
            AppendLog($"Docs written to: {outputPath}");
        }
        catch (Exception ex)
        {
            AppendLog($"ERROR: {ex.Message}");
            StatusText.Text = "Docs generation failed.";
            await MessageDialog.ShowAsync(this, ex.Message, "Generate docs failed", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Patch_Click(object? sender, RoutedEventArgs e)
    {
        if (_session.Project == null || _session.Loader == null)
        {
            StatusText.Text = "No project assemblies are loaded.";
            return;
        }

        SetBusy(true, "Patching...");
        BeginLogProgress("Patching...");
        try
        {
            PatchResult result = await _session.PatchAsync(AppendLog, ReportLogProgress);
            RefreshTree();
            RefreshFlaggedList();
            RenderVerification(_session.LastVerification);

            if (result.Error != null)
            {
                StatusText.Text = "Patching failed.";
                await MessageDialog.ShowAsync(this, result.Error, "Patch failed", true);
            }
            else
            {
                StatusText.Text = result.FailedHooks > 0
                    ? $"Patching completed with {result.FailedHooks} failure(s)."
                    : "Patching completed successfully.";
            }
        }
        catch (Exception ex)
        {
            AppendLog($"ERROR: {ex.Message}");
            StatusText.Text = "Patching failed.";
            await MessageDialog.ShowAsync(this, ex.Message, "Patch failed", true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void About_Click(object? sender, RoutedEventArgs e)
    {
        Version? version = typeof(MainWindow).Assembly.GetName().Version;
        string text = $"Oxide Patcher {version}\n\nStandalone Avalonia edition for .NET 11.\nSupports legacy Rust and Ferrite server patching, verification, docs and MCP.";
        await MessageDialog.ShowAsync(this, text, "About Oxide Patcher");
    }

    private void Exit_Click(object? sender, RoutedEventArgs e) => Close();

    private void ObjectTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ObjectTree.SelectedItem is not TreeViewItem item)
        {
            return;
        }

        switch (item.Tag)
        {
            case Project project:
                ShowProject(project);
                break;

            case Manifest manifest:
                ShowManifest(manifest);
                break;

            case CategoryNode category:
                ShowCategory(category);
                break;

            case HookCategoryNode hookCategory:
                ShowHookCategory(hookCategory);
                break;

            case Hook hook:
                ShowHook(hook);
                break;

            case Modifier modifier:
                ShowModifier(modifier);
                break;

            case Field field:
                ShowField(field);
                break;
        }
    }

    private void ObjectTree_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ObjectTree).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.Source is Control source && FindAncestorOrSelf<ToggleButton>(source) != null)
        {
            return;
        }

        TreeViewItem? item = FindAncestorOrSelf<TreeViewItem>(e.Source);
        if (item == null || item.Items.Count == 0)
        {
            return;
        }

        item.IsExpanded = !item.IsExpanded;
    }

    private static T? FindAncestorOrSelf<T>(object? source) where T : Control
    {
        Control? control = source as Control;
        while (control != null)
        {
            if (control is T match)
            {
                return match;
            }

            control = control.GetVisualParent() as Control;
        }

        return null;
    }

    private void FlaggedList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (FlaggedList.SelectedItem is not ListBoxItem item)
        {
            return;
        }

        switch (item.Tag)
        {
            case Hook hook:
                ShowHook(hook);
                break;

            case Modifier modifier:
                ShowModifier(modifier);
                break;

            case Field field:
                ShowField(field);
                break;
        }
    }

    private void ShowProject(Project project)
    {
        string body = project.Manifests.Count == 0
            ? "No assemblies have been added to this project yet."
            : string.Join(Environment.NewLine, project.Manifests.Select(m => m.AssemblyName));

        OpenTab(
            project,
            "Project Settings",
            BuildDetailsPanel(
                project.Name,
                new (string Label, string Value)[]
                {
                    ("Target directory", project.TargetDirectory),
                    ("Assemblies", project.Manifests.Count.ToString()),
                    ("Hooks", project.AllHooks().Count().ToString()),
                    ("Modifiers", project.AllModifiers().Count().ToString()),
                    ("Fields", project.AllFields().Count().ToString())
                },
                body));
    }

    private void ShowManifest(Manifest manifest)
    {
        string body = string.Join(
            Environment.NewLine,
            manifest.Hooks.Select(h => $"Hook      {h.Name} [{h.HookTypeName}]")
                .Concat(manifest.Modifiers.Select(m => $"Modifier  {m.Name}"))
                .Concat(manifest.Fields.Select(f => $"Field     {f.TypeName}::{f.Name}")));

        OpenTab(
            manifest,
            manifest.AssemblyName,
            BuildDetailsPanel(
                manifest.AssemblyName,
                new (string Label, string Value)[]
                {
                    ("Hooks", manifest.Hooks.Count.ToString()),
                    ("Modifiers", manifest.Modifiers.Count.ToString()),
                    ("Fields", manifest.Fields.Count.ToString())
                },
                string.IsNullOrWhiteSpace(body) ? "No hooks, modifiers or fields." : body));
    }

    private void ShowCategory(CategoryNode category)
    {
        OpenTab(
            category,
            $"{category.Manifest.AssemblyName} / {category.Name}",
            BuildDetailsPanel(
                $"{category.Name} in {category.Manifest.AssemblyName}",
                new (string Label, string Value)[]
                {
                    ("Hooks", category.Manifest.Hooks.Count.ToString()),
                    ("Modifiers", category.Manifest.Modifiers.Count.ToString()),
                    ("Fields", category.Manifest.Fields.Count.ToString())
                },
                string.Empty));
    }

    private void ShowHookCategory(HookCategoryNode category)
    {
        List<Hook> hooks = category.Manifest.Hooks
            .Where(h => string.Equals(NormalizeHookCategory(h.HookCategory), category.Name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        string body = string.Join(Environment.NewLine, hooks.Select(h => $"Hook      {h.Name} [{h.HookTypeName}]"));

        OpenTab(
            category,
            $"{category.Manifest.AssemblyName} / {category.Name}",
            BuildDetailsPanel(
                $"{category.Name} hooks in {category.Manifest.AssemblyName}",
                new (string Label, string Value)[]
                {
                    ("Hooks", hooks.Count.ToString()),
                    ("Flagged", hooks.Count(h => h.Flagged).ToString())
                },
                body.Length == 0 ? "No hooks in this category." : body));
    }

    private void ShowHook(Hook hook)
    {
        OpenTab(hook, hook.Name, BuildHookEditor(hook));
    }

    private void ShowModifier(Modifier modifier)
    {
        OpenTab(modifier, modifier.Name, BuildModifierEditor(modifier));
    }

    private void ShowField(Field field)
    {
        OpenTab(field, $"{field.TypeName}::{field.Name}", BuildFieldEditor(field));
    }

    private Control BuildHookEditor(Hook hook)
    {
        Manifest? manifest = _session.Project?.GetManifest(hook.AssemblyName);
        TextBox nameBox = new() { Text = hook.Name };
        TextBox hookNameBox = new() { Text = hook.HookName };
        TextBox descriptionBox = new()
        {
            Text = hook.HookDescription ?? string.Empty,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 64
        };
        TextBox categoryBox = new() { Text = hook.HookCategory ?? string.Empty };
        TextBox typeNameBox = new() { Text = hook.TypeName };
        TextBox injectionBox = new();
        TextBox reasonBox = new() { Text = hook.FlagReason ?? string.Empty };
        MethodSignature selectedSignature = hook.Signature;
        CheckBox flaggedBox = new()
        {
            Content = "Flagged",
            IsChecked = hook.Flagged,
            VerticalAlignment = VerticalAlignment.Center
        };
        TextBlock errorText = new()
        {
            Foreground = new SolidColorBrush(Color.Parse("#F75464")),
            TextWrapping = TextWrapping.Wrap
        };

        HookPreview? ilPreview = null;
        Task<HookPreview?>? ilPreviewTask = null;
        HookPreview? sourcePreview = null;
        Task<HookPreview?>? sourcePreviewTask = null;
        HookHighlight? ilHighlight = null;
        HookHighlight? codeHighlight = null;

        void InvalidatePreview()
        {
            ilPreview = null;
            sourcePreview = null;
            ilHighlight = null;
            codeHighlight = null;
        }

        StackPanel detailsForm = new() { Spacing = 8 };
        detailsForm.Children.Add(LabeledControl("Name", nameBox));
        detailsForm.Children.Add(LabeledControl("Oxide hook name", hookNameBox));
        detailsForm.Children.Add(LabeledControl("Description", descriptionBox));
        detailsForm.Children.Add(LabeledControl("Category", categoryBox));
        detailsForm.Children.Add(LabeledControl("Flag reason", reasonBox));

        TextBox signatureBox = new()
        {
            Text = selectedSignature?.ToString() ?? "Missing",
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 34,
            Margin = new Thickness(0, 0, 8, 0)
        };
        Button findSignature = new()
        {
            Content = "Find",
            Width = 48,
            Height = 34,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(findSignature, "Find a method and update this signature");
        findSignature.Click += async (_, _) =>
        {
            if (_session.Project == null || _session.Loader == null)
            {
                await MessageDialog.ShowAsync(this, "Open a project with a valid server folder before searching methods.", "No project assemblies", true);
                return;
            }

            MethodLookup? lookup = await FindMethodWindow.ShowAsync(
                this,
                _session,
                selectedSignature?.Name,
                hook.AssemblyName);
            if (lookup == null)
            {
                return;
            }

            if (!string.Equals(lookup.Manifest.AssemblyName, hook.AssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                await MessageDialog.ShowAsync(
                    this,
                    $"The selected method belongs to {lookup.Manifest.AssemblyName}, but this hook targets {hook.AssemblyName}.",
                    "Different target assembly",
                    true);
                return;
            }

            selectedSignature = Utility.GetMethodSignature(lookup.Method);
            typeNameBox.Text = lookup.Type.FullName;
            signatureBox.Text = selectedSignature.ToString();
            InvalidatePreview();
            StatusText.Text = $"Selected {lookup.Type.FullName}::{lookup.Method.Name} for {hook.Name}.";
        };

        Grid signatureRow = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        signatureRow.Children.Add(signatureBox);
        Grid.SetColumn(findSignature, 1);
        signatureRow.Children.Add(findSignature);

        StackPanel hookForm = new() { Spacing = 8 };
        hookForm.Children.Add(LabeledControl("Target type", typeNameBox));
        hookForm.Children.Add(LabeledControl("Signature", signatureRow));
        hookForm.Children.Add(LabeledControl("Injection index", injectionBox));

        ComboBox? returnBehaviorBox = null;
        ComboBox? argumentBehaviorBox = null;
        TextBox? argumentStringBox = null;
        TextBox? removeCountBox = null;
        TextBox? argumentOverrideBox = null;
        TextBox? instructionsBox = null;

        if (hook is Simple simple)
        {
            injectionBox.Text = simple.InjectionIndex.ToString();
            returnBehaviorBox = new ComboBox
            {
                ItemsSource = Enum.GetValues<ReturnBehavior>(),
                SelectedItem = simple.ReturnBehavior
            };
            argumentBehaviorBox = new ComboBox
            {
                ItemsSource = Enum.GetValues<ArgumentBehavior>(),
                SelectedItem = simple.ArgumentBehavior
            };
            argumentStringBox = new TextBox { Text = simple.ArgumentString ?? string.Empty };
            hookForm.Children.Add(LabeledControl("Return behavior", returnBehaviorBox));
            hookForm.Children.Add(LabeledControl("Argument behavior", argumentBehaviorBox));
            hookForm.Children.Add(LabeledControl("Argument string", argumentStringBox));
        }
        else if (hook is Modify modify)
        {
            injectionBox.Text = modify.InjectionIndex.ToString();
            removeCountBox = new TextBox { Text = modify.RemoveCount.ToString() };
            argumentOverrideBox = new TextBox { Text = modify.ArgumentOverride ?? string.Empty };
            instructionsBox = new TextBox
            {
                Text = JsonConvert.SerializeObject(modify.Instructions, Formatting.Indented),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
                MinHeight = 180
            };
            hookForm.Children.Add(LabeledControl("Remove count", removeCountBox));
            hookForm.Children.Add(LabeledControl("Argument override", argumentOverrideBox));
            Button createIl = new() { Content = "Create IL from C#..." };
            ToolTip.SetTip(createIl, "Compile C# for this method and replace the Instructions JSON with the generated IL");
            createIl.Click += async (_, _) =>
            {
                errorText.Text = string.Empty;
                if (_session.Loader == null || _session.Project == null)
                {
                    errorText.Text = "Open a project with a valid server folder before compiling C# to IL.";
                    return;
                }

                string typeName = typeNameBox.Text?.Trim() ?? hook.TypeName;
                MethodSignature? signature = selectedSignature;
                if (signature == null)
                {
                    errorText.Text = "Select a target method signature before compiling C# to IL.";
                    return;
                }

                Mono.Cecil.MethodDefinition? targetMethod = _session.Loader.GetMethod(hook.AssemblyName, typeName, signature);
                if (targetMethod?.HasBody != true)
                {
                    errorText.Text = "The selected target method was not found or has no body.";
                    return;
                }

                createIl.IsEnabled = false;
                StatusText.Text = "Decompiling target method for C# to IL...";
                try
                {
                    string source = await Decompiler.GetSourceCode(targetMethod);
                    IReadOnlyList<Modify.InstructionData>? generated = await CreateIlWindow.ShowAsync(
                        this,
                        targetMethod,
                        source,
                        _session.EffectiveTargetDirectory);
                    if (generated == null)
                    {
                        return;
                    }

                    instructionsBox.Text = JsonConvert.SerializeObject(generated, Formatting.Indented);
                    InvalidatePreview();
                    StatusText.Text = $"Generated {generated.Count} instruction(s) from C# for {hook.Name}.";
                }
                catch (Exception ex)
                {
                    errorText.Text = $"C# to IL failed: {ex.Message}";
                    StatusText.Text = "C# to IL failed.";
                }
                finally
                {
                    createIl.IsEnabled = true;
                }
            };
            hookForm.Children.Add(createIl);
            hookForm.Children.Add(LabeledControl("Instructions JSON", instructionsBox));
        }
        else if (hook is InitOxide initOxide)
        {
            injectionBox.Text = initOxide.InjectionIndex.ToString();
        }

        typeNameBox.TextChanged += (_, _) => InvalidatePreview();
        injectionBox.TextChanged += (_, _) => InvalidatePreview();
        if (returnBehaviorBox != null)
        {
            returnBehaviorBox.SelectionChanged += (_, _) => InvalidatePreview();
        }

        if (argumentBehaviorBox != null)
        {
            argumentBehaviorBox.SelectionChanged += (_, _) => InvalidatePreview();
        }

        if (argumentStringBox != null)
        {
            argumentStringBox.TextChanged += (_, _) => InvalidatePreview();
        }

        if (removeCountBox != null)
        {
            removeCountBox.TextChanged += (_, _) => InvalidatePreview();
        }

        if (argumentOverrideBox != null)
        {
            argumentOverrideBox.TextChanged += (_, _) => InvalidatePreview();
        }

        if (instructionsBox != null)
        {
            instructionsBox.TextChanged += (_, _) => InvalidatePreview();
        }

        Button save = new() { Content = "Save", Classes = { "primary" } };
        save.Click += (_, _) =>
        {
            errorText.Text = string.Empty;
            string name = nameBox.Text?.Trim() ?? string.Empty;
            string hookName = hookNameBox.Text?.Trim() ?? string.Empty;
            if (name.Length == 0 || hookName.Length == 0)
            {
                errorText.Text = "The hook name and Oxide hook name cannot be empty.";
                return;
            }

            if (manifest != null && manifest.Hooks.Any(h => h != hook && string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                errorText.Text = $"A hook named '{name}' already exists in {manifest.AssemblyName}.";
                return;
            }

            if (!int.TryParse(injectionBox.Text?.Trim(), out int injectionIndex) || injectionIndex < 0)
            {
                errorText.Text = "The injection index must be a non-negative integer.";
                return;
            }

            int removeCount;
            if (!int.TryParse(removeCountBox?.Text?.Trim(), out removeCount))
            {
                removeCount = 0;
            }

            List<Modify.InstructionData>? instructions = null;
            if (instructionsBox != null)
            {
                try
                {
                    instructions = JsonConvert.DeserializeObject<List<Modify.InstructionData>>(instructionsBox.Text ?? "[]") ?? new List<Modify.InstructionData>();
                }
                catch (Exception ex)
                {
                    errorText.Text = $"Invalid instruction JSON: {ex.Message}";
                    return;
                }
            }

            string previousName = hook.Name;
            hook.Name = name;
            hook.HookName = hookName;
            hook.HookDescription = string.IsNullOrWhiteSpace(descriptionBox.Text) ? null : descriptionBox.Text!.Trim();
            hook.HookCategory = string.IsNullOrWhiteSpace(categoryBox.Text) ? null : categoryBox.Text!.Trim();
            hook.TypeName = typeNameBox.Text?.Trim() ?? string.Empty;
            if (selectedSignature != null)
            {
                hook.Signature = selectedSignature;
            }

            hook.Flagged = flaggedBox.IsChecked == true;
            hook.FlagReason = hook.Flagged
                ? (string.IsNullOrWhiteSpace(reasonBox.Text) ? "Manually flagged." : reasonBox.Text!.Trim())
                : null;

            if (previousName != name && _session.Project != null)
            {
                foreach (Hook child in _session.Project.AllHooks())
                {
                    if (child != hook && string.Equals(child.BaseHookName, previousName, StringComparison.Ordinal))
                    {
                        child.BaseHookName = name;
                    }
                }
            }

            switch (hook)
            {
                case Simple current:
                    current.InjectionIndex = injectionIndex;
                    current.ReturnBehavior = returnBehaviorBox?.SelectedItem is ReturnBehavior returnBehavior
                        ? returnBehavior
                        : ReturnBehavior.Continue;
                    current.ArgumentBehavior = argumentBehaviorBox?.SelectedItem is ArgumentBehavior argumentBehavior
                        ? argumentBehavior
                        : ArgumentBehavior.None;
                    current.ArgumentString = argumentStringBox?.Text ?? string.Empty;
                    break;

                case Modify current:
                    current.InjectionIndex = injectionIndex;
                    current.RemoveCount = Math.Max(0, removeCount);
                    current.ArgumentOverride = string.IsNullOrWhiteSpace(argumentOverrideBox?.Text)
                        ? null
                        : argumentOverrideBox!.Text!.Trim();
                    current.Instructions = instructions ?? new List<Modify.InstructionData>();
                    break;

                case InitOxide current:
                    current.InjectionIndex = injectionIndex;
                    break;
            }

            Mono.Cecil.MethodDefinition? method = _session.Loader?.GetMethod(hook.AssemblyName, hook.TypeName, hook.Signature);
            if (method?.HasBody == true)
            {
                hook.MSILHash = new ILWeaver(method.Body).Hash;
            }

            InvalidatePreview();
            _session.Save();
            SetTabTitle(hook, hook.Name);
            RefreshTree();
            RefreshFlaggedList();
            UpdateProjectHeader();
            StatusText.Text = $"Saved hook {hook.Name}.";
        };

        Button remove = new() { Content = "Remove", Classes = { "danger" } };
        remove.Click += async (_, _) => await RemoveItemAsync(hook);

        TextEditor ilBeforeBox = CreateCodeBox("Select the IL Before tab to build IL.", zeroBasedLines: true);
        TextEditor ilAfterBox = CreateCodeBox("Select the IL After tab to build IL.", zeroBasedLines: true);
        TextEditor codeBeforeBox = CreateCodeBox("Select the C# Before tab to decompile source.", csharp: true);
        TextEditor codeAfterBox = CreateCodeBox("Select the C# After tab to decompile source.", csharp: true);
        TextEditor docsBox = CreateCodeBox(BuildDocsPlacement(hook), csharp: true);

        TabItem detailsTab = new()
        {
            Header = "Details",
            Content = new ScrollViewer { Content = detailsForm }
        };
        TabItem hookTab = new()
        {
            Header = "Hook",
            Content = new ScrollViewer { Content = hookForm }
        };
        TabItem docsTab = new() { Header = "Docs Placement", Content = docsBox };
        TabItem ilBeforeTab = new() { Header = "IL Before", Content = ilBeforeBox };
        TabItem ilAfterTab = new() { Header = "IL After", Content = ilAfterBox };
        TabItem codeBeforeTab = new() { Header = "C# Before", Content = codeBeforeBox };
        TabItem codeAfterTab = new() { Header = "C# After", Content = codeAfterBox };

        TabControl hookTabs = new();
        hookTabs.Items.Add(detailsTab);
        hookTabs.Items.Add(hookTab);
        hookTabs.Items.Add(ilBeforeTab);
        hookTabs.Items.Add(ilAfterTab);
        hookTabs.Items.Add(codeBeforeTab);
        hookTabs.Items.Add(codeAfterTab);
        hookTabs.Items.Add(docsTab);

        async Task<HookPreview?> LoadIlPreviewAsync()
        {
            ilBeforeBox.Text = "Building IL preview...";
            ilAfterBox.Text = "Building IL preview...";
            StatusText.Text = "Building IL preview...";

            try
            {
                string typeName = typeNameBox.Text?.Trim() ?? hook.TypeName;
                MethodSignature? signature = selectedSignature;
                HookPreview result = await Task.Run(() => BuildHookPreviewAsync(
                    hook,
                    typeName,
                    signature,
                    includeIl: true,
                    includeSource: false));
                ilPreview = result;
                ilBeforeBox.Text = result.ILBefore;
                ilAfterBox.Text = result.ILAfter;
                ilHighlight = result.PatchApplied
                    ? HookLineHighlighter.AttachDiff(ilAfterBox, result.ILBefore, result.ILAfter, normalizeIl: true)
                    : null;
                StatusText.Text = $"Built IL preview for {hook.Name}.";
                return result;
            }
            catch (Exception ex)
            {
                string message = "Error building IL preview: " + ex;
                ilBeforeBox.Text = message;
                ilAfterBox.Text = message;
                StatusText.Text = "IL preview failed.";
                return null;
            }
        }

        async Task<HookPreview?> EnsureIlPreviewAsync()
        {
            if (ilPreview != null)
            {
                return ilPreview;
            }

            if (ilPreviewTask != null)
            {
                return await ilPreviewTask;
            }

            ilPreviewTask = LoadIlPreviewAsync();
            try
            {
                return await ilPreviewTask;
            }
            finally
            {
                ilPreviewTask = null;
            }
        }

        async Task<HookPreview?> LoadSourcePreviewAsync()
        {
            codeBeforeBox.Text = "Decompiling before source...";
            codeAfterBox.Text = "Decompiling after source...";
            StatusText.Text = "Decompiling hook source...";

            try
            {
                string typeName = typeNameBox.Text?.Trim() ?? hook.TypeName;
                MethodSignature? signature = selectedSignature;
                HookPreview result = await Task.Run(() => BuildHookPreviewAsync(
                    hook,
                    typeName,
                    signature,
                    includeIl: false,
                    includeSource: true));
                sourcePreview = result;
                codeBeforeBox.Text = result.CodeBefore;
                codeAfterBox.Text = result.CodeAfter;
                codeHighlight = result.PatchApplied
                    ? HookLineHighlighter.AttachDiff(codeAfterBox, result.CodeBefore, result.CodeAfter)
                    : null;
                StatusText.Text = $"Decompiled source for {hook.Name}.";
                return result;
            }
            catch (Exception ex)
            {
                string message = "Error decompiling hook source: " + ex;
                codeBeforeBox.Text = message;
                codeAfterBox.Text = message;
                StatusText.Text = "Source decompilation failed.";
                return null;
            }
        }

        async Task<HookPreview?> EnsureSourcePreviewAsync()
        {
            if (sourcePreview != null)
            {
                return sourcePreview;
            }

            if (sourcePreviewTask != null)
            {
                return await sourcePreviewTask;
            }

            sourcePreviewTask = LoadSourcePreviewAsync();
            try
            {
                return await sourcePreviewTask;
            }
            finally
            {
                sourcePreviewTask = null;
            }
        }

        hookTabs.SelectionChanged += (_, _) =>
        {
            if (ReferenceEquals(hookTabs.SelectedItem, detailsTab) ||
                ReferenceEquals(hookTabs.SelectedItem, hookTab) ||
                ReferenceEquals(hookTabs.SelectedItem, docsTab))
            {
                return;
            }

            if (ReferenceEquals(hookTabs.SelectedItem, codeBeforeTab) ||
                ReferenceEquals(hookTabs.SelectedItem, codeAfterTab))
            {
                _ = EnsureSourcePreviewAsync();
                return;
            }

            _ = EnsureIlPreviewAsync();
        };

        Button jump = new() { Content = "Jump to hook" };
        jump.Click += async (_, _) =>
        {
            bool useIl = ReferenceEquals(hookTabs.SelectedItem, ilBeforeTab) ||
                         ReferenceEquals(hookTabs.SelectedItem, ilAfterTab);
            HookPreview? result = useIl
                ? await EnsureIlPreviewAsync()
                : await EnsureSourcePreviewAsync();
            if (result == null)
            {
                return;
            }

            if (!result.PatchApplied)
            {
                StatusText.Text = "The hook patch did not apply, so there is no hook code to jump to.";
                return;
            }

            if (useIl)
            {
                hookTabs.SelectedItem = ilAfterTab;
                if (ilHighlight != null)
                {
                    ilHighlight.ScrollIntoView(ilAfterBox);
                }
                else
                {
                    StatusText.Text = "No injected IL was found for this hook.";
                }

                return;
            }

            hookTabs.SelectedItem = codeAfterTab;
            if (codeHighlight != null)
            {
                codeHighlight.ScrollIntoView(codeAfterBox);
            }
            else
            {
                StatusText.Text = "No injected C# was found for this hook.";
            }
        };

        Grid editorContent = new()
        {
            RowDefinitions = new RowDefinitions("*,Auto")
        };
        editorContent.Children.Add(hookTabs);
        errorText.Margin = new Thickness(0, 8, 0, 0);
        Grid.SetRow(errorText, 1);
        editorContent.Children.Add(errorText);

        return BuildEditorLayout(hook.Name, $"{hook.HookTypeName} · {hook.AssemblyName}", editorContent, false, flaggedBox, save, jump, remove);
    }

    private Control BuildModifierEditor(Modifier modifier)
    {
        TextBox nameBox = new() { Text = modifier.Name };
        TextBox typeNameBox = new() { Text = modifier.TypeName };
        TextBox reasonBox = new() { Text = modifier.FlagReason ?? string.Empty };
        CheckBox flaggedBox = new()
        {
            Content = "Flagged",
            IsChecked = modifier.Flagged,
            VerticalAlignment = VerticalAlignment.Center
        };
        CheckBox staticBox = new() { Content = "Static", IsChecked = modifier.TargetExposure.Contains(Exposure.Static) };
        StackPanel exposurePanel = new() { Spacing = 2 };
        List<CheckBox> exposureBoxes = new();
        foreach (Exposure exposure in Enum.GetValues<Exposure>().Where(e => e != Exposure.Static && e != Exposure.Null))
        {
            CheckBox box = new()
            {
                Content = exposure.ToString(),
                IsChecked = modifier.TargetExposure.Contains(exposure)
            };
            exposureBoxes.Add(box);
            exposurePanel.Children.Add(box);
        }

        TextBlock errorText = new()
        {
            Foreground = new SolidColorBrush(Color.Parse("#F75464")),
            TextWrapping = TextWrapping.Wrap
        };

        StackPanel form = new() { Spacing = 8 };
        form.Children.Add(LabeledControl("Name", nameBox));
        form.Children.Add(LabeledControl("Target type", typeNameBox));
        form.Children.Add(LabeledControl("Target assembly", ReadOnlyText(modifier.AssemblyName)));
        form.Children.Add(LabeledControl("Modifier type", ReadOnlyText(modifier.Type.ToString())));
        form.Children.Add(LabeledControl("Signature", ReadOnlyText(modifier.Signature?.ToString() ?? "Missing")));
        form.Children.Add(LabeledControl("Target exposure", exposurePanel));
        form.Children.Add(staticBox);
        form.Children.Add(LabeledControl("Flag reason", reasonBox));
        form.Children.Add(errorText);

        Button save = new() { Content = "Save", Classes = { "primary" } };
        save.Click += (_, _) =>
        {
            errorText.Text = string.Empty;
            string name = nameBox.Text?.Trim() ?? string.Empty;
            string typeName = typeNameBox.Text?.Trim() ?? string.Empty;
            if (name.Length == 0 || typeName.Length == 0)
            {
                errorText.Text = "The modifier name and target type cannot be empty.";
                return;
            }

            Manifest? manifest = _session.Project?.GetManifest(modifier.AssemblyName);
            if (manifest != null && manifest.Modifiers.Any(m => m != modifier && string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                errorText.Text = $"A modifier named '{name}' already exists in {manifest.AssemblyName}.";
                return;
            }

            List<Exposure> exposures = exposureBoxes
                .Where(box => box.IsChecked == true)
                .Select(box => Enum.Parse<Exposure>(box.Content?.ToString() ?? "Null"))
                .ToList();
            if (exposures.Count == 0)
            {
                exposures.Add(modifier.Signature?.Exposure.FirstOrDefault() ?? Exposure.Private);
            }

            if (staticBox.IsChecked == true)
            {
                exposures.Add(Exposure.Static);
            }

            modifier.Name = name;
            modifier.TypeName = typeName;
            modifier.TargetExposure = exposures.ToArray();
            modifier.Flagged = flaggedBox.IsChecked == true;
            modifier.FlagReason = modifier.Flagged
                ? (string.IsNullOrWhiteSpace(reasonBox.Text) ? "Manually flagged." : reasonBox.Text!.Trim())
                : null;

            _session.Save();
            SetTabTitle(modifier, modifier.Name);
            RefreshTree();
            RefreshFlaggedList();
            UpdateProjectHeader();
            StatusText.Text = $"Saved modifier {modifier.Name}.";
        };

        Button remove = new() { Content = "Remove", Classes = { "danger" } };
        remove.Click += async (_, _) => await RemoveItemAsync(modifier);

        return BuildEditorLayout(modifier.Name, modifier.AssemblyName, form, flaggedBox, save, remove);
    }

    private Control BuildFieldEditor(Field field)
    {
        TextBox nameBox = new() { Text = field.Name };
        TextBox typeNameBox = new() { Text = field.TypeName };
        TextBox fieldTypeBox = new() { Text = field.FieldType };
        TextBox reasonBox = new() { Text = field.FlagReason ?? string.Empty };
        CheckBox flaggedBox = new()
        {
            Content = "Flagged",
            IsChecked = field.Flagged,
            VerticalAlignment = VerticalAlignment.Center
        };
        TextBlock errorText = new()
        {
            Foreground = new SolidColorBrush(Color.Parse("#F75464")),
            TextWrapping = TextWrapping.Wrap
        };

        StackPanel form = new() { Spacing = 8 };
        form.Children.Add(LabeledControl("Field name", nameBox));
        form.Children.Add(LabeledControl("Injected into", typeNameBox));
        form.Children.Add(LabeledControl("Target assembly", ReadOnlyText(field.AssemblyName)));
        form.Children.Add(LabeledControl("Field type", fieldTypeBox));
        form.Children.Add(LabeledControl("Flag reason", reasonBox));
        form.Children.Add(errorText);

        Button save = new() { Content = "Save", Classes = { "primary" } };
        save.Click += (_, _) =>
        {
            errorText.Text = string.Empty;
            string name = nameBox.Text?.Trim() ?? string.Empty;
            string typeName = typeNameBox.Text?.Trim() ?? string.Empty;
            if (name.Length == 0 || typeName.Length == 0)
            {
                errorText.Text = "The field name and injected type cannot be empty.";
                return;
            }

            string previousName = field.Name;
            string previousTypeName = field.TypeName;
            string previousFieldType = field.FieldType;
            bool previousFlagged = field.Flagged;
            string? previousReason = field.FlagReason;

            field.Name = name;
            field.TypeName = typeName;
            field.FieldType = fieldTypeBox.Text?.Trim() ?? string.Empty;
            field.Flagged = flaggedBox.IsChecked == true;
            field.FlagReason = field.Flagged
                ? (string.IsNullOrWhiteSpace(reasonBox.Text) ? "Manually flagged." : reasonBox.Text!.Trim())
                : null;

            if (_session.Project != null && !field.IsValid(_session.Project))
            {
                field.Name = previousName;
                field.TypeName = previousTypeName;
                field.FieldType = previousFieldType;
                field.Flagged = previousFlagged;
                field.FlagReason = previousReason;
                errorText.Text = "The injected field is not valid for the current target assembly.";
                return;
            }

            _session.Save();
            SetTabTitle(field, $"{field.TypeName}::{field.Name}");
            RefreshTree();
            RefreshFlaggedList();
            UpdateProjectHeader();
            StatusText.Text = $"Saved field {field.TypeName}::{field.Name}.";
        };

        Button remove = new() { Content = "Remove", Classes = { "danger" } };
        remove.Click += async (_, _) => await RemoveItemAsync(field);

        return BuildEditorLayout($"{field.TypeName}::{field.Name}", field.AssemblyName, form, flaggedBox, save, remove);
    }

    private static Control BuildEditorLayout(string title, string subtitle, Control body, params Control[] actions) =>
        BuildEditorLayout(title, subtitle, body, true, actions);

    private static Control BuildEditorLayout(string title, string subtitle, Control body, bool scrollBody, params Control[] actions)
    {
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*,Auto"),
            Margin = new Thickness(18)
        };

        StackPanel heading = new() { Spacing = 3 };
        heading.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        heading.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        root.Children.Add(heading);

        Control content;
        if (scrollBody)
        {
            content = new ScrollViewer
            {
                Content = body,
                Margin = new Thickness(0, 14, 0, 10)
            };
        }
        else
        {
            body.Margin = new Thickness(0, 14, 0, 10);
            content = body;
        }

        Grid.SetRow(content, 1);
        root.Children.Add(content);

        StackPanel buttons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        foreach (Control action in actions)
        {
            buttons.Children.Add(action);
        }

        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);
        return root;
    }

    private static Control LabeledControl(string label, Control input)
    {
        StackPanel panel = new() { Spacing = 4 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"))
        });
        input.HorizontalAlignment = HorizontalAlignment.Stretch;
        panel.Children.Add(input);
        return panel;
    }

    private static Control ReadOnlyText(string text)
    {
        TextBlock block = new()
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.Parse("#CDD0D6")),
            TextWrapping = TextWrapping.Wrap
        };
        return block;
    }

    private void OpenTab(object key, string title, Control content)
    {
        if (!_tabs.TryGetValue(key, out TabEntry? entry))
        {
            TextBlock titleBlock = new()
            {
                Text = title,
                VerticalAlignment = VerticalAlignment.Center
            };
            Button close = new()
            {
                Content = "×",
                Width = 18,
                Height = 18,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
                FontSize = 14,
                Focusable = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(close, "Close tab");
            close.Click += (_, e) =>
            {
                e.Handled = true;
                CloseTab(key);
            };

            StackPanel header = new()
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6
            };
            header.Children.Add(titleBlock);
            header.Children.Add(close);

            TabItem tab = new() { Header = header };
            entry = new TabEntry(tab, titleBlock);
            _tabs.Add(key, entry);
            EditorTabs.Items.Add(tab);
        }
        else
        {
            entry.Title.Text = title;
        }

        entry.Tab.Content = content;
        EditorTabs.SelectedItem = entry.Tab;
    }

    private void SetTabTitle(object key, string title)
    {
        if (_tabs.TryGetValue(key, out TabEntry? entry))
        {
            entry.Title.Text = title;
        }
    }

    private void CloseTab(object key)
    {
        if (!_tabs.Remove(key, out TabEntry? entry))
        {
            return;
        }

        bool wasSelected = ReferenceEquals(EditorTabs.SelectedItem, entry.Tab);
        EditorTabs.Items.Remove(entry.Tab);
        if (wasSelected && EditorTabs.ItemCount > 0)
        {
            EditorTabs.SelectedIndex = 0;
        }
    }

    private static Control BuildDetailsPanel(
        string title,
        IReadOnlyList<(string Label, string Value)> rows,
        string body)
    {
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            Margin = new Thickness(18)
        };

        TextBlock heading = new()
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED")),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        root.Children.Add(heading);

        StackPanel meta = new()
        {
            Spacing = 5,
            Margin = new Thickness(0, 14, 0, 14)
        };
        Grid.SetRow(meta, 1);
        root.Children.Add(meta);

        foreach ((string label, string value) in rows)
        {
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("170,*") };
            row.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
                VerticalAlignment = VerticalAlignment.Top
            });

            TextBlock valueBlock = new()
            {
                Text = value,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(Color.Parse("#D5D8DD"))
            };
            Grid.SetColumn(valueBlock, 1);
            row.Children.Add(valueBlock);
            meta.Children.Add(row);
        }

        TextBox bodyBox = new()
        {
            Text = body,
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 12,
            Background = new SolidColorBrush(Color.Parse("#1E1F22")),
            Foreground = new SolidColorBrush(Color.Parse("#CDD0D6")),
            BorderBrush = new SolidColorBrush(Color.Parse("#3C3F45")),
            BorderThickness = new Thickness(1)
        };
        Grid.SetRow(bodyBox, 2);
        root.Children.Add(bodyBox);

        return root;
    }

    private async Task<HookPreview> BuildHookPreviewAsync(
        Hook hook,
        string typeName,
        MethodSignature? signature,
        bool includeIl,
        bool includeSource)
    {
        if (_session.Project == null || _session.ProjectPath == null)
        {
            const string missingProject = "No project is loaded.";
            return new HookPreview(missingProject, missingProject, missingProject, missingProject, false);
        }

        if (signature == null)
        {
            const string missingSignature = "The hook has no method signature.";
            return new HookPreview(missingSignature, missingSignature, missingSignature, missingSignature, false);
        }

        using AssemblyLoader beforeLoader = new(_session.Project, _session.ProjectPath, deferLoading: true);
        using AssemblyLoader afterLoader = new(_session.Project, _session.ProjectPath, deferLoading: true);

        Mono.Cecil.MethodDefinition? beforeMethod = beforeLoader.GetMethod(hook.AssemblyName, typeName, signature);
        Mono.Cecil.MethodDefinition? afterMethod = afterLoader.GetMethod(hook.AssemblyName, typeName, signature);
        if (beforeMethod?.HasBody != true || afterMethod?.HasBody != true)
        {
            const string missingMethod = "The target method was not found or has no body.";
            return new HookPreview(missingMethod, missingMethod, missingMethod, missingMethod, false);
        }

        ILWeaver beforeWeaver = new(beforeMethod.Body) { Module = beforeMethod.Module };
        hook.PreparePatch(beforeMethod, beforeWeaver);

        ILWeaver afterWeaver = new(afterMethod.Body) { Module = afterMethod.Module };
        hook.PreparePatch(afterMethod, afterWeaver);

        bool patchApplied;
        try
        {
            patchApplied = hook.ApplyPatch(afterMethod, afterWeaver);
        }
        catch (Exception ex)
        {
            patchApplied = false;
            System.Diagnostics.Debug.WriteLine($"ApplyPatch threw: {ex}");
        }

        string ilBefore = includeIl ? beforeWeaver.ToString() : string.Empty;
        string ilAfter = includeIl
            ? (patchApplied ? afterWeaver.ToString() : $"Failed to apply patch for '{hook.Name}'.")
            : string.Empty;

        string codeBefore = string.Empty;
        string codeAfter = string.Empty;
        if (includeSource)
        {
            Task<string> beforeTask = hook.BaseHook == null
                ? Decompiler.GetSourceCode(beforeMethod)
                : Decompiler.GetSourceCode(beforeMethod, beforeWeaver);
            Task<string> afterTask = patchApplied
                ? Decompiler.GetSourceCode(afterMethod, afterWeaver)
                : Task.FromResult(ilAfter.Length == 0 ? $"Failed to apply patch for '{hook.Name}'." : ilAfter);

            string[] source = await Task.WhenAll(beforeTask, afterTask).ConfigureAwait(false);
            codeBefore = source[0];
            codeAfter = source[1];
        }

        return new HookPreview(ilBefore, ilAfter, codeBefore, codeAfter, patchApplied);
    }

    private string BuildDocsPlacement(Hook hook)
    {
        string? docsPath = _settings.DocsPath;
        if (string.IsNullOrWhiteSpace(docsPath))
        {
            return "// No docs path configured. Generate docs or set one in settings.";
        }

        if (!File.Exists(docsPath))
        {
            return $"// Docs file not found: {docsPath}";
        }

        string? code = DocsCache.GetDocsPlacement(docsPath, hook.Name);
        if (string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(hook.HookName))
        {
            code = DocsCache.GetDocsPlacement(docsPath, hook.HookName);
        }

        return string.IsNullOrEmpty(code)
            ? "// Hook not found in docs.json or has no docs placement code."
            : code;
    }

    private TextEditor CreateCodeBox(string text, bool csharp = false, bool zeroBasedLines = false, bool json = false)
    {
        TextEditor editor = new()
        {
            Text = text,
            IsReadOnly = true,
            ShowLineNumbers = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 12,
            Background = new SolidColorBrush(Color.Parse("#1E1F22")),
            Foreground = new SolidColorBrush(Color.Parse("#CDD0D6")),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        if (zeroBasedLines)
        {
            ObservableCollection<Control> margins = editor.TextArea.LeftMargins;
            for (int i = 0; i < margins.Count; i++)
            {
                if (margins[i] is LineNumberMargin lineNumberMargin)
                {
                    ZeroBasedLineNumberMargin replacement = new()
                    {
                        MinWidthInDigits = lineNumberMargin.MinWidthInDigits
                    };
                    replacement.SetValue(TextBlock.ForegroundProperty, editor.LineNumbersForeground);
                    margins[i] = replacement;
                    break;
                }
            }
        }

        string? languageId = csharp ? "csharp" : json ? "json" : null;
        if (languageId != null)
        {
            try
            {
                TextMateInstallation installation = editor.InstallTextMate(TextMateRegistry);
                installation.SetGrammar(TextMateRegistry.GetScopeByLanguageId(languageId));
                _textMateInstallations.Add(installation);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"TextMate setup failed: {ex}");
            }
        }

        return editor;
    }

    private async Task<string?> PickServerFolderAsync(string title)
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        if (folders.Count == 0)
        {
            return null;
        }

        string rawPath = folders[0].Path.LocalPath;
        (string path, bool looksValid) = await Task.Run(() =>
        {
            string normalized = ServerFolder.Normalize(rawPath);
            return (normalized, ServerFolder.LooksValid(normalized));
        });

        if (!looksValid)
        {
            bool proceed = await MessageDialog.ShowAsync(
                this,
                $"The folder '{path}' does not contain any .dll files. Use it anyway?",
                "No assemblies found",
                confirm: true);

            if (!proceed)
            {
                return null;
            }
        }

        return path;
    }

    private void RefreshTree()
    {
        ObjectTree.Items.Clear();

        if (_session.Project == null)
        {
            return;
        }

        string query = SearchBox.Text?.Trim() ?? string.Empty;
        bool flaggedOnly = FlaggedOnlyCheck.IsChecked == true;

        TreeViewItem projectNode = new()
        {
            Header = _session.Project.Name,
            Tag = _session.Project,
            IsExpanded = true
        };

        foreach (Manifest manifest in _session.Project.Manifests)
        {
            TreeViewItem manifestNode = new()
            {
                Header = manifest.AssemblyName,
                Tag = manifest,
                IsExpanded = true
            };
            AttachManifestMenu(manifestNode, manifest);

            List<TreeViewItem> hookNodes = new();
            IEnumerable<IGrouping<string, Hook>> hookGroups = manifest.Hooks
                .Where(h => (!flaggedOnly || h.Flagged) && MatchesHook(h, query))
                .GroupBy(h => NormalizeHookCategory(h.HookCategory))
                .OrderBy(g => g.Key.Length == 0 ? 1 : 0)
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

            foreach (IGrouping<string, Hook> group in hookGroups)
            {
                List<TreeViewItem> groupNodes = group
                    .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(hook =>
                    {
                        TreeViewItem node = new()
                        {
                            Header = hook.Name,
                            Tag = hook,
                            Foreground = new SolidColorBrush(Color.Parse(hook.Flagged ? "#E0A956" : "#CDD0D6"))
                        };
                        AttachFlagMenu(node, hook);
                        return node;
                    })
                    .ToList();

                if (group.Key.Length == 0)
                {
                    hookNodes.AddRange(groupNodes);
                    continue;
                }

                HookCategoryNode category = new(group.Key, manifest);
                TreeViewItem categoryNode = new()
                {
                    Header = $"{group.Key} ({groupNodes.Count})",
                    Tag = category,
                    Foreground = new SolidColorBrush(Color.Parse(
                        manifest.Hooks.Any(h =>
                            h.Flagged &&
                            string.Equals(NormalizeHookCategory(h.HookCategory), group.Key, StringComparison.OrdinalIgnoreCase))
                            ? "#E0A956"
                            : "#CDD0D6")),
                    IsExpanded = query.Length > 0
                };
                AttachHookCategoryFlagMenu(categoryNode, category);

                foreach (TreeViewItem node in groupNodes)
                {
                    categoryNode.Items.Add(node);
                }

                hookNodes.Add(categoryNode);
            }

            List<TreeViewItem> modifierNodes = new();
            foreach (Modifier modifier in manifest.Modifiers
                         .Where(m => (!flaggedOnly || m.Flagged) && Matches(m.Name, query))
                         .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
            {
                TreeViewItem node = new()
                {
                    Header = modifier.Name,
                    Tag = modifier,
                    Foreground = new SolidColorBrush(Color.Parse(modifier.Flagged ? "#E0A956" : "#CDD0D6"))
                };
                AttachFlagMenu(node, modifier);
                modifierNodes.Add(node);
            }

            List<TreeViewItem> fieldNodes = new();
            foreach (Field field in manifest.Fields
                         .Where(f => (!flaggedOnly || f.Flagged) && Matches($"{f.TypeName}::{f.Name}", query))
                         .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                TreeViewItem node = new()
                {
                    Header = $"{field.TypeName}::{field.Name}",
                    Tag = field,
                    Foreground = new SolidColorBrush(Color.Parse(field.Flagged ? "#E0A956" : "#CDD0D6"))
                };
                AttachFlagMenu(node, field);
                fieldNodes.Add(node);
            }

            AddCategory(manifestNode, "Hooks", manifest, hookNodes);
            AddCategory(manifestNode, "Modifiers", manifest, modifierNodes);
            AddCategory(manifestNode, "Fields", manifest, fieldNodes);

            if (manifestNode.Items.Count > 0 || (!flaggedOnly && query.Length == 0))
            {
                projectNode.Items.Add(manifestNode);
            }
        }

        if (projectNode.Items.Count == 0)
        {
            projectNode.Items.Add(new TreeViewItem
            {
                Header = flaggedOnly ? "No flagged items match." : "No assemblies in project.",
                IsEnabled = false
            });
        }

        ObjectTree.Items.Add(projectNode);
    }

    private void AddCategory(TreeViewItem manifestNode, string name, Manifest manifest, List<TreeViewItem> nodes)
    {
        if (nodes.Count == 0)
        {
            return;
        }

        CategoryNode category = new(name, manifest);
        TreeViewItem categoryNode = new()
        {
            Header = $"{name} ({nodes.Count})",
            Tag = category,
            Foreground = new SolidColorBrush(Color.Parse(
                CategoryHasFlaggedItems(name, manifest) ? "#E0A956" : "#CDD0D6")),
            IsExpanded = true
        };
        AttachCategoryFlagMenu(categoryNode, category);

        foreach (TreeViewItem node in nodes)
        {
            categoryNode.Items.Add(node);
        }

        manifestNode.Items.Add(categoryNode);
    }

    private static bool CategoryHasFlaggedItems(string name, Manifest manifest) =>
        name switch
        {
            "Hooks" => manifest.Hooks.Any(h => h.Flagged),
            "Modifiers" => manifest.Modifiers.Any(m => m.Flagged),
            "Fields" => manifest.Fields.Any(f => f.Flagged),
            _ => false
        };

    private void AttachFlagMenu(TreeViewItem node, object target)
    {
        ContextMenu menu = new();

        MenuItem flag = new() { Header = "Flag" };
        flag.Click += (_, _) => SetFlag(target, true);
        menu.Items.Add(flag);

        MenuItem unflag = new() { Header = "Unflag" };
        unflag.Click += (_, _) => SetFlag(target, false);
        menu.Items.Add(unflag);

        menu.Items.Add(new Separator());

        MenuItem remove = new() { Header = "Remove" };
        remove.Click += async (_, _) => await RemoveItemAsync(target);
        menu.Items.Add(remove);

        node.ContextMenu = menu;
    }

    private void AttachManifestMenu(TreeViewItem node, Manifest manifest)
    {
        ContextMenu menu = new();

        MenuItem addHook = new() { Header = "New hook..." };
        addHook.Click += async (_, _) => await AddHookAsync();
        menu.Items.Add(addHook);

        MenuItem verify = new() { Header = "Verify project" };
        verify.Click += async (_, _) => await VerifyProjectAsync();
        menu.Items.Add(verify);

        menu.Items.Add(new Separator());

        MenuItem remove = new() { Header = "Remove assembly" };
        remove.Click += async (_, _) => await RemoveManifestAsync(manifest);
        menu.Items.Add(remove);

        node.ContextMenu = menu;
    }

    private void AttachCategoryFlagMenu(TreeViewItem node, CategoryNode category)
    {
        ContextMenu menu = new();

        MenuItem flagAll = new() { Header = "Flag all" };
        flagAll.Click += (_, _) => SetCategoryFlag(category, true);
        menu.Items.Add(flagAll);

        MenuItem unflagAll = new() { Header = "Unflag all" };
        unflagAll.Click += (_, _) => SetCategoryFlag(category, false);
        menu.Items.Add(unflagAll);

        node.ContextMenu = menu;
    }

    private void AttachHookCategoryFlagMenu(TreeViewItem node, HookCategoryNode category)
    {
        ContextMenu menu = new();

        MenuItem flagAll = new() { Header = "Flag all" };
        flagAll.Click += (_, _) => SetHookCategoryFlag(category, true);
        menu.Items.Add(flagAll);

        MenuItem unflagAll = new() { Header = "Unflag all" };
        unflagAll.Click += (_, _) => SetHookCategoryFlag(category, false);
        menu.Items.Add(unflagAll);

        node.ContextMenu = menu;
    }

    private void SetFlag(object target, bool flagged)
    {
        string name;
        switch (target)
        {
            case Hook hook:
                hook.Flagged = flagged;
                hook.FlagReason = flagged ? "Manually flagged." : null;
                name = hook.Name;
                ShowHook(hook);
                break;

            case Modifier modifier:
                modifier.Flagged = flagged;
                modifier.FlagReason = flagged ? "Manually flagged." : null;
                name = modifier.Name;
                ShowModifier(modifier);
                break;

            case Field field:
                field.Flagged = flagged;
                field.FlagReason = flagged ? "Manually flagged." : null;
                name = $"{field.TypeName}::{field.Name}";
                ShowField(field);
                break;

            default:
                return;
        }

        _session.Save();
        RefreshTree();
        RefreshFlaggedList();
        StatusText.Text = $"{(flagged ? "Flagged" : "Unflagged")} {name}.";
    }

    private void SetCategoryFlag(CategoryNode category, bool flagged)
    {
        switch (category.Name)
        {
            case "Hooks":
                foreach (Hook hook in category.Manifest.Hooks)
                {
                    hook.Flagged = flagged;
                    hook.FlagReason = flagged ? "Manually flagged." : null;
                }

                break;

            case "Modifiers":
                foreach (Modifier modifier in category.Manifest.Modifiers)
                {
                    modifier.Flagged = flagged;
                    modifier.FlagReason = flagged ? "Manually flagged." : null;
                }

                break;

            case "Fields":
                foreach (Field field in category.Manifest.Fields)
                {
                    field.Flagged = flagged;
                    field.FlagReason = flagged ? "Manually flagged." : null;
                }

                break;
        }

        _session.Save();
        RefreshTree();
        RefreshFlaggedList();
        StatusText.Text = $"{(flagged ? "Flagged" : "Unflagged")} all {category.Name.ToLowerInvariant()} in {category.Manifest.AssemblyName}.";
    }

    private void SetHookCategoryFlag(HookCategoryNode category, bool flagged)
    {
        foreach (Hook hook in category.Manifest.Hooks.Where(
                     h => string.Equals(NormalizeHookCategory(h.HookCategory), category.Name, StringComparison.OrdinalIgnoreCase)))
        {
            hook.Flagged = flagged;
            hook.FlagReason = flagged ? "Manually flagged." : null;
        }

        _session.Save();
        RefreshTree();
        RefreshFlaggedList();
        StatusText.Text = $"{(flagged ? "Flagged" : "Unflagged")} all {category.Name} hooks in {category.Manifest.AssemblyName}.";
    }

    private async Task RemoveItemAsync(object target)
    {
        if (_session.Project == null)
        {
            return;
        }

        string description;
        Manifest? manifest;
        switch (target)
        {
            case Hook hook:
                manifest = _session.Project.GetManifest(hook.AssemblyName);
                description = $"Remove hook '{hook.Name}'?";
                break;

            case Modifier modifier:
                manifest = _session.Project.GetManifest(modifier.AssemblyName);
                description = $"Remove modifier '{modifier.Name}'?";
                break;

            case Field field:
                manifest = _session.Project.GetManifest(field.AssemblyName);
                description = $"Remove field '{field.TypeName}::{field.Name}'?";
                break;

            default:
                return;
        }

        if (manifest == null)
        {
            return;
        }

        bool remove = await MessageDialog.ShowAsync(this, description, "Remove item", confirm: true);
        if (!remove)
        {
            return;
        }

        switch (target)
        {
            case Hook hook:
                manifest.Hooks.Remove(hook);
                foreach (Hook child in _session.Project.AllHooks())
                {
                    if (child.BaseHook != hook &&
                        !(child.BaseHookName != null && string.Equals(child.BaseHookName, hook.Name, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    child.BaseHook = null;
                    child.BaseHookName = null;
                    child.Flagged = true;
                    child.FlagReason = $"Base hook '{hook.Name}' was removed.";
                }

                CloseTab(hook);
                break;

            case Modifier modifier:
                manifest.Modifiers.Remove(modifier);
                CloseTab(modifier);
                break;

            case Field field:
                manifest.Fields.Remove(field);
                CloseTab(field);
                break;
        }

        _session.Save();
        RefreshTree();
        RefreshFlaggedList();
        UpdateProjectHeader();
        StatusText.Text = "Item removed.";
        AppendLog(description);
    }

    private async Task RemoveManifestAsync(Manifest manifest)
    {
        if (_session.Project == null)
        {
            return;
        }

        int count = manifest.Hooks.Count + manifest.Modifiers.Count + manifest.Fields.Count;
        bool remove = await MessageDialog.ShowAsync(
            this,
            $"Remove assembly '{manifest.AssemblyName}' and its {count} item(s) from the project?",
            "Remove assembly",
            confirm: true);

        if (!remove)
        {
            return;
        }

        _session.Project.RemoveManifest(manifest.AssemblyName);
        foreach (object key in _tabs.Keys.ToArray())
        {
            if (key is Hook hook && string.Equals(hook.AssemblyName, manifest.AssemblyName, StringComparison.OrdinalIgnoreCase) ||
                key is Modifier modifier && string.Equals(modifier.AssemblyName, manifest.AssemblyName, StringComparison.OrdinalIgnoreCase) ||
                key is Field field && string.Equals(field.AssemblyName, manifest.AssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                CloseTab(key);
            }
        }

        _session.Reload();
        RefreshTree();
        RefreshFlaggedList();
        RenderVerification(_session.LastVerification);
        UpdateProjectHeader();
        StatusText.Text = $"Removed assembly {manifest.AssemblyName}.";
        AppendLog($"Removed assembly from project: {manifest.AssemblyName}");
    }

    private static bool MatchesHook(Hook hook, string query) =>
        Matches(hook.Name, query) ||
        Matches(hook.HookName, query) ||
        Matches(hook.HookTypeName, query) ||
        Matches(hook.TypeName, query) ||
        Matches(hook.AssemblyName, query) ||
        Matches(hook.HookCategory, query) ||
        Matches(hook.BaseHookName, query) ||
        Matches(hook.FlagReason, query) ||
        Matches(hook.HookDescription, query) ||
        Matches(hook.Signature?.ToString(), query);

    private static string NormalizeHookCategory(string? category) =>
        string.IsNullOrWhiteSpace(category) ? string.Empty : category.Trim();

    private static bool Matches(string? text, string query) =>
        string.IsNullOrEmpty(query) || (text?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

    private void RefreshFlaggedList()
    {
        FlaggedList.Items.Clear();

        if (_session.Project == null)
        {
            return;
        }

        foreach (Hook hook in _session.Project.AllHooks().Where(h => h.Flagged).OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase))
        {
            FlaggedList.Items.Add(new ListBoxItem
            {
                Content = BuildFlaggedRow(hook.Name, hook.FlagReason ?? "Unknown reason"),
                Tag = hook
            });
        }

        foreach (Modifier modifier in _session.Project.AllModifiers().Where(m => m.Flagged).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            FlaggedList.Items.Add(new ListBoxItem
            {
                Content = BuildFlaggedRow(modifier.Name, modifier.FlagReason ?? "Unknown reason"),
                Tag = modifier
            });
        }

        foreach (Field field in _session.Project.AllFields().Where(f => f.Flagged).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            FlaggedList.Items.Add(new ListBoxItem
            {
                Content = BuildFlaggedRow($"{field.TypeName}::{field.Name}", field.FlagReason ?? "Unknown reason"),
                Tag = field
            });
        }

        if (FlaggedList.Items.Count == 0)
        {
            FlaggedList.Items.Add(new ListBoxItem
            {
                Content = "No flagged items.",
                IsEnabled = false
            });
        }
    }

    private static Control BuildFlaggedRow(string title, string subtitle)
    {
        StackPanel panel = new() { Spacing = 2, Margin = new Thickness(2) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            Foreground = new SolidColorBrush(Color.Parse("#E0A956")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(new TextBlock
        {
            Text = subtitle,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            TextWrapping = TextWrapping.Wrap
        });
        return panel;
    }

    private void RenderVerification(VerificationResult? result)
    {
        if (result == null)
        {
            return;
        }

        if (!result.HasChanges)
        {
            AppendLog("Verification: no changes detected.");
            return;
        }

        AppendLog("Verification found changes:");
        foreach (string message in result.Messages())
        {
            AppendLog($"  {message}");
        }
    }

    private int CountFlagged()
    {
        if (_session.Project == null)
        {
            return 0;
        }

        return _session.Project.AllHooks().Count(h => h.Flagged) +
               _session.Project.AllModifiers().Count(m => m.Flagged) +
               _session.Project.AllFields().Count(f => f.Flagged);
    }

    private void UpdateProjectHeader()
    {
        if (_session.Project == null)
        {
            ProjectTitle.Text = "No project";
            ProjectSubtitle.Text = "Open a project to begin.";
            Title = "Oxide Patcher";
            UpdateActionState();
            return;
        }

        ProjectTitle.Text = _session.Project.Name;
        ProjectSubtitle.Text = string.IsNullOrWhiteSpace(_session.Project.TargetDirectory)
            ? "No server folder set."
            : _session.Project.TargetDirectory;
        Title = $"{_session.Project.Name} - Oxide Patcher";
        UpdateActionState();
    }

    private void SetBusy(bool busy, string? status = null)
    {
        _busy = busy;
        BusyBar.IsVisible = busy;
        BusyBar.IsIndeterminate = busy;
        if (status != null)
        {
            StatusText.Text = status;
        }

        if (!busy)
        {
            EndLogProgress();
        }

        UpdateActionState();
    }

    private void ShowPatchLog()
    {
        LogTabs.SelectedItem = PatchLogTab;
    }

    private void BeginLogProgress(string label)
    {
        _logProgressLabel = label;
        ShowPatchLog();
        PatchProgressPanel.IsVisible = true;
        PatchProgressText.Text = label;
        PatchProgressBar.IsIndeterminate = true;
        PatchProgressBar.Maximum = 1;
        PatchProgressBar.Value = 0;
    }

    private void ReportLogProgress(int current, int total)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ReportLogProgress(current, total));
            return;
        }

        PatchProgressPanel.IsVisible = true;
        PatchProgressBar.IsIndeterminate = total <= 0;
        int maximum = Math.Max(1, total);
        PatchProgressBar.Maximum = maximum;
        PatchProgressBar.Value = Math.Clamp(current, 0, maximum);
        PatchProgressText.Text = total > 0
            ? $"{_logProgressLabel} {current}/{total}"
            : _logProgressLabel;
    }

    private void EndLogProgress()
    {
        PatchProgressPanel.IsVisible = false;
        PatchProgressBar.IsIndeterminate = true;
        PatchProgressBar.Maximum = 1;
        PatchProgressBar.Value = 0;
        PatchProgressText.Text = string.Empty;
        _logProgressLabel = string.Empty;
    }

    private void UpdateActionState()
    {
        bool hasProject = _session.Project != null;
        bool canWork = hasProject && _session.Loader != null && !_busy;

        SearchBox.IsEnabled = hasProject && !_busy;
        ObjectTree.IsEnabled = hasProject && !_busy;
    }

    private void AppendLog(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => AppendLog(message));
            return;
        }

        LogList.Items.Add(message);
        LogList.ScrollIntoView(message);
    }

    private async void CopyLogSelected_Click(object? sender, RoutedEventArgs e)
    {
        List<string> lines = LogList.SelectedItems?.OfType<string>().ToList() ?? new List<string>();
        if (lines.Count == 0)
        {
            lines = LogList.Items.OfType<string>().ToList();
        }

        await SetClipboardTextAsync(string.Join(Environment.NewLine, lines));
    }

    private async void CopyLogAll_Click(object? sender, RoutedEventArgs e)
    {
        await SetClipboardTextAsync(string.Join(Environment.NewLine, LogList.Items.OfType<string>()));
    }

    private void ClearLog_Click(object? sender, RoutedEventArgs e)
    {
        LogList.Items.Clear();
    }

    private async Task SetClipboardTextAsync(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private void OnEngineLog(string message) => AppendLog(message);

    private void OnEngineError(string title, string message)
    {
        AppendLog($"ERROR [{title}] {message}");
        Dispatcher.UIThread.Post(async () =>
        {
            if (IsVisible)
            {
                await MessageDialog.ShowAsync(this, message, title, true);
            }
        });
    }

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchBox.IsFocused && !string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        PatcherContext.LogMessage -= OnEngineLog;
        PatcherContext.ErrorReported -= OnEngineError;
        _session.Dispose();
    }

    private sealed record CategoryNode(string Name, Manifest Manifest);
    private sealed record HookCategoryNode(string Name, Manifest Manifest);
    private sealed record HookPreview(string ILBefore, string ILAfter, string CodeBefore, string CodeAfter, bool PatchApplied);
    private sealed record TabEntry(TabItem Tab, TextBlock Title);
}
