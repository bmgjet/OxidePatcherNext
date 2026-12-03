using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Oxide.Patcher.Ui;

public partial class NewProjectWindow : Window
{
    public NewProjectWindow()
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        ProjectFileBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Oxide.opj");
    }

    public NewProjectWindow(string? serverFolder) : this()
    {
        if (string.IsNullOrWhiteSpace(serverFolder))
        {
            return;
        }

        string normalized = ServerFolder.Normalize(serverFolder);
        TargetFolderBox.Text = normalized;
        ProjectFileBox.Text = Path.Combine(normalized, "Oxide.opj");
    }

    private async void BrowseFolder_Click(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select the Rust managed folder",
            AllowMultiple = false
        });

        if (folders.Count == 0)
        {
            return;
        }

        string selected = ServerFolder.Normalize(folders[0].Path.LocalPath);
        TargetFolderBox.Text = selected;
        if (string.IsNullOrWhiteSpace(ProjectFileBox.Text))
        {
            ProjectFileBox.Text = Path.Combine(selected, "Oxide.opj");
        }
    }

    private async void BrowseProjectFile_Click(object? sender, RoutedEventArgs e)
    {
        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save project as",
            SuggestedFileName = string.IsNullOrWhiteSpace(ProjectFileBox.Text) ? "Oxide.opj" : Path.GetFileName(ProjectFileBox.Text),
            DefaultExtension = "opj",
            FileTypeChoices = new[]
            {
                new FilePickerFileType("Oxide project")
                {
                    Patterns = new[] { "*.opj" }
                }
            }
        });

        if (file != null)
        {
            ProjectFileBox.Text = file.Path.LocalPath;
        }
    }

    private async void Create_Click(object? sender, RoutedEventArgs e)
    {
        ValidationText.Text = "Checking server folder...";

        string rawTarget = TargetFolderBox.Text ?? string.Empty;
        string target;
        bool exists;
        bool hasAssemblies;
        try
        {
            (target, exists, hasAssemblies) = await Task.Run(() =>
            {
                string normalized = ServerFolder.Normalize(rawTarget);
                if (string.IsNullOrWhiteSpace(normalized) || !Directory.Exists(normalized))
                {
                    return (normalized, false, false);
                }

                bool assemblies = Directory.EnumerateFiles(normalized).Any(f =>
                    f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                    f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                return (normalized, true, assemblies);
            });
        }
        catch (Exception ex)
        {
            ValidationText.Text = $"The server folder could not be checked: {ex.Message}";
            return;
        }

        if (!exists)
        {
            ValidationText.Text = "The server folder does not exist.";
            return;
        }

        TargetFolderBox.Text = target;
        ValidationText.Text = string.Empty;

        if (!hasAssemblies)
        {
            bool proceed = await MessageDialog.ShowAsync(
                this,
                "The selected folder does not contain any .dll or .exe files. Create the project anyway?",
                "Empty server folder",
                confirm: true);

            if (!proceed)
            {
                return;
            }
        }

        string projectPath = ProjectFileBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            projectPath = Path.Combine(target, "Oxide.opj");
        }
        else if (!Path.IsPathRooted(projectPath))
        {
            projectPath = Path.Combine(target, projectPath);
        }

        if (!projectPath.EndsWith(".opj", StringComparison.OrdinalIgnoreCase))
        {
            projectPath += ".opj";
        }

        projectPath = Path.GetFullPath(projectPath);
        string? projectDirectory = Path.GetDirectoryName(projectPath);
        if (string.IsNullOrWhiteSpace(projectDirectory) || !Directory.Exists(projectDirectory))
        {
            ValidationText.Text = "The project file folder does not exist.";
            return;
        }

        string name = NameBox.Text?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            ValidationText.Text = "The project name cannot be empty.";
            return;
        }

        if (File.Exists(projectPath))
        {
            bool overwrite = await MessageDialog.ShowAsync(
                this,
                $"The file '{projectPath}' already exists. Overwrite it?",
                "Replace project",
                confirm: true);

            if (!overwrite)
            {
                return;
            }
        }

        try
        {
            Project project = new()
            {
                Name = name,
                TargetDirectory = target
            };
            ValidationText.Text = "Creating project...";
            await Task.Run(() => project.Save(projectPath));
            Close(new StartupSelection(projectPath, target));
        }
        catch (Exception ex)
        {
            ValidationText.Text = $"The project could not be created: {ex.Message}";
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(null);
}
