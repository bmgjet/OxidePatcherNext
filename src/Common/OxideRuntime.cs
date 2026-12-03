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
    private static readonly (string ResourceName, string FileName)[] Files =
    {
        ("Oxide.Patcher.Assets.Oxide.Core.dll", "Oxide.Core.dll"),
        ("Oxide.Patcher.Assets.OxideRuntime.Oxide.Common.dll", "Oxide.Common.dll"),
        ("Oxide.Patcher.Assets.OxideRuntime.Oxide.CSharp.dll", "Oxide.CSharp.dll"),
        ("Oxide.Patcher.Assets.OxideRuntime.Oxide.MySql.dll", "Oxide.MySql.dll"),
        ("Oxide.Patcher.Assets.OxideRuntime.Oxide.References.dll", "Oxide.References.dll"),
        ("Oxide.Patcher.Assets.OxideRuntime.Oxide.Rust.dll", "Oxide.Rust.dll"),
        ("Oxide.Patcher.Assets.OxideRuntime.Oxide.SQLite.dll", "Oxide.SQLite.dll"),
        ("Oxide.Patcher.Assets.OxideRuntime.Oxide.Unity.dll", "Oxide.Unity.dll")
    };

    public static IReadOnlyList<string> EnsureInstalled(string targetDirectory, Action<string>? log = null)
    {
        List<string> installed = new();
        if (string.IsNullOrWhiteSpace(targetDirectory) || !Directory.Exists(targetDirectory))
        {
            return installed;
        }

        foreach ((string resourceName, string fileName) in Files)
        {
            string targetFile = Path.Combine(targetDirectory, fileName);
            if (File.Exists(targetFile))
            {
                continue;
            }

            using Stream? input = typeof(OxideRuntime).Assembly.GetManifestResourceStream(resourceName);
            if (input == null)
            {
                log?.Invoke($"WARNING: Embedded {fileName} is missing from the patcher.");
                continue;
            }

            using (FileStream output = new(targetFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
            }

            installed.Add(fileName);
            log?.Invoke($"Installed missing Oxide runtime file: {fileName}");
        }

        return installed;
    }
}
