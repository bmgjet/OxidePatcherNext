using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mono.Cecil;
using Oxide.Patcher.Common;
using Oxide.Patcher.Docs;
using Oxide.Patcher.Patching;

namespace Oxide.Patcher.Ui;

public sealed class PatchResult
{
    public bool Success { get; set; }
    public int FailedHooks { get; set; }
    public string? Error { get; set; }
    public List<string> Log { get; } = new();
}

/// <summary>
/// Owns the open project and its cached assembly view. All project mutations go through here so
/// the tree, editors, CLI and MCP server observe the same state.
/// </summary>
public sealed class PatcherSession : IDisposable
{
    public Project? Project { get; private set; }
    public string? ProjectPath { get; private set; }
    public AssemblyLoader? Loader { get; private set; }
    public VerificationResult? LastVerification { get; private set; }
    public bool IsOpen => Project != null;

    public string EffectiveTargetDirectory => Project?.TargetDirectory ?? string.Empty;

    /// <summary>Loads a project. Throws with a user-facing message on failure.</summary>
    public void Load(string path, string? serverOverride = null)
    {
        Dispose();

        Project? project = Project.Load(path, serverOverride ?? string.Empty);
        if (project == null)
        {
            throw new InvalidOperationException("The project file could not be read.");
        }

        Project = project;
        ProjectPath = path;

        if (!string.IsNullOrWhiteSpace(serverOverride))
        {
            project.TargetDirectory = ServerFolder.Normalize(serverOverride);
            project.Save(path);
        }

        PatcherContext.CurrentProject = project;

        if (string.IsNullOrWhiteSpace(project.TargetDirectory) || !Directory.Exists(project.TargetDirectory))
        {
            Loader = null;
            LastVerification = new VerificationResult();
            return;
        }

        Loader = new AssemblyLoader(project, path, deferLoading: true);
        LastVerification = Loader.VerifyProject();
    }

    /// <summary>Replaces the server folder in the project and persists the change.</summary>
    public VerificationResult ChangeServerFolder(string folder)
    {
        if (Project == null || ProjectPath == null)
        {
            throw new InvalidOperationException("No project is loaded.");
        }

        folder = ServerFolder.Normalize(folder);
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"The folder '{folder}' does not exist.");
        }

        Project.TargetDirectory = folder;
        PatcherContext.ResetCaches();
        PatcherContext.CurrentProject = Project;
        Project.Save(ProjectPath);

        Loader?.Dispose();
        Loader = new AssemblyLoader(Project, ProjectPath, deferLoading: true);
        LastVerification = Loader.VerifyProject();
        return LastVerification;
    }

    public void Save()
    {
        if (Project != null && ProjectPath != null)
        {
            Project.Save(ProjectPath);
        }
    }

    public void SaveAs(string path)
    {
        if (Project == null)
        {
            throw new InvalidOperationException("No project is loaded.");
        }

        string fullPath = Path.GetFullPath(path);
        Project.Save(fullPath);
        ProjectPath = fullPath;
    }

    public void AddManifest(string assemblyName)
    {
        if (Project == null || ProjectPath == null)
        {
            throw new InvalidOperationException("No project is loaded.");
        }

        Project.AddManifest(assemblyName);
        Project.Save(ProjectPath);
        Reload();
    }

    public void Reload()
    {
        if (Project == null || ProjectPath == null)
        {
            return;
        }

        Loader?.Dispose();
        Loader = null;
        PatcherContext.ResetCaches();

        if (string.IsNullOrWhiteSpace(Project.TargetDirectory) || !Directory.Exists(Project.TargetDirectory))
        {
            LastVerification = new VerificationResult();
            return;
        }

        Loader = new AssemblyLoader(Project, ProjectPath, deferLoading: true);
        LastVerification = Loader.VerifyProject();
    }

    public VerificationResult Verify()
    {
        if (Project == null || Loader == null)
        {
            return new VerificationResult();
        }

        LastVerification = Loader.VerifyProject();
        return LastVerification;
    }

    public AssemblyLoader RequireLoader() =>
        Loader ?? throw new InvalidOperationException("No project is loaded.");

    public async Task<PatchResult> PatchAsync(Action<string> log, Action<int, int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Project == null)
        {
            throw new InvalidOperationException("No project is loaded.");
        }

        PatchResult result = new();
        Oxide.Patcher.Patching.Patcher patcher = new(Project, false);
        patcher.OnProgress += (current, total) => progress?.Invoke(current, total);
        patcher.OnLogMessage += message =>
        {
            lock (result.Log)
            {
                result.Log.Add(message);
                if (message.Contains("Failed to apply", StringComparison.Ordinal) ||
                    message.StartsWith("ERROR:", StringComparison.Ordinal))
                {
                    result.FailedHooks++;
                }
            }

            log(message);
        };

        try
        {
            await Task.Run(() => patcher.Patch(), cancellationToken).ConfigureAwait(false);
            result.Success = true;
        }
        catch (OperationCanceledException)
        {
            result.Error = "Patching was cancelled.";
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            result.Log.Add($"ERROR: {ex.Message}");
            log($"ERROR: {ex.Message}");
        }

        // Hook failures are written back as flags so the next run and the UI show them.
        Save();
        return result;
    }

    public async Task GenerateDocsAsync(string outputFile, Action<string> log, Action<int, int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (Project == null)
        {
            throw new InvalidOperationException("No project is loaded.");
        }

        await Task.Run(() => DocsGenerator.GenerateFile(Project, outputFile, log, progress), cancellationToken).ConfigureAwait(false);
    }

    public IEnumerable<(Manifest Manifest, TypeDefinition Type)> EnumerateTypes()
    {
        if (Loader == null || Project == null)
        {
            yield break;
        }

        foreach (Manifest manifest in Project.Manifests)
        {
            AssemblyDefinition? assembly = Loader.LoadAssembly(manifest.AssemblyName);
            if (assembly == null)
            {
                continue;
            }

            foreach (TypeDefinition type in assembly.Modules.SelectMany(m => m.GetTypes()).OrderBy(t => t.FullName, StringComparer.Ordinal))
            {
                yield return (manifest, type);
            }
        }
    }

    public void Dispose()
    {
        Loader?.Dispose();
        Loader = null;
        Project = null;
        ProjectPath = null;
        LastVerification = null;
        PatcherContext.CurrentProject = null;
        PatcherContext.ResetCaches();
    }
}
