using System;
using System.IO;
using System.Linq;

namespace Oxide.Patcher.Ui;

public static class ServerFolder
{
    /// <summary>
    /// Normalizes a user-selected folder to the Unity managed folder used by the patcher.
    /// Accepts the server root, the RustDedicated_Data folder, or the Managed folder itself.
    /// </summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        path = path.Trim().Trim('"');
        try
        {
            path = Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }

        if (!Directory.Exists(path))
        {
            return path;
        }

        string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(Path.GetFileName(trimmed), "Managed", StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(Path.Combine(trimmed, "..")) &&
            string.Equals(Path.GetFileName(Path.GetFullPath(Path.Combine(trimmed, ".."))), "RustDedicated_Data", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        string managed = Path.Combine(trimmed, "RustDedicated_Data", "Managed");
        if (Directory.Exists(managed))
        {
            return managed;
        }

        string managedDirect = Path.Combine(trimmed, "Managed");
        if (Directory.Exists(managedDirect) &&
            string.Equals(Path.GetFileName(trimmed), "RustDedicated_Data", StringComparison.OrdinalIgnoreCase))
        {
            return managedDirect;
        }

        if (string.Equals(Path.GetFileName(trimmed), "RustDedicated_Data", StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine(trimmed, "Managed");
        }

        return trimmed;
    }

    public static bool LooksValid(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            return false;
        }

        try
        {
            return Directory.EnumerateFiles(path, "*.dll").Any();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Tries to locate the managed folder next to a project file or anywhere under a server root.
    /// </summary>
    public static string? DetectNear(string projectFilePath)
    {
        try
        {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(projectFilePath));
            while (!string.IsNullOrEmpty(directory))
            {
                string candidate = Path.Combine(directory, "RustDedicated_Data", "Managed");
                if (LooksValid(candidate))
                {
                    return candidate;
                }

                string direct = Path.Combine(directory, "Managed");
                if (LooksValid(direct))
                {
                    return direct;
                }

                directory = Path.GetDirectoryName(directory);
            }
        }
        catch
        {
            // Not fatal; caller will ask the user.
        }

        return null;
    }
}
