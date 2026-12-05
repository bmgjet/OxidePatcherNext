using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Newtonsoft.Json.Linq;

namespace Oxide.Patcher.Ui;

internal sealed class GithubOpjWindow : Window
{
    private const string BranchesUrl = "https://api.github.com/repos/OxideMod/Oxide.Rust/branches?per_page=100";
    private const string RawOpjFormat =
        "https://raw.githubusercontent.com/OxideMod/Oxide.Rust/refs/heads/{0}/resources/Rust.opj";
    private readonly TextBox _branchBox = new() { Text = "ferrite" };
    private readonly ListBox _branchesList = new();
    private readonly TextBlock _statusText = new();
    private readonly Button _loadButton = new() { Content = "Load branches" };
    private readonly Button _openButton = new() { Content = "Download and Open", Classes = { "primary" } };
    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(30) };

    public GithubOpjWindow()
    {
        Title = "Open GitHub OPJ";
        Width = 620;
        Height = 560;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _client.DefaultRequestHeaders.UserAgent.ParseAdd("OxidePatcherNext/1.0");

        Content = BuildContent();
        DarkTitleBar.Apply(this);
        _loadButton.Click += async (_, _) => await LoadBranchesAsync();
        _openButton.Click += async (_, _) => await DownloadAndOpenAsync();
        _branchesList.SelectionChanged += (_, _) =>
        {
            if (_branchesList.SelectedItem is string branch)
            {
                _branchBox.Text = branch;
            }
        };
        Closing += (_, _) => _client.Dispose();
        Opened += async (_, _) =>
        {
            _branchBox.Focus();
            await LoadBranchesAsync();
        };
    }

    public static Task<string?> ShowAsync(Window owner) =>
        new GithubOpjWindow().ShowDialog<string?>(owner);

    private Control BuildContent()
    {
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto"),
            Margin = new Thickness(18)
        };

        StackPanel heading = new() { Spacing = 4 };
        heading.Children.Add(new TextBlock
        {
            Text = "Open GitHub OPJ",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED"))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "Download and open Oxide.Rust/resources/Rust.opj from any repository branch.",
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"))
        });
        root.Children.Add(heading);

        Grid branchRow = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(0, 16, 0, 10)
        };
        _branchBox.Watermark = "Branch name, for example ferrite";
        _branchBox.Margin = new Thickness(0, 0, 8, 0);
        branchRow.Children.Add(_branchBox);
        Grid.SetColumn(_loadButton, 1);
        branchRow.Children.Add(_loadButton);
        Grid.SetRow(branchRow, 1);
        root.Children.Add(branchRow);

        TextBlock branchesLabel = new()
        {
            Text = "Branches",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            Margin = new Thickness(0, 0, 0, 4)
        };
        Grid.SetRow(branchesLabel, 2);
        root.Children.Add(branchesLabel);

        _branchesList.BorderBrush = new SolidColorBrush(Color.Parse("#3C3F45"));
        _branchesList.BorderThickness = new Thickness(1);
        _branchesList.Margin = new Thickness(0, 0, 0, 8);
        Grid.SetRow(_branchesList, 3);
        root.Children.Add(_branchesList);

        _statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        _statusText.TextWrapping = TextWrapping.Wrap;
        _statusText.Margin = new Thickness(0, 0, 0, 10);
        Grid.SetRow(_statusText, 4);
        root.Children.Add(_statusText);

        StackPanel buttons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        Button cancel = new() { Content = "Cancel" };
        cancel.Click += (_, _) => Close(null);
        buttons.Children.Add(cancel);
        buttons.Children.Add(_openButton);
        Grid.SetRow(buttons, 5);
        root.Children.Add(buttons);

        return root;
    }

    private async Task LoadBranchesAsync()
    {
        _loadButton.IsEnabled = false;
        _statusText.Text = "Loading branches...";
        try
        {
            using HttpResponseMessage response = await _client.GetAsync(BranchesUrl);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync();
            List<string> branches = JArray.Parse(json)
                .Select(item => item["name"]?.ToString())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .ToList();

            _branchesList.Items.Clear();
            foreach (string branch in branches)
            {
                _branchesList.Items.Add(branch);
            }

            if (branches.Count == 0)
            {
                _statusText.Text = "No branches were returned by GitHub.";
                return;
            }

            _statusText.Text = $"Loaded {branches.Count} branch(es).";
            string preferred = branches.FirstOrDefault(name =>
                string.Equals(name, _branchBox.Text?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? branches[0];
            _branchBox.Text = preferred;
            _branchesList.SelectedItem = preferred;
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Could not load branches: {ex.Message}\nType a branch name and choose Download and Open.";
        }
        finally
        {
            _loadButton.IsEnabled = true;
        }
    }

    private async Task DownloadAndOpenAsync()
    {
        string branch = _branchBox.Text?.Trim() ?? string.Empty;
        if (branch.Length == 0)
        {
            _statusText.Text = "Enter a branch name.";
            return;
        }

        _openButton.IsEnabled = false;
        _loadButton.IsEnabled = false;
        _statusText.Text = $"Downloading Rust.opj from {branch}...";
        try
        {
            string encodedBranch = Uri.EscapeDataString(branch).Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);
            string url = string.Format(RawOpjFormat, encodedBranch);
            string json = await _client.GetStringAsync(url);

            JToken parsed = JToken.Parse(json);
            if (parsed.Type != JTokenType.Object)
            {
                throw new InvalidDataException("The downloaded file is not a JSON project object.");
            }

            string safeBranch = string.Join(
                "_",
                branch.Replace('/', '_').Replace('\\', '_')
                    .Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            string directory = Path.Combine(Path.GetTempPath(), "Oxide.Patcher", "github", safeBranch);
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "Rust.opj");
            await File.WriteAllTextAsync(path, json);

            _statusText.Text = $"Downloaded {branch} to {path}.";
            Close(path);
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Download failed: {ex.Message}";
        }
        finally
        {
            _openButton.IsEnabled = true;
            _loadButton.IsEnabled = true;
        }
    }
}
