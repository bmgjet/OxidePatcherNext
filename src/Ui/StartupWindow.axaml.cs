using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Oxide.Patcher.Ui;

public partial class StartupWindow : Window
{
    private readonly PatcherSettings _settings;

    public event EventHandler<StartupSelection?>? Completed;

    public StartupWindow()
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        _settings = PatcherSettings.Load();
        RecentList.ItemsSource = _settings.RecentProjects;
        RecentList.SelectedIndex = _settings.RecentProjects.Count > 0 ? 0 : -1;
        EmptyRecentText.IsVisible = _settings.RecentProjects.Count == 0;
        RecentList.DoubleTapped += RecentList_DoubleTapped;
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
            OpenProjectPath(files[0].Path.LocalPath);
        }
    }

    private async void NewProject_Click(object? sender, RoutedEventArgs e)
    {
        NewProjectWindow dialog = new();
        StartupSelection? selection = await dialog.ShowDialog<StartupSelection?>(this);
        if (selection != null)
        {
            Complete(selection);
        }
    }

    private async void UseServerFolder_Click(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select the Rust server folder",
            AllowMultiple = false
        });

        if (folders.Count == 0)
        {
            return;
        }

        NewProjectWindow dialog = new(folders[0].Path.LocalPath);
        StartupSelection? selection = await dialog.ShowDialog<StartupSelection?>(this);
        if (selection != null)
        {
            Complete(selection);
        }
    }

    private void OpenSelected_Click(object? sender, RoutedEventArgs e) => OpenSelected();

    private void RecentList_DoubleTapped(object? sender, TappedEventArgs e) => OpenSelected();

    private void OpenSelected()
    {
        if (RecentList.SelectedItem is string path)
        {
            OpenProjectPath(path);
        }
        else
        {
            StatusText.Text = "Select a recent project first.";
        }
    }

    private void OpenProjectPath(string path)
    {
        if (!File.Exists(path))
        {
            StatusText.Text = $"The project file does not exist: {path}";
            return;
        }

        _settings.AddRecentProject(path);
        _settings.Save();
        Complete(new StartupSelection(path, null));
    }

    private void Complete(StartupSelection selection)
    {
        if (Completed == null)
        {
            Close();
            return;
        }

        Completed.Invoke(this, selection);
    }

    private void Quit_Click(object? sender, RoutedEventArgs e) => Close();
}
