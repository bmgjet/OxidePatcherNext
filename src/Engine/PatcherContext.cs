using System;
using System.IO;
using System.Reflection;
using System.Threading;
using Mono.Cecil;
using Oxide.Patcher.Deobfuscation;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Patching;

namespace Oxide.Patcher;

/// <summary>
/// Shared state used by the patching engine. The UI, CLI and MCP server all drive the
/// engine through this context so the engine stays free of any UI framework dependency.
/// </summary>
public static class PatcherContext
{
    private static AssemblyDefinition? _oxideAssembly;
    private static readonly object OxideLock = new();

    /// <summary>The project currently being edited or patched.</summary>
    public static Project? CurrentProject { get; set; }

    /// <summary>Raised for diagnostic messages produced by the engine.</summary>
    public static event Action<string>? LogMessage;

    /// <summary>Raised when the engine needs to surface an error to the user.</summary>
    public static event Action<string, string>? ErrorReported;

    /// <summary>
    /// Called when an assembly appears obfuscated. Return true to attempt deobfuscation.
    /// When null, deobfuscation is skipped.
    /// </summary>
    public static Func<Deobfuscator, bool>? DeobfuscationPrompt { get; set; }

    /// <summary>
    /// The Oxide.Core assembly used to build imports for hook injection. It is embedded in the
    /// executable so patching works even on a fresh server that has not had Oxide installed yet.
    /// </summary>
    public static AssemblyDefinition OxideAssembly
    {
        get
        {
            if (_oxideAssembly != null)
            {
                return _oxideAssembly;
            }

            lock (OxideLock)
            {
                if (_oxideAssembly != null)
                {
                    return _oxideAssembly;
                }

                Assembly assembly = typeof(PatcherContext).Assembly;
                using Stream? stream = assembly.GetManifestResourceStream("Oxide.Patcher.Assets.Oxide.Core.dll")
                    ?? throw new InvalidOperationException("The embedded Oxide.Core.dll resource is missing.");

                using MemoryStream buffer = new();
                stream.CopyTo(buffer);
                buffer.Position = 0;

                string targetDirectory = CurrentProject?.TargetDirectory ?? AppContext.BaseDirectory;
                if (!Directory.Exists(targetDirectory))
                {
                    targetDirectory = AppContext.BaseDirectory;
                }

                _oxideAssembly = AssemblyDefinition.ReadAssembly(buffer, new ReaderParameters
                {
                    AssemblyResolver = new PatcherAssemblyResolver(targetDirectory)
                });
                return _oxideAssembly;
            }
        }
    }

    public static void Log(string message) => LogMessage?.Invoke(message);

    public static void ReportError(string message, string title = "Oxide Patcher")
    {
        ErrorReported?.Invoke(title, message);
        if (ErrorReported == null)
        {
            Console.Error.WriteLine($"[{title}] {message}");
        }
    }

    /// <summary>Best-effort target directory lookup for code paths without a project argument.</summary>
    public static string TargetDirectory =>
        CurrentProject?.TargetDirectory
        ?? throw new InvalidOperationException("No project is loaded.");

    /// <summary>Resets cached engine state when a different project/server is opened.</summary>
    public static void ResetCaches()
    {
        lock (OxideLock)
        {
            _oxideAssembly?.Dispose();
            _oxideAssembly = null;
        }
    }
}
