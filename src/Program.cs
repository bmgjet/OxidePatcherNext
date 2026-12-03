using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using Avalonia;
using Oxide.Patcher.Cli;
using Oxide.Patcher.Mcp;

namespace Oxide.Patcher;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Thread.CurrentThread.CurrentCulture = CultureInfo.InvariantCulture;

        if (args.Any(arg => arg is "--mcp"))
        {
            Environment.ExitCode = McpServer.Run();
            return;
        }

        if (args.Any(arg => arg is "-c" or "--cli" or "--headless"))
        {
            Environment.ExitCode = CommandLineRunner.Run(args);
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
