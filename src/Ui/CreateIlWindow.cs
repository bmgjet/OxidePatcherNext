using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using Mono.Cecil;
using Newtonsoft.Json;
using Oxide.Patcher.Common;
using Oxide.Patcher.Hooks;
using TextMateSharp.Grammars;
using TextMateInstallation = AvaloniaEdit.TextMate.TextMate.Installation;

namespace Oxide.Patcher.Ui;

internal sealed class CreateIlWindow : Window
{
    private static readonly RegistryOptions TextMateRegistry = new(ThemeName.DarkPlus);
    private readonly MethodDefinition _target;
    private readonly string _targetDirectory;
    private readonly string? _decompiledSource;
    private readonly TextEditor _codeEditor;
    private readonly TextEditor _ilEditor;
    private readonly TabControl _tabs = new();
    private readonly TextBlock _statusText = new();
    private readonly Button _loadBodyButton = new() { Content = "Load Original Body" };
    private readonly Button _compileButton = new() { Content = "Compile", Classes = { "primary" } };
    private readonly Button _copyButton = new() { Content = "Copy JSON" };
    private readonly Button _useButton = new() { Content = "Use Instructions", IsEnabled = false };
    private readonly List<TextMateInstallation> _textMateInstallations = new();
    private IReadOnlyList<Modify.InstructionData>? _instructions;

    public CreateIlWindow(MethodDefinition target, string? decompiledSource, string targetDirectory)
    {
        _target = target;
        _targetDirectory = targetDirectory;
        _decompiledSource = decompiledSource;
        Title = "Create IL from C#";
        Width = 1000;
        Height = 760;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        _codeEditor = CreateEditor(readOnly: false, csharp: true);
        _codeEditor.Text = CSharpIlCompiler.BuildTemplate(target, decompiledSource);
        _ilEditor = CreateEditor(readOnly: true, csharp: false);
        _ilEditor.Text = "Compile the C# to view generated IL.";

        Content = BuildContent();
        DarkTitleBar.Apply(this);
        _loadBodyButton.IsEnabled = !string.IsNullOrWhiteSpace(_decompiledSource);
        _loadBodyButton.Click += (_, _) => LoadOriginalBody();
        _compileButton.Click += async (_, _) => await CompileAsync();
        _copyButton.Click += async (_, _) => await CopyJsonAsync();
        _useButton.Click += (_, _) => Close(_instructions);
    }

    private void LoadOriginalBody()
    {
        _codeEditor.Text = CSharpIlCompiler.BuildTemplate(_target, _decompiledSource, includeDecompiledBody: true);
        _tabs.SelectedIndex = 0;
        _instructions = null;
        _useButton.IsEnabled = false;
        _copyButton.IsEnabled = false;
        _statusText.Text = "Loaded the decompiled body. Private members are resolved automatically; adapt unsupported constructs such as try/catch before compiling.";
        _statusText.Foreground = new SolidColorBrush(Color.Parse("#E0A956"));
    }

    public static Task<IReadOnlyList<Modify.InstructionData>?> ShowAsync(
        Window owner,
        MethodDefinition target,
        string? decompiledSource,
        string targetDirectory) =>
        new CreateIlWindow(target, decompiledSource, targetDirectory).ShowDialog<IReadOnlyList<Modify.InstructionData>?>(owner);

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
            Text = "Create IL from C#",
            FontSize = 20,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#E7E9ED"))
        });
        heading.Children.Add(new TextBlock
        {
            Text = $"{_target.DeclaringType.FullName}::{_target.Name}",
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        root.Children.Add(heading);

        TextBlock help = new()
        {
            Text =
                "Edit the C# method body against the selected project assemblies. The generated instructions use the same JSON format as the Instructions field. Private members are resolved through an accessible compile-time copy; try/catch and non-list foreach loops may still need adapting.",
            Foreground = new SolidColorBrush(Color.Parse("#9CA0A8")),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 10)
        };
        Grid.SetRow(help, 1);
        root.Children.Add(help);

        TabItem codeTab = new() { Header = "C#", Content = _codeEditor };
        TabItem ilTab = new() { Header = "Generated IL", Content = _ilEditor };
        _tabs.Items.Add(codeTab);
        _tabs.Items.Add(ilTab);
        Grid.SetRow(_tabs, 2);
        root.Children.Add(_tabs);

        _statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        _statusText.TextWrapping = TextWrapping.Wrap;
        _statusText.Margin = new Thickness(0, 10, 0, 10);
        _statusText.MaxHeight = 120;
        Grid.SetRow(_statusText, 3);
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
        buttons.Children.Add(_loadBodyButton);
        buttons.Children.Add(_copyButton);
        buttons.Children.Add(_useButton);
        buttons.Children.Add(_compileButton);
        Grid.SetRow(buttons, 4);
        root.Children.Add(buttons);

        return root;
    }

    private TextEditor CreateEditor(bool readOnly, bool csharp)
    {
        TextEditor editor = new()
        {
            Text = string.Empty,
            IsReadOnly = readOnly,
            ShowLineNumbers = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace"),
            FontSize = 12,
            Background = new SolidColorBrush(Color.Parse("#1E1F22")),
            Foreground = new SolidColorBrush(Color.Parse("#CDD0D6")),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        if (csharp)
        {
            try
            {
                TextMateInstallation installation = editor.InstallTextMate(TextMateRegistry);
                installation.SetGrammar(TextMateRegistry.GetScopeByLanguageId("csharp"));
                _textMateInstallations.Add(installation);
            }
            catch
            {
            }
        }

        return editor;
    }

    private async Task CompileAsync()
    {
        _compileButton.IsEnabled = false;
        _copyButton.IsEnabled = false;
        _useButton.IsEnabled = false;
        _statusText.Text = "Compiling C#...";
        _statusText.Foreground = new SolidColorBrush(Color.Parse("#9CA0A8"));
        try
        {
            string code = _codeEditor.Text ?? string.Empty;
            CSharpIlResult result = await Task.Run(() => CSharpIlCompiler.Compile(
                code,
                _targetDirectory,
                _target.Module.Assembly.Name.Name));

            if (result.Errors.Count > 0)
            {
                _instructions = null;
                _ilEditor.Text = string.Join(Environment.NewLine, result.Errors);
                _tabs.SelectedIndex = 1;
                _statusText.Text = "Compilation failed. See Generated IL for diagnostics.";
                _statusText.Foreground = new SolidColorBrush(Color.Parse("#F75464"));
                return;
            }

            _instructions = result.Instructions;
            _ilEditor.Text = result.IlText;
            _tabs.SelectedIndex = 1;
            _useButton.IsEnabled = true;
            _copyButton.IsEnabled = true;
            string warningText = result.Warnings.Count == 0
                ? string.Empty
                : " " + string.Join(" ", result.Warnings);
            _statusText.Text = $"Compiled {result.Instructions.Count} instruction(s).{warningText}";
            _statusText.Foreground = result.Warnings.Count == 0
                ? new SolidColorBrush(Color.Parse("#55B86A"))
                : new SolidColorBrush(Color.Parse("#E0A956"));
        }
        catch (Exception ex)
        {
            _instructions = null;
            _statusText.Text = $"Compilation failed: {ex.Message}";
            _statusText.Foreground = new SolidColorBrush(Color.Parse("#F75464"));
        }
        finally
        {
            _compileButton.IsEnabled = true;
        }
    }

    private async Task CopyJsonAsync()
    {
        if (_instructions == null)
        {
            return;
        }

        string json = JsonConvert.SerializeObject(_instructions, Formatting.Indented);
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null)
        {
            await clipboard.SetTextAsync(json);
            _statusText.Text = "Copied instruction JSON to the clipboard.";
            _statusText.Foreground = new SolidColorBrush(Color.Parse("#55B86A"));
        }
    }
}
