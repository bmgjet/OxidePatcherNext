using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Mono.Cecil;
using Oxide.Patcher.Common;
using Oxide.Patcher.Hooks;

namespace Oxide.Patcher.Ui;

internal sealed record MethodLookup(
    Manifest Manifest,
    TypeDefinition Type,
    MethodDefinition Method,
    string Signature);

internal sealed class FindMethodWindow : Window
{
    private readonly PatcherSession _session;
    private readonly string? _initialAssemblyName;
    private readonly ComboBox _assemblyBox = new();
    private readonly TextBox _searchBox = new();
    private readonly Button _searchButton = new() { Content = "Search" };
    private readonly ListBox _results = new();
    private readonly TextBlock _selectionText = new();
    private readonly TextBlock _statusText = new();

    public FindMethodWindow(PatcherSession session, string? initialQuery = null, string? initialAssemblyName = null)
    {
        _session = session;
        _initialAssemblyName = initialAssemblyName;
        Title = "Find Method";
        Width = 820;
        Height = 620;
        MinWidth = 640;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        Content = BuildContent();
        DarkTitleBar.Apply(this);
        PopulateAssemblies();
        _searchBox.Text = initialQuery ?? string.Empty;
        _searchButton.Click += async (_, _) => await SearchAsync();
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SearchAsync();
            }
        };
        _results.SelectionChanged += (_, _) => UpdateSelection();
        _results.DoubleTapped += (_, _) => OpenSelected();
        Opened += async (_, _) =>
        {
            _searchBox.Focus();
            await SearchAsync();
        };
    }

    public static Task<MethodLookup?> ShowAsync(
        Window owner,
        PatcherSession session,
        string? query = null,
        string? assemblyName = null) =>
        new FindMethodWindow(session, query, assemblyName).ShowDialog<MethodLookup?>(owner);

    private Control BuildContent()
    {
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto"),
            Margin = new Thickness(18)
        };

        StackPanel heading = new() { Spacing = 4 };
        heading.Children.Add(new TextBlock
        {
            Text = "Find Method",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED"))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "Search loaded project assemblies by method name or declaring type.",
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"))
        });
        root.Children.Add(heading);

        Grid searchBar = new()
        {
            ColumnDefinitions = new ColumnDefinitions("210,*,Auto"),
            Margin = new Thickness(0, 14, 0, 10)
        };
        _assemblyBox.Width = 200;
        _assemblyBox.Margin = new Thickness(0, 0, 10, 0);
        searchBar.Children.Add(_assemblyBox);
        _searchBox.Watermark = "Type or method name";
        _searchBox.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(_searchBox, 1);
        searchBar.Children.Add(_searchBox);
        _searchButton.Classes.Add("primary");
        Grid.SetColumn(_searchButton, 2);
        searchBar.Children.Add(_searchButton);
        Grid.SetRow(searchBar, 1);
        root.Children.Add(searchBar);

        _results.Margin = new Thickness(0, 0, 0, 8);
        _results.BorderBrush = new SolidColorBrush(Color.Parse("#3C3F45"));
        _results.BorderThickness = new Thickness(1);
        Grid.SetRow(_results, 2);
        root.Children.Add(_results);

        _selectionText.Margin = new Thickness(0, 0, 0, 8);
        _selectionText.Foreground = new SolidColorBrush(Color.Parse("#CDD0D6"));
        _selectionText.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(_selectionText, 3);
        root.Children.Add(_selectionText);

        _statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        _statusText.TextWrapping = TextWrapping.Wrap;
        _statusText.Margin = new Thickness(0, 0, 0, 12);
        Grid.SetRow(_statusText, 4);
        root.Children.Add(_statusText);

        StackPanel buttons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        Button cancel = new() { Content = "Close" };
        cancel.Click += (_, _) => Close(null);
        Button open = new() { Content = "Open Method", Classes = { "primary" } };
        open.Click += (_, _) => OpenSelected();
        buttons.Children.Add(cancel);
        buttons.Children.Add(open);
        Grid.SetRow(buttons, 5);
        root.Children.Add(buttons);

        return root;
    }

    private void PopulateAssemblies()
    {
        _assemblyBox.Items.Add(new AssemblyChoice(null));
        int selectedIndex = 0;
        int index = 1;
        foreach (Manifest manifest in _session.Project?.Manifests ?? new List<Manifest>())
        {
            _assemblyBox.Items.Add(new AssemblyChoice(manifest));
            if (_initialAssemblyName != null &&
                string.Equals(manifest.AssemblyName, _initialAssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                selectedIndex = index;
            }

            index++;
        }

        _assemblyBox.SelectedIndex = selectedIndex;
    }

    private async Task SearchAsync()
    {
        string query = _searchBox.Text?.Trim() ?? string.Empty;
        AssemblyChoice assembly = _assemblyBox.SelectedItem as AssemblyChoice ?? new AssemblyChoice(null);
        _searchButton.IsEnabled = false;
        _statusText.Text = "Searching loaded assemblies...";

        try
        {
            List<MethodChoice> methods = await Task.Run(() => FindMethods(query, assembly.Manifest));
            _results.Items.Clear();
            foreach (MethodChoice method in methods)
            {
                _results.Items.Add(new ListBoxItem
                {
                    Content = method.Display,
                    Tag = method
                });
            }

            _statusText.Text = methods.Count == 0
                ? "No matching methods were found."
                : $"{methods.Count} matching method(s).";

            if (_results.ItemCount > 0)
            {
                _results.SelectedIndex = 0;
            }
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Search failed: {ex.Message}";
        }
        finally
        {
            _searchButton.IsEnabled = true;
        }
    }

    private List<MethodChoice> FindMethods(string query, Manifest? manifestFilter)
    {
        List<MethodChoice> methods = new();
        if (_session.Loader == null || _session.Project == null)
        {
            return methods;
        }

        foreach ((Manifest manifest, TypeDefinition type) in _session.EnumerateTypes())
        {
            if (manifestFilter != null &&
                !string.Equals(manifest.AssemblyName, manifestFilter.AssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (MethodDefinition method in type.Methods)
            {
                if (query.Length > 0 &&
                    !method.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !type.FullName.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                MethodSignature signature = Utility.GetMethodSignature(method);
                methods.Add(new MethodChoice(
                    new MethodLookup(manifest, type, method, signature.ToString()),
                    $"{type.FullName}::{method.Name}   {signature}"));
                if (methods.Count >= 400)
                {
                    return methods;
                }
            }
        }

        return methods;
    }

    private void UpdateSelection()
    {
        if (_results.SelectedItem is not ListBoxItem item || item.Tag is not MethodChoice choice)
        {
            _selectionText.Text = string.Empty;
            return;
        }

        _selectionText.Text =
            $"Assembly: {choice.Lookup.Manifest.AssemblyName}\nType: {choice.Lookup.Type.FullName}\n{choice.Lookup.Signature}";
    }

    private void OpenSelected()
    {
        if (_results.SelectedItem is ListBoxItem item && item.Tag is MethodChoice choice)
        {
            Close(choice.Lookup);
        }
    }

    private sealed record AssemblyChoice(Manifest? Manifest)
    {
        public override string ToString() => Manifest?.AssemblyName ?? "All assemblies";
    }

    private sealed record MethodChoice(MethodLookup Lookup, string Display);
}
