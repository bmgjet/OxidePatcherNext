using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Oxide.Patcher.Ui;

namespace Oxide.Patcher;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string? projectArgument = (desktop.Args ?? Array.Empty<string>())
                .FirstOrDefault(arg => arg.EndsWith(".opj", StringComparison.OrdinalIgnoreCase) && File.Exists(arg));

            if (projectArgument != null)
            {
                MainWindow main = new();
                desktop.MainWindow = main;
                main.Show();
                _ = main.OpenProjectAsync(projectArgument);
            }
            else
            {
                StartupWindow startup = new();
                desktop.MainWindow = startup;
                startup.Completed += (_, selection) =>
                {
                    if (selection == null)
                    {
                        desktop.Shutdown();
                        return;
                    }

                    Dispatcher.UIThread.Post(() =>
                    {
                        MainWindow main = new();
                        desktop.MainWindow = main;
                        main.Show();
                        _ = main.OpenProjectAsync(selection.ProjectPath, selection.ServerFolder);
                        startup.Close();
                    });
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
