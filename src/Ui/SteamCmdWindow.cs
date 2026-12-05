using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Oxide.Patcher.Ui;

internal sealed record SteamCmdUpdateResult(
    bool Success,
    int ExitCode,
    string SteamCmdPath,
    string InstallDirectory,
    string Branch,
    string? ManagedDirectory,
    bool UseManagedDirectory);

internal sealed class SteamCmdWindow : Window
{
    private readonly PatcherSettings _settings;
    private readonly bool _canSwitchProject;
    private readonly TextBox _steamCmdBox = new();
    private readonly TextBox _installBox = new();
    private readonly ComboBox _branchBox = new()
    {
        IsEditable = true,
        ItemsSource = new[] { "public", "staging", "new-engine" },
        PlaceholderText = "public, staging, new-engine, or another Steam beta branch"
    };
    private readonly TextBox _previewBox = new();
    private readonly ListBox _logList = new();
    private readonly TextBlock _statusText = new();
    private readonly TextBlock _metricsText = new();
    private readonly ProgressBar _progressBar = new()
    {
        Minimum = 0,
        Maximum = 100,
        Height = 6,
        Value = 0,
        IsIndeterminate = true,
        IsVisible = false
    };
    private static readonly Regex SteamProgressPattern = new(
        @"progress:\s*([0-9]+(?:\.[0-9]+)?)\s*\(([0-9,]+)\s*/\s*([0-9,]+)\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private readonly DispatcherTimer _diskTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Stopwatch _metricsClock = new();
    private readonly CheckBox _useManagedCheck = new();
    private readonly Button _startButton = new() { Content = "Start Update", Classes = { "primary" } };
    private readonly Button _cancelButton = new() { Content = "Cancel Update" };
    private CancellationTokenSource? _runningCts;
    private string? _managedDirectory;
    private string? _measuringDirectory;
    private int _exitCode;
    private bool _completed;
    private bool _diskSampleRunning;
    private long _lastDiskBytes;
    private double _lastDiskSeconds;
    private double _diskBytesPerSecond;

    public SteamCmdWindow(PatcherSettings settings, string? currentManagedDirectory, bool canSwitchProject)
    {
        _settings = settings;
        _canSwitchProject = canSwitchProject;
        Title = "Update Rust Server";
        Width = 840;
        Height = 720;
        MinWidth = 700;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        Content = BuildContent();
        DarkTitleBar.Apply(this);

        string configuredSteamCmd = settings.SteamCmdPath?.Trim() ?? string.Empty;
        _steamCmdBox.Text = File.Exists(configuredSteamCmd)
            ? configuredSteamCmd
            : SteamCmdUpdater.FindSteamCmd() ?? configuredSteamCmd;
        _installBox.Text = GuessInstallDirectory(settings.RustServerInstallDirectory, currentManagedDirectory);
        _branchBox.Text = SteamCmdUpdater.NormalizeBranch(settings.SteamBranch);
        _steamCmdBox.TextChanged += (_, _) => UpdatePreview();
        _installBox.TextChanged += (_, _) => UpdatePreview();
        _branchBox.PropertyChanged += (_, e) =>
        {
            if (e.Property == ComboBox.TextProperty)
            {
                UpdatePreview();
            }
        };
        _branchBox.SelectionChanged += (_, _) => UpdatePreview();
        _startButton.Click += async (_, _) => await StartUpdateAsync();
        _cancelButton.Click += (_, _) => _runningCts?.Cancel();
        _diskTimer.Tick += async (_, _) => await SampleDiskUsageAsync();
        Closing += (_, _) => _runningCts?.Cancel();
        Closed += (_, _) =>
        {
            _diskTimer.Stop();
            SaveSettings();
        };
        UpdatePreview();
        SetRunning(false);
        if (!File.Exists(_steamCmdBox.Text))
        {
            _statusText.Text = "SteamCMD was not found. It will be downloaded automatically when the update starts.";
        }
    }

    public static Task<SteamCmdUpdateResult?> ShowAsync(
        Window owner,
        PatcherSettings settings,
        string? currentManagedDirectory,
        bool canSwitchProject) =>
        new SteamCmdWindow(settings, currentManagedDirectory, canSwitchProject)
            .ShowDialog<SteamCmdUpdateResult?>(owner);

    private Control BuildContent()
    {
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,*,Auto,Auto"),
            Margin = new Thickness(18)
        };

        StackPanel heading = new() { Spacing = 4 };
        heading.Children.Add(new TextBlock
        {
            Text = "Update Rust Server",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED"))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "Run SteamCMD for Rust Dedicated on public, staging, new-engine, or any typed Steam beta branch.",
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"))
        });
        root.Children.Add(heading);

        Grid form = new()
        {
            ColumnDefinitions = new ColumnDefinitions("130,*,Auto"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            Margin = new Thickness(0, 16, 0, 10)
        };

        AddFormRow(form, 0, "SteamCMD", _steamCmdBox, async () => await BrowseSteamCmdAsync());
        _steamCmdBox.Watermark = @"C:\steamcmd\steamcmd.exe";
        AddFormRow(form, 1, "Install folder", _installBox, async () => await BrowseInstallDirectoryAsync());
        _installBox.Watermark = @"C:\RustServer";

        TextBlock branchLabel = FormLabel("Branch");
        Grid.SetRow(branchLabel, 2);
        form.Children.Add(branchLabel);
        _branchBox.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(_branchBox, 2);
        Grid.SetColumn(_branchBox, 1);
        Grid.SetColumnSpan(_branchBox, 2);
        form.Children.Add(_branchBox);

        _useManagedCheck.Content = "Switch the open project to the updated managed folder when finished";
        _useManagedCheck.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetRow(_useManagedCheck, 3);
        Grid.SetColumn(_useManagedCheck, 1);
        Grid.SetColumnSpan(_useManagedCheck, 2);
        form.Children.Add(_useManagedCheck);

        Grid.SetRow(form, 1);
        root.Children.Add(form);

        StackPanel previewPanel = new() { Spacing = 4, Margin = new Thickness(0, 0, 0, 12) };
        previewPanel.Children.Add(new TextBlock
        {
            Text = "Command preview",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"))
        });
        _previewBox.IsReadOnly = true;
        _previewBox.AcceptsReturn = true;
        _previewBox.TextWrapping = TextWrapping.Wrap;
        _previewBox.MinHeight = 54;
        _previewBox.FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");
        _previewBox.FontSize = 12;
        previewPanel.Children.Add(_previewBox);
        Grid.SetRow(previewPanel, 2);
        root.Children.Add(previewPanel);

        TextBlock logLabel = new()
        {
            Text = "SteamCMD output",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            Margin = new Thickness(0, 0, 0, 4)
        };
        Grid.SetRow(logLabel, 3);
        root.Children.Add(logLabel);

        _logList.FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");
        _logList.FontSize = 12;
        _logList.BorderBrush = new SolidColorBrush(Color.Parse("#3C3F45"));
        _logList.BorderThickness = new Thickness(1);
        Grid.SetRow(_logList, 4);
        root.Children.Add(_logList);

        StackPanel progressPanel = new() { Spacing = 6, Margin = new Thickness(0, 8, 0, 10) };
        _statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        _statusText.TextWrapping = TextWrapping.Wrap;
        _metricsText.Foreground = new SolidColorBrush(Color.Parse("#E0A956"));
        _metricsText.FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");
        _metricsText.FontSize = 12;
        _metricsText.IsVisible = false;
        progressPanel.Children.Add(_statusText);
        progressPanel.Children.Add(_progressBar);
        progressPanel.Children.Add(_metricsText);
        Grid.SetRow(progressPanel, 5);
        root.Children.Add(progressPanel);

        StackPanel buttons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        Button close = new() { Content = "Close" };
        close.Click += (_, _) => CloseWithResult();
        _cancelButton.IsEnabled = false;
        buttons.Children.Add(close);
        buttons.Children.Add(_cancelButton);
        buttons.Children.Add(_startButton);
        Grid.SetRow(buttons, 6);
        root.Children.Add(buttons);

        return root;
    }

    private static void AddFormRow(Grid form, int row, string labelText, TextBox textBox, Func<Task> browse)
    {
        TextBlock label = FormLabel(labelText);
        Grid.SetRow(label, row);
        form.Children.Add(label);

        textBox.Margin = new Thickness(0, 0, 8, 8);
        Grid.SetRow(textBox, row);
        Grid.SetColumn(textBox, 1);
        form.Children.Add(textBox);

        Button browseButton = new() { Content = "Browse..." };
        browseButton.Margin = new Thickness(0, 0, 0, 8);
        browseButton.Click += async (_, _) => await browse();
        Grid.SetRow(browseButton, row);
        Grid.SetColumn(browseButton, 2);
        form.Children.Add(browseButton);
    }

    private static TextBlock FormLabel(string text) => new()
    {
        Text = text,
        VerticalAlignment = VerticalAlignment.Center,
        Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
        Margin = new Thickness(0, 0, 10, 8)
    };

    private void UpdatePreview()
    {
        string steamCmd = _steamCmdBox.Text?.Trim() ?? string.Empty;
        string install = _installBox.Text?.Trim() ?? string.Empty;
        string branch = SelectedBranch;

        _previewBox.Text = steamCmd.Length == 0 || install.Length == 0
            ? "Select SteamCMD and a server install folder to preview the command."
            : SteamCmdUpdater.BuildDisplayCommand(steamCmd, install, branch);
    }

    private string SelectedBranch => SteamCmdUpdater.NormalizeBranch(_branchBox.Text);

    private async Task BrowseSteamCmdAsync()
    {
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select SteamCMD executable",
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType("SteamCMD executable")
                {
                    Patterns = new[] { "steamcmd.exe" }
                },
                new FilePickerFileType("Executable")
                {
                    Patterns = new[] { "*.exe" }
                }
            }
        });

        if (files.Count > 0)
        {
            _steamCmdBox.Text = files[0].Path.LocalPath;
        }
    }

    private async Task BrowseInstallDirectoryAsync()
    {
        IReadOnlyList<IStorageFolder> folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select Rust server install folder",
            AllowMultiple = false
        });

        if (folders.Count > 0)
        {
            _installBox.Text = ToInstallDirectory(folders[0].Path.LocalPath);
        }
    }

    private async Task StartUpdateAsync()
    {
        if (_runningCts != null)
        {
            return;
        }

        string steamCmd = _steamCmdBox.Text?.Trim() ?? string.Empty;
        string install = _installBox.Text?.Trim() ?? string.Empty;

        if (install.Length == 0)
        {
            _statusText.Text = "Select the server install folder.";
            return;
        }

        try
        {
            install = ToInstallDirectory(install);
        }
        catch (Exception ex)
        {
            _statusText.Text = $"The install folder is invalid: {ex.Message}";
            return;
        }

        if (!Directory.Exists(install))
        {
            bool create = await MessageDialog.ShowAsync(
                this,
                $"The server install folder does not exist:\n{install}\n\nCreate it?",
                "Create install folder",
                confirm: true);

            if (!create)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(install);
            }
            catch (Exception ex)
            {
                _statusText.Text = $"The install folder could not be created: {ex.Message}";
                return;
            }
        }

        _installBox.Text = install;
        _logList.Items.Clear();
        _completed = false;
        _exitCode = 0;
        _managedDirectory = null;
        _useManagedCheck.IsChecked = false;
        _useManagedCheck.IsEnabled = false;
        _runningCts = new CancellationTokenSource();
        _progressBar.IsVisible = true;
        _progressBar.IsIndeterminate = true;
        _progressBar.Value = 0;
        SetRunning(true);
        _statusText.Text = $"Updating Rust server ({SelectedBranch})...";
        StartTransferMetrics(install);

        try
        {
            if (steamCmd.Length == 0 || !File.Exists(steamCmd))
            {
                _statusText.Text = "SteamCMD was not found. Downloading SteamCMD...";
                _progressBar.IsIndeterminate = true;
                steamCmd = await SteamCmdUpdater.EnsureSteamCmdAsync(Log, _runningCts.Token);
                _steamCmdBox.Text = steamCmd;
                UpdatePreview();
            }

            _statusText.Text = $"Updating Rust server ({SelectedBranch})...";
            _progressBar.IsIndeterminate = true;
            _progressBar.Value = 0;
            _exitCode = await SteamCmdUpdater.UpdateAsync(
                steamCmd,
                install,
                SelectedBranch,
                Log,
                _runningCts.Token);

            _completed = true;
            _progressBar.IsIndeterminate = false;
            if (_exitCode == 0)
            {
                _progressBar.Value = 100;
                _statusText.Text = "Update completed successfully.";
                Log("Update completed successfully.");
                ConfigureManagedDirectory(install);
            }
            else
            {
                _statusText.Text = $"SteamCMD exited with code {_exitCode}.";
                Log($"SteamCMD exited with code {_exitCode}.");
            }
        }
        catch (OperationCanceledException)
        {
            _progressBar.IsIndeterminate = false;
            _statusText.Text = "Update canceled.";
            Log("Update canceled.");
        }
        catch (Exception ex)
        {
            _progressBar.IsIndeterminate = false;
            _statusText.Text = $"Update failed: {ex.Message}";
            Log($"ERROR: {ex.Message}");
        }
        finally
        {
            StopTransferMetrics();
            SetRunning(false);
            _runningCts?.Dispose();
            _runningCts = null;
        }
    }

    private void ConfigureManagedDirectory(string install)
    {
        string managed = ServerFolder.Normalize(install);
        bool valid = _canSwitchProject &&
                     Directory.Exists(managed) &&
                     ServerFolder.LooksValid(managed);

        _managedDirectory = valid ? managed : null;
        _useManagedCheck.IsEnabled = valid;
        _useManagedCheck.IsChecked = valid;
        if (!_canSwitchProject)
        {
            _useManagedCheck.Content = "No project is open to switch to the updated managed folder";
        }
        else if (!valid)
        {
            _useManagedCheck.Content = "The updated managed folder was not found";
        }
    }

    private void SetRunning(bool running)
    {
        _startButton.IsEnabled = !running;
        _cancelButton.IsEnabled = running;
        _steamCmdBox.IsEnabled = !running;
        _installBox.IsEnabled = !running;
        _branchBox.IsEnabled = !running;
        _useManagedCheck.IsEnabled = !running && _managedDirectory != null;
        _startButton.Content = running ? "Updating..." : "Start Update";
        if (running)
        {
            _progressBar.IsVisible = true;
            _metricsText.IsVisible = true;
        }
        else if (!_completed)
        {
            _progressBar.IsVisible = false;
            _progressBar.IsIndeterminate = false;
            _metricsText.IsVisible = false;
        }
    }

    private void Log(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Log(message));
            return;
        }

        _logList.Items.Add(string.IsNullOrEmpty(message) ? " " : message);
        while (_logList.ItemCount > 5000)
        {
            _logList.Items.RemoveAt(0);
        }

        UpdateProgressFromLine(message);
        _logList.ScrollIntoView(_logList.ItemCount - 1);
    }

    private void UpdateProgressFromLine(string message)
    {
        Match match = SteamProgressPattern.Match(message);
        if (!match.Success ||
            !double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double percent))
        {
            return;
        }

        _progressBar.IsVisible = true;
        _progressBar.IsIndeterminate = false;
        _progressBar.Value = Math.Clamp(percent, 0, 100);
        _statusText.Text = $"Updating Rust server ({SelectedBranch})... {percent:0.#}%";
    }

    private void StartTransferMetrics(string installDirectory)
    {
        _measuringDirectory = installDirectory;
        _metricsClock.Restart();
        _lastDiskBytes = -1;
        _lastDiskSeconds = 0;
        _diskBytesPerSecond = 0;
        _diskTimer.Start();
        UpdateMetricsText();
    }

    private void StopTransferMetrics()
    {
        _diskTimer.Stop();
        _measuringDirectory = null;
    }

    private async Task SampleDiskUsageAsync()
    {
        if (_diskSampleRunning || _runningCts == null || string.IsNullOrWhiteSpace(_measuringDirectory))
        {
            return;
        }

        _diskSampleRunning = true;
        string directory = _measuringDirectory!;
        CancellationToken token = _runningCts.Token;
        try
        {
            long bytes = await Task.Run(() => GetDirectorySize(directory), token);
            double now = _metricsClock.Elapsed.TotalSeconds;
            if (_lastDiskBytes >= 0 && bytes >= _lastDiskBytes && now > _lastDiskSeconds)
            {
                double instant = (bytes - _lastDiskBytes) / (now - _lastDiskSeconds);
                _diskBytesPerSecond = _diskBytesPerSecond <= 0
                    ? instant
                    : (_diskBytesPerSecond * 0.65) + (instant * 0.35);
            }

            _lastDiskBytes = bytes;
            _lastDiskSeconds = now;
            UpdateMetricsText();
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            _diskSampleRunning = false;
        }
    }

    private static long GetDirectorySize(string directory)
    {
        long bytes = 0;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    bytes += new FileInfo(file).Length;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return bytes;
    }

    private void UpdateMetricsText()
    {
        _metricsText.Text = $"Disk {FormatRate(_diskBytesPerSecond)}";
    }

    private static string FormatRate(double bytesPerSecond)
    {
        if (bytesPerSecond < 0 || double.IsNaN(bytesPerSecond) || double.IsInfinity(bytesPerSecond))
        {
            bytesPerSecond = 0;
        }

        string[] units = { "B/s", "KB/s", "MB/s", "GB/s" };
        double value = bytesPerSecond;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:0.0} {units[unit]}";
    }

    private void CloseWithResult()
    {
        if (_runningCts != null)
        {
            _runningCts.Cancel();
            Close(null);
            return;
        }

        if (!_completed)
        {
            Close(null);
            return;
        }

        bool useManaged = _useManagedCheck.IsChecked == true && _managedDirectory != null;
        Close(new SteamCmdUpdateResult(
            _exitCode == 0,
            _exitCode,
            _steamCmdBox.Text?.Trim() ?? string.Empty,
            _installBox.Text?.Trim() ?? string.Empty,
            SelectedBranch,
            _managedDirectory,
            useManaged));
    }

    private void SaveSettings()
    {
        _settings.SteamCmdPath = _steamCmdBox.Text?.Trim() ?? string.Empty;
        _settings.RustServerInstallDirectory = _installBox.Text?.Trim() ?? string.Empty;
        _settings.SteamBranch = SelectedBranch;
        _settings.Save();
    }

    private static string GuessInstallDirectory(string configuredInstall, string? currentManaged)
    {
        if (!string.IsNullOrWhiteSpace(configuredInstall))
        {
            return configuredInstall;
        }

        if (!string.IsNullOrWhiteSpace(currentManaged))
        {
            return ToInstallDirectory(currentManaged);
        }

        return string.Empty;
    }

    private static string ToInstallDirectory(string path)
    {
        string full = Path.GetFullPath(path.Trim().Trim('"'));
        string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(Path.GetFileName(trimmed), "Managed", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFileName(Path.GetDirectoryName(trimmed)), "RustDedicated_Data", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetDirectoryName(Path.GetDirectoryName(trimmed)) ?? full;
        }

        if (string.Equals(Path.GetFileName(trimmed), "RustDedicated_Data", StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetDirectoryName(trimmed) ?? full;
        }

        return trimmed;
    }
}
