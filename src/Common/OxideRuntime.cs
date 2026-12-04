using System;
using System.Collections.Generic;
using System.IO;

namespace Oxide.Patcher.Common;

/// <summary>
/// Ensures a target server has the runtime assemblies needed by the patched code.
/// Existing files are never overwritten so a newer server-side Oxide install is preserved.
/// </summary>
public static class OxideRuntime
{
    private const string RuntimeResourcePrefix = "Oxide.Patcher.Assets.OxideRuntime.";
    private const string BootstrapResourceName = "Oxide.Patcher.Assets.OxideBootstrap.Oxide.Rust.Bootstrap.dll";

    private static readonly string[] RuntimeFiles =
    {
        "JetBrains.Annotations.dll",
        "Oxide.Common.dll",
        "Oxide.Core.dll",
        "Oxide.CSharp.dll",
        "Oxide.Ferrite.dll",
        "Oxide.MySql.dll",
        "Oxide.Publicize.dll",
        "Oxide.References.dll",
        "Oxide.Rust.dll",
        "Oxide.SQLite.dll",
        "System.Data.SQLite.dll"
    };

    public static IReadOnlyList<string> EnsureInstalled(string targetDirectory, Action<string>? log = null)
    {
        List<string> installed = new();
        if (string.IsNullOrWhiteSpace(targetDirectory) || !Directory.Exists(targetDirectory))
        {
            return installed;
        }

        bool ferrite = TryGetFerriteGameRoot(targetDirectory, out string gameRoot);
        string runtimeDirectory = ferrite
            ? Path.Combine(gameRoot, "oxide", ".oxide")
            : targetDirectory;

        foreach (string fileName in RuntimeFiles)
        {
            InstallResource(
                $"{RuntimeResourcePrefix}{fileName}",
                Path.Combine(runtimeDirectory, fileName),
                installed,
                log);
        }

        if (ferrite)
        {
            InstallResource(
                BootstrapResourceName,
                Path.Combine(targetDirectory, "Oxide.Rust.Bootstrap.dll"),
                installed,
                log);
        }

        return installed;
    }

    private static bool TryGetFerriteGameRoot(string targetDirectory, out string gameRoot)
    {
        string fullTarget = Path.GetFullPath(targetDirectory);
        string? parent = Directory.GetParent(fullTarget)?.FullName;
        if (parent != null &&
            (File.Exists(Path.Combine(parent, "RustDedicated.exe")) ||
             Directory.Exists(Path.Combine(parent, "cfg"))))
        {
            gameRoot = parent;
            return true;
        }

        gameRoot = string.Empty;
        return false;
    }

    private static void InstallResource(string resourceName, string targetFile, List<string> installed, Action<string>? log)
    {
        if (File.Exists(targetFile))
        {
            return;
        }

        using Stream? input = typeof(OxideRuntime).Assembly.GetManifestResourceStream(resourceName);
        if (input == null)
        {
            log?.Invoke($"WARNING: Embedded {Path.GetFileName(targetFile)} is missing from the patcher.");
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
        using (FileStream output = new(targetFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            input.CopyTo(output);
        }

        installed.Add(Path.GetFileName(targetFile));
        log?.Invoke($"Installed missing Oxide runtime file: {Path.GetFileName(targetFile)}");
    }
}
