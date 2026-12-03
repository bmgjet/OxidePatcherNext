using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace Oxide.Patcher.Ui;

/// <summary>
/// Per-user preferences for the desktop app.
/// </summary>
public sealed class PatcherSettings
{
    public double WindowWidth { get; set; } = 1440;
    public double WindowHeight { get; set; } = 900;
    public double WindowLeft { get; set; } = double.NaN;
    public double WindowTop { get; set; } = double.NaN;
    public bool Maximized { get; set; }
    public string? LastProjectPath { get; set; }
    public string DocsPath { get; set; } = string.Empty;
    public string SteamCmdPath { get; set; } = string.Empty;
    public string RustServerInstallDirectory { get; set; } = string.Empty;
    public string SteamBranch { get; set; } = "public";
    public List<string> RecentProjects { get; set; } = new();
    public List<string> RecentServerFolders { get; set; } = new();
    public bool ShowOnlyFlagged { get; set; }

    private static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OxidePatcherNext");

    private static string SettingsFile => Path.Combine(SettingsDirectory, "settings.json");

    public static PatcherSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
            {
                PatcherSettings? settings = JsonConvert.DeserializeObject<PatcherSettings>(File.ReadAllText(SettingsFile));
                if (settings != null)
                {
                    settings.RecentProjects ??= new List<string>();
                    settings.RecentServerFolders ??= new List<string>();
                    return settings;
                }
            }
        }
        catch
        {
            // Corrupt settings should never prevent the app from starting.
        }

        return new PatcherSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(SettingsFile, JsonConvert.SerializeObject(this, Formatting.Indented));
        }
        catch
        {
            // Settings are best-effort.
        }
    }

    public void AddRecentProject(string path)
    {
        RecentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, path);
        if (RecentProjects.Count > 12)
        {
            RecentProjects.RemoveRange(12, RecentProjects.Count - 12);
        }

        LastProjectPath = path;
    }

    public void AddRecentServerFolder(string path)
    {
        RecentServerFolders.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentServerFolders.Insert(0, path);
        if (RecentServerFolders.Count > 8)
        {
            RecentServerFolders.RemoveRange(8, RecentServerFolders.Count - 8);
        }
    }
}
