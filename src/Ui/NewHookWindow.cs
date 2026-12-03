using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Mono.Cecil;
using Oxide.Patcher.Common;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Patching;

namespace Oxide.Patcher.Ui;

internal sealed class NewHookWindow : Window
{
    private readonly PatcherSession _session;
    private readonly ComboBox _assemblyBox = new();
    private readonly TextBox _searchBox = new();
    private readonly Button _searchButton = new() { Content = "Search" };
    private readonly ListBox _results = new();
    private readonly TextBlock _selectionText = new();
    private readonly ComboBox _hookTypeBox = new();
    private readonly TextBox _nameBox = new();
    private readonly TextBox _hookNameBox = new();
    private readonly TextBox _descriptionBox = new();
    private readonly TextBox _categoryBox = new();
    private readonly TextBox _injectionBox = new() { Text = "0" };
    private readonly TextBlock _statusText = new();

    public NewHookWindow(PatcherSession session)
    {
        _session = session;
        Title = "Add Hook";
        Width = 760;
        Height = 650;
        MinWidth = 640;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        Content = BuildContent();
        DarkTitleBar.Apply(this);
        PopulateAssemblies();
        PopulateHookTypes();

        _searchButton.Click += async (_, _) => await SearchAsync();
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter)
            {
                e.Handled = true;
                await SearchAsync();
            }
        };
        _results.SelectionChanged += (_, _) => UpdateSelection();
        Opened += async (_, _) =>
        {
            _searchBox.Focus();
            await SearchAsync();
        };
    }

    public static Task<Hook?> ShowAsync(Window owner, PatcherSession session) =>
        new NewHookWindow(session).ShowDialog<Hook?>(owner);

    private Control BuildContent()
    {
        Grid root = new()
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,180,Auto,Auto,Auto,Auto"),
            Margin = new Thickness(18)
        };

        StackPanel heading = new() { Spacing = 4 };
        heading.Children.Add(new TextBlock
        {
            Text = "Add Hook",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED"))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "Search the loaded assembly methods, choose a target, then configure the hook.",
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

        _selectionText.Margin = new Thickness(0, 0, 0, 10);
        _selectionText.Foreground = new SolidColorBrush(Color.Parse("#CDD0D6"));
        _selectionText.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(_selectionText, 3);
        root.Children.Add(_selectionText);

        Grid fields = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto")
        };

        AddField(fields, 0, 0, "Hook type", _hookTypeBox);
        AddField(fields, 0, 2, "Name", _nameBox);
        AddField(fields, 1, 0, "Oxide hook name", _hookNameBox);
        AddField(fields, 1, 2, "Category", _categoryBox);
        AddField(fields, 2, 0, "Description", _descriptionBox);
        AddField(fields, 2, 2, "Injection index", _injectionBox);
        Grid.SetRow(fields, 4);
        root.Children.Add(fields);

        _statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        _statusText.TextWrapping = TextWrapping.Wrap;
        _statusText.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_statusText, 5);
        root.Children.Add(_statusText);

        StackPanel buttons = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 16, 0, 0)
        };
        Button cancel = new() { Content = "Cancel" };
        cancel.Click += (_, _) => Close(null);
        Button create = new() { Content = "Create Hook", Classes = { "primary" } };
        create.Click += (_, _) => CreateHook();
        buttons.Children.Add(cancel);
        buttons.Children.Add(create);
        Grid.SetRow(buttons, 6);
        root.Children.Add(buttons);

        return root;
    }

    private static void AddField(Grid grid, int row, int column, string label, Control input)
    {
        StackPanel stack = new()
        {
            Spacing = 4,
            Margin = new Thickness(0, 0, 0, 10)
        };
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"))
        });
        input.HorizontalAlignment = HorizontalAlignment.Stretch;
        stack.Children.Add(input);
        Grid.SetRow(stack, row);
        Grid.SetColumn(stack, column);
        grid.Children.Add(stack);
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

    private void PopulateHookTypes()
    {
        foreach (Type type in Hook.HookTypes)
        {
            _hookTypeBox.Items.Add(new HookTypeChoice(type));
        }

        _hookTypeBox.SelectedItem = _hookTypeBox.Items
            .OfType<HookTypeChoice>()
            .FirstOrDefault(choice => choice.Type == Hook.DefaultHookType);
        if (_hookTypeBox.SelectedItem == null)
        {
            _hookTypeBox.SelectedIndex = 0;
        }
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

                string signature = Utility.GetMethodSignature(method).ToString();
                methods.Add(new MethodChoice(manifest, type, method, $"{type.FullName}::{method.Name}   {signature}"));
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
            $"Target: {choice.Type.FullName}\n{choice.Signature}";
        _nameBox.Text = choice.Method.Name;
        _hookNameBox.Text = choice.Method.Name;
        _injectionBox.Text = "0";
    }

    private void CreateHook()
    {
        if (_results.SelectedItem is not ListBoxItem item || item.Tag is not MethodChoice choice)
        {
            _statusText.Text = "Choose a target method first.";
            return;
        }

        string name = _nameBox.Text?.Trim() ?? string.Empty;
        string hookName = _hookNameBox.Text?.Trim() ?? string.Empty;
        if (name.Length == 0 || hookName.Length == 0)
        {
            _statusText.Text = "The hook name and Oxide hook name cannot be empty.";
            return;
        }

        if (!int.TryParse(_injectionBox.Text?.Trim(), out int injectionIndex) || injectionIndex < 0)
        {
            _statusText.Text = "The injection index must be a non-negative integer.";
            return;
        }

        Manifest manifest = choice.Manifest;
        if (manifest.Hooks.Any(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            _statusText.Text = $"A hook named '{name}' already exists in {manifest.AssemblyName}.";
            return;
        }

        Type hookType = (_hookTypeBox.SelectedItem as HookTypeChoice)?.Type ?? Hook.DefaultHookType;
        Hook hook;
        if (hookType == typeof(Simple))
        {
            hook = new Simple
            {
                InjectionIndex = injectionIndex,
                ReturnBehavior = ReturnBehavior.Continue,
                ArgumentBehavior = ArgumentBehavior.None,
                ArgumentString = string.Empty
            };
        }
        else if (hookType == typeof(Modify))
        {
            hook = new Modify { InjectionIndex = injectionIndex };
        }
        else
        {
            hook = new InitOxide { InjectionIndex = injectionIndex };
        }

        hook.Name = name;
        hook.HookName = hookName;
        hook.HookDescription = string.IsNullOrWhiteSpace(_descriptionBox.Text) ? null : _descriptionBox.Text!.Trim();
        hook.AssemblyName = manifest.AssemblyName;
        hook.TypeName = choice.Type.FullName;
        hook.Signature = choice.SignatureObject;
        hook.HookCategory = string.IsNullOrWhiteSpace(_categoryBox.Text) ? null : _categoryBox.Text!.Trim();
        hook.MSILHash = choice.Method.HasBody ? new ILWeaver(choice.Method.Body).Hash : null;

        Close(hook);
    }

    private sealed record AssemblyChoice(Manifest? Manifest)
    {
        public override string ToString() => Manifest?.AssemblyName ?? "All assemblies";
    }

    private sealed record HookTypeChoice(Type Type)
    {
        public override string ToString() =>
            Type.GetCustomAttribute<HookType>()?.Name ?? Type.Name;
    }

    private sealed record MethodChoice(
        Manifest Manifest,
        TypeDefinition Type,
        MethodDefinition Method,
        string Display)
    {
        public MethodSignature SignatureObject { get; } = Utility.GetMethodSignature(Method);
        public string Signature => SignatureObject.ToString();
    }
}
