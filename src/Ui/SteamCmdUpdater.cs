using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Oxide.Patcher.Ui;

internal enum RustServerBranch
{
    Public,
    Staging,
    Aux01
}

internal static class SteamCmdUpdater
{
    private const int RustDedicatedAppId = 258550;
    private const string SteamCmdDownloadUrl = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";

    private static string DefaultInstallDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OxidePatcherNext",
            "steamcmd");

    public static IReadOnlyList<RustServerBranch> Branches { get; } =
        new[] { RustServerBranch.Public, RustServerBranch.Staging, RustServerBranch.Aux01 };

    public static string BranchName(RustServerBranch branch) => branch switch
    {
        RustServerBranch.Staging => "staging",
        RustServerBranch.Aux01 => "aux01",
        _ => "public"
    };

    public static RustServerBranch ParseBranch(string? branch) =>
        string.Equals(branch, "staging", StringComparison.OrdinalIgnoreCase)
            ? RustServerBranch.Staging
            : string.Equals(branch, "aux01", StringComparison.OrdinalIgnoreCase)
                ? RustServerBranch.Aux01
                : RustServerBranch.Public;

    public static string? FindSteamCmd()
    {
        string[] candidates =
        {
            Path.Combine(DefaultInstallDirectory, "steamcmd.exe"),
            Path.Combine(Environment.CurrentDirectory, "steamcmd.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steamcmd.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam", "steamcmd.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Steam", "steamcmd.exe"),
            @"C:\Steam\steamcmd.exe",
            @"C:\steamcmd\steamcmd.exe"
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    public static async Task<string> EnsureSteamCmdAsync(Action<string> log, CancellationToken cancellationToken)
    {
        string? existing = FindSteamCmd();
        if (existing != null)
        {
            return existing;
        }

        return await DownloadSteamCmdAsync(log, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> DownloadSteamCmdAsync(Action<string> log, CancellationToken cancellationToken)
    {
        string installDirectory = DefaultInstallDirectory;
        string zipPath = Path.Combine(installDirectory, "steamcmd.zip.download");

        try
        {
            Directory.CreateDirectory(installDirectory);
            log($"SteamCMD was not found. Downloading it from {SteamCmdDownloadUrl}...");

            using HttpClient client = new()
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("OxidePatcher/1.0");

            using HttpResponseMessage response = await client
                .GetAsync(SteamCmdDownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using (FileStream zipStream = new(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await response.Content.CopyToAsync(zipStream, cancellationToken).ConfigureAwait(false);
            }

            log("Download complete. Extracting SteamCMD...");
            ZipFile.ExtractToDirectory(zipPath, installDirectory, overwriteFiles: true);

            string? steamCmd = Directory
                .EnumerateFiles(installDirectory, "steamcmd.exe", SearchOption.AllDirectories)
                .FirstOrDefault();

            if (steamCmd == null)
            {
                throw new FileNotFoundException("SteamCMD was downloaded, but steamcmd.exe was not found in the archive.", installDirectory);
            }

            log($"SteamCMD installed at {steamCmd}.");
            return steamCmd;
        }
        finally
        {
            try
            {
                if (File.Exists(zipPath))
                {
                    File.Delete(zipPath);
                }
            }
            catch
            {
            }
        }
    }

    public static IReadOnlyList<string> BuildArguments(string installDirectory, RustServerBranch branch)
    {
        List<string> arguments = new()
        {
            "+force_install_dir",
            installDirectory,
            "+login",
            "anonymous",
            "+app_update",
            RustDedicatedAppId.ToString()
        };

        if (branch != RustServerBranch.Public)
        {
            arguments.Add("-beta");
            arguments.Add(BranchName(branch));
        }

        arguments.Add("validate");
        arguments.Add("+quit");
        return arguments;
    }

    public static string BuildDisplayCommand(string steamCmdPath, string installDirectory, RustServerBranch branch)
    {
        IEnumerable<string> arguments = new[] { steamCmdPath }.Concat(BuildArguments(installDirectory, branch));
        return string.Join(" ", arguments.Select(Quote));
    }

    public static async Task<int> UpdateAsync(
        string steamCmdPath,
        string installDirectory,
        RustServerBranch branch,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(steamCmdPath))
        {
            throw new FileNotFoundException("SteamCMD was not found.", steamCmdPath);
        }

        if (!Directory.Exists(installDirectory))
        {
            throw new DirectoryNotFoundException($"The server install directory does not exist: {installDirectory}");
        }

        ProcessStartInfo startInfo = new(steamCmdPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(steamCmdPath) ?? Environment.CurrentDirectory
        };

        foreach (string argument in BuildArguments(installDirectory, branch))
        {
            startInfo.ArgumentList.Add(argument);
        }

        log(BuildDisplayCommand(steamCmdPath, installDirectory, branch));
        log(string.Empty);

        using Process process = new()
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                log(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
            {
                log(e.Data);
            }
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
        });

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    private static string Quote(string value) =>
        value.Contains(' ') || value.Contains('"')
            ? $"\"{value.Replace("\"", "\\\"")}\""
            : value;
}
