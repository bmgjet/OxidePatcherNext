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

namespace Oxide.Patcher.Ui;

internal enum TypeBrowserAction
{
    AddModifier,
    AddField
}

internal sealed record TypeBrowserResult(
    TypeBrowserAction Action,
    Manifest Manifest,
    TypeDefinition Type,
    object? Member);

internal sealed class TypeBrowserWindow : Window
{
    private readonly PatcherSession _session;
    private readonly ComboBox _assemblyBox = new();
    private readonly TextBox _searchBox = new();
    private readonly Button _searchButton = new() { Content = "Search" };
    private readonly ListBox _typeList = new();
    private readonly ListBox _memberList = new();
    private readonly TextBlock _statusText = new();

    public TypeBrowserWindow(PatcherSession session)
    {
        _session = session;
        Title = "Browse Assemblies";
        Width = 1040;
        Height = 700;
        MinWidth = 780;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        Content = BuildContent();
        DarkTitleBar.Apply(this);
        PopulateAssemblies();
        _searchButton.Click += async (_, _) => await SearchAsync();
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SearchAsync();
            }
        };
        _typeList.SelectionChanged += (_, _) => PopulateMembers();
        Opened += async (_, _) =>
        {
            _searchBox.Focus();
            await SearchAsync();
        };
    }

    public static Task<TypeBrowserResult?> ShowAsync(Window owner, PatcherSession session) =>
        new TypeBrowserWindow(session).ShowDialog<TypeBrowserResult?>(owner);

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
            Text = "Browse Assemblies",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED"))
        });
        heading.Children.Add(new TextBlock
        {
            Text = "Search loaded types, inspect members, then add a modifier or injected field.",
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
        _searchBox.Watermark = "Type name";
        _searchBox.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(_searchBox, 1);
        searchBar.Children.Add(_searchBox);
        _searchButton.Classes.Add("primary");
        Grid.SetColumn(_searchButton, 2);
        searchBar.Children.Add(_searchButton);
        Grid.SetRow(searchBar, 1);
        root.Children.Add(searchBar);

        Grid lists = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,12,*")
        };

        Grid typePanel = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        typePanel.Children.Add(new TextBlock
        {
            Text = "Types",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            Margin = new Thickness(0, 0, 0, 4)
        });
        _typeList.BorderBrush = new SolidColorBrush(Color.Parse("#3C3F45"));
        _typeList.BorderThickness = new Thickness(1);
        Grid.SetRow(_typeList, 1);
        typePanel.Children.Add(_typeList);
        lists.Children.Add(typePanel);

        Grid memberPanel = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*")
        };
        memberPanel.Children.Add(new TextBlock
        {
            Text = "Members",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            Margin = new Thickness(0, 0, 0, 4)
        });
        _memberList.BorderBrush = new SolidColorBrush(Color.Parse("#3C3F45"));
        _memberList.BorderThickness = new Thickness(1);
        Grid.SetRow(_memberList, 1);
        memberPanel.Children.Add(_memberList);
        Grid.SetColumn(memberPanel, 2);
        lists.Children.Add(memberPanel);

        Grid.SetRow(lists, 2);
        root.Children.Add(lists);

        _statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        _statusText.TextWrapping = TextWrapping.Wrap;
        _statusText.Margin = new Thickness(0, 10, 0, 12);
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
        Button addField = new() { Content = "Add Injected Field" };
        addField.Click += (_, _) => AddField();
        Button addModifier = new() { Content = "Add Modifier", Classes = { "primary" } };
        addModifier.Click += (_, _) => AddModifier();
        buttons.Children.Add(close);
        buttons.Children.Add(addField);
        buttons.Children.Add(addModifier);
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

    private async Task SearchAsync()
    {
        string query = _searchBox.Text?.Trim() ?? string.Empty;
        AssemblyChoice assembly = _assemblyBox.SelectedItem as AssemblyChoice ?? new AssemblyChoice(null);
        _searchButton.IsEnabled = false;
        _statusText.Text = "Searching loaded assemblies...";

        try
        {
            List<TypeChoice> types = await Task.Run(() => FindTypes(query, assembly.Manifest));
            _typeList.Items.Clear();
            foreach (TypeChoice type in types)
            {
                _typeList.Items.Add(new ListBoxItem
                {
                    Content = type.Type.FullName,
                    Tag = type
                });
            }

            _statusText.Text = types.Count == 0
                ? "No matching types were found."
                : $"{types.Count} matching type(s).";

            if (_typeList.ItemCount > 0)
            {
                _typeList.SelectedIndex = 0;
            }
            else
            {
                _memberList.Items.Clear();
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

    private List<TypeChoice> FindTypes(string query, Manifest? manifestFilter)
    {
        List<TypeChoice> types = new();
        if (_session.Loader == null || _session.Project == null)
        {
            return types;
        }

        foreach ((Manifest manifest, TypeDefinition type) in _session.EnumerateTypes())
        {
            if (manifestFilter != null &&
                !string.Equals(manifest.AssemblyName, manifestFilter.AssemblyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (query.Length > 0 && !type.FullName.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            types.Add(new TypeChoice(manifest, type));
            if (types.Count >= 500)
            {
                return types;
            }
        }

        return types;
    }

    private void PopulateMembers()
    {
        _memberList.Items.Clear();
        if (_typeList.SelectedItem is not ListBoxItem item || item.Tag is not TypeChoice choice)
        {
            return;
        }

        _memberList.Items.Add(new ListBoxItem
        {
            Content = $"Type       {choice.Type.FullName}",
            Tag = new MemberChoice(choice, choice.Type, "Type")
        });

        foreach (FieldDefinition field in choice.Type.Fields.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            _memberList.Items.Add(new ListBoxItem
            {
                Content = $"Field      {field.FieldType.Name} {field.Name}",
                Tag = new MemberChoice(choice, field, "Field")
            });
        }

        foreach (PropertyDefinition property in choice.Type.Properties.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            _memberList.Items.Add(new ListBoxItem
            {
                Content = $"Property   {property.PropertyType.Name} {property.Name}",
                Tag = new MemberChoice(choice, property, "Property")
            });
        }

        foreach (MethodDefinition method in choice.Type.Methods.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            _memberList.Items.Add(new ListBoxItem
            {
                Content = $"Method     {Utility.GetMethodSignature(method)}",
                Tag = new MemberChoice(choice, method, "Method")
            });
        }

        if (_memberList.ItemCount > 0)
        {
            _memberList.SelectedIndex = 0;
        }

        _statusText.Text = $"{choice.Type.FullName}: {choice.Type.Fields.Count} field(s), {choice.Type.Properties.Count} property(ies), {choice.Type.Methods.Count} method(s).";
    }

    private void AddModifier()
    {
        if (_typeList.SelectedItem is not ListBoxItem item || item.Tag is not TypeChoice typeChoice)
        {
            _statusText.Text = "Select a type first.";
            return;
        }

        object member = typeChoice.Type;
        if (_memberList.SelectedItem is ListBoxItem memberItem &&
            memberItem.Tag is MemberChoice memberChoice)
        {
            member = memberChoice.Member;
        }

        Close(new TypeBrowserResult(TypeBrowserAction.AddModifier, typeChoice.Manifest, typeChoice.Type, member));
    }

    private void AddField()
    {
        if (_typeList.SelectedItem is not ListBoxItem item || item.Tag is not TypeChoice typeChoice)
        {
            _statusText.Text = "Select a type first.";
            return;
        }

        Close(new TypeBrowserResult(TypeBrowserAction.AddField, typeChoice.Manifest, typeChoice.Type, null));
    }

    private sealed record AssemblyChoice(Manifest? Manifest)
    {
        public override string ToString() => Manifest?.AssemblyName ?? "All assemblies";
    }

    private sealed record TypeChoice(Manifest Manifest, TypeDefinition Type);

    private sealed record MemberChoice(TypeChoice Type, object Member, string Kind);
}
