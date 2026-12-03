using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Oxide.Patcher.Hooks;

namespace Oxide.Patcher.Ui;

internal sealed class HookSearchWindow : Window
{
    private readonly PatcherSession _session;
    private readonly ComboBox _assemblyBox = new();
    private readonly TextBox _searchBox = new();
    private readonly ListBox _results = new();
    private readonly TextBlock _statusText = new();

    public HookSearchWindow(PatcherSession session, string? initialQuery = null)
    {
        _session = session;
        Title = "Search Hooks";
        Width = 820;
        Height = 600;
        MinWidth = 640;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        Content = BuildContent();
        DarkTitleBar.Apply(this);
        PopulateAssemblies();
        _searchBox.Text = initialQuery ?? string.Empty;
        _searchBox.TextChanged += (_, _) => RefreshResults();
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                OpenSelected();
            }
        };
        _assemblyBox.SelectionChanged += (_, _) => RefreshResults();
        _results.DoubleTapped += (_, _) => OpenSelected();
        Opened += (_, _) =>
        {
            _searchBox.Focus();
            RefreshResults();
        };
    }

    public static Task<Hook?> ShowAsync(Window owner, PatcherSession session, string? query = null) =>
        new HookSearchWindow(session, query).ShowDialog<Hook?>(owner);

    private Control BuildContent()
    {
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto"),
            Margin = new Thickness(18)
        };

        StackPanel heading = new() { Spacing = 4 };
        heading.Children.Add(new TextBlock
        {
            Text = "Search Hooks",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED"))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "Find hooks by name, Oxide hook, signature, target type, category, base hook or flag reason.",
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"))
        });
        root.Children.Add(heading);

        Grid searchBar = new()
        {
            ColumnDefinitions = new ColumnDefinitions("210,*"),
            Margin = new Thickness(0, 14, 0, 10)
        };
        _assemblyBox.Width = 200;
        _assemblyBox.Margin = new Thickness(0, 0, 10, 0);
        searchBar.Children.Add(_assemblyBox);
        _searchBox.Watermark = "Search hooks...";
        Grid.SetColumn(_searchBox, 1);
        searchBar.Children.Add(_searchBox);
        Grid.SetRow(searchBar, 1);
        root.Children.Add(searchBar);

        _results.Margin = new Thickness(0, 0, 0, 8);
        _results.BorderBrush = new SolidColorBrush(Color.Parse("#3C3F45"));
        _results.BorderThickness = new Thickness(1);
        Grid.SetRow(_results, 2);
        root.Children.Add(_results);

        _statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        _statusText.TextWrapping = TextWrapping.Wrap;
        _statusText.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetRow(_statusText, 3);
        root.Children.Add(_statusText);

        StackPanel buttons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        Button close = new() { Content = "Close" };
        close.Click += (_, _) => Close(null);
        Button open = new() { Content = "Open Hook", Classes = { "primary" } };
        open.Click += (_, _) => OpenSelected();
        buttons.Children.Add(close);
        buttons.Children.Add(open);
        Grid.SetRow(buttons, 4);
        root.Children.Add(buttons);

        return root;
    }

    private void PopulateAssemblies()
    {
        _assemblyBox.Items.Add(new AssemblyChoice(null));
        foreach (Manifest manifest in _session.Project?.Manifests ?? new List<Manifest>())
        {
            _assemblyBox.Items.Add(new AssemblyChoice(manifest));
        }

        _assemblyBox.SelectedIndex = 0;
    }

    private void RefreshResults()
    {
        _results.Items.Clear();
        if (_session.Project == null)
        {
            _statusText.Text = "No project is open.";
            return;
        }

        string query = _searchBox.Text?.Trim() ?? string.Empty;
        Manifest? assembly = (_assemblyBox.SelectedItem as AssemblyChoice)?.Manifest;
        List<Hook> hooks = _session.Project.AllHooks()
            .Where(h => assembly == null || string.Equals(h.AssemblyName, assembly.AssemblyName, StringComparison.OrdinalIgnoreCase))
            .Where(h => Matches(h, query))
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (Hook hook in hooks.Take(500))
        {
            _results.Items.Add(new ListBoxItem
            {
                Content = BuildRow(hook),
                Tag = hook
            });
        }

        _statusText.Text = hooks.Count == 0
            ? "No matching hooks."
            : hooks.Count > 500
                ? $"500 of {hooks.Count} matching hooks shown."
                : $"{hooks.Count} matching hook(s).";

        if (_results.ItemCount > 0)
        {
            _results.SelectedIndex = 0;
        }
    }

    private static Control BuildRow(Hook hook)
    {
        StackPanel panel = new() { Spacing = 2 };
        panel.Children.Add(new TextBlock
        {
            Text = hook.Name,
            Foreground = new SolidColorBrush(Color.Parse(hook.Flagged ? "#E0A956" : "#D5D8DD")),
            FontWeight = FontWeight.SemiBold
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"{hook.AssemblyName}  {hook.TypeName}  {hook.Signature}",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            TextWrapping = TextWrapping.Wrap
        });
        return panel;
    }

    private static bool Matches(Hook hook, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        return Contains(hook.Name, query) ||
               Contains(hook.HookName, query) ||
               Contains(hook.HookTypeName, query) ||
               Contains(hook.TypeName, query) ||
               Contains(hook.AssemblyName, query) ||
               Contains(hook.HookCategory, query) ||
               Contains(hook.BaseHookName, query) ||
               Contains(hook.FlagReason, query) ||
               Contains(hook.Signature?.ToString(), query);
    }

    private static bool Contains(string? value, string query) =>
        value?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false;

    private void OpenSelected()
    {
        if (_results.SelectedItem is ListBoxItem item && item.Tag is Hook hook)
        {
            Close(hook);
        }
    }

    private sealed record AssemblyChoice(Manifest? Manifest)
    {
        public override string ToString() => Manifest?.AssemblyName ?? "All assemblies";
    }
}
