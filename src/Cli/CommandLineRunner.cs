using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Oxide.Patcher.Common;
using Oxide.Patcher.Docs;
using Oxide.Patcher.Fields;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Modifiers;
using PatchEngine = Oxide.Patcher.Patching.Patcher;

namespace Oxide.Patcher.Cli;

internal static class CommandLineRunner
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    public static int Run(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            AttachConsole(-1);
        }

        string fileName = "Rust.opj";
        bool unflagAll = false;
        bool skipPatch = false;
        bool verify = false;
        string targetOverride = string.Empty;
        string docsOutputFile = string.Empty;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];

            if (arg is "-c" or "--cli" or "--headless")
            {
                continue;
            }

            if (arg.Contains("-unflag", StringComparison.Ordinal))
            {
                unflagAll = true;
                continue;
            }

            if (arg.Contains("-verify", StringComparison.Ordinal))
            {
                verify = true;
                continue;
            }

            if (arg.Contains("-skip", StringComparison.Ordinal))
            {
                skipPatch = true;
                continue;
            }

            if (!arg.StartsWith("-", StringComparison.Ordinal) &&
                arg.EndsWith(".opj", StringComparison.OrdinalIgnoreCase))
            {
                fileName = arg;
                continue;
            }

            if (arg.Contains("-docs", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref i, out docsOutputFile))
                {
                    Console.WriteLine("ERROR: -docs requires a file path.");
                    return 1;
                }

                continue;
            }

            if (arg.Contains("-p", StringComparison.Ordinal))
            {
                if (!TryReadValue(args, ref i, out targetOverride))
                {
                    Console.WriteLine("ERROR: -p requires a folder path.");
                    return 1;
                }

                continue;
            }

            Console.WriteLine($"ERROR: Unknown or invalid option: {arg}");
            return 1;
        }

        if (!string.IsNullOrWhiteSpace(targetOverride) && !Directory.Exists(targetOverride))
        {
            Console.WriteLine($"{targetOverride} does not exist!");
            return 1;
        }

        if (!File.Exists(fileName))
        {
            Console.WriteLine($"{fileName} does not exist!");
            return 1;
        }

        Project? project = Project.Load(fileName, targetOverride);
        if (project == null)
        {
            Console.WriteLine("The project could not be loaded.");
            return 1;
        }

        if (!Directory.Exists(project.TargetDirectory))
        {
            Console.WriteLine($"The project server folder does not exist: {project.TargetDirectory}");
            return 1;
        }

        PatcherContext.CurrentProject = project;

        if (unflagAll)
        {
            UnflagAll(project, fileName);
        }

        try
        {
            using AssemblyLoader assemblyLoader = new(project, fileName, skipPatch);

            if (verify)
            {
                Console.WriteLine("Verifying project...");
                VerificationResult result = assemblyLoader.VerifyProject();
                foreach (string message in result.Messages())
                {
                    Console.WriteLine(message);
                }

                Console.WriteLine(result.HasChanges ? "Project verified with changes." : "Project verified. No changes detected.");
            }

            if (!skipPatch)
            {
                Console.WriteLine("Start patching...");
                PatchEngine patcher = new(project, true);
                patcher.Patch();
                Console.WriteLine("Finished patching.");
            }

            if (!string.IsNullOrWhiteSpace(docsOutputFile))
            {
                Console.WriteLine("Generating docs data file...");
                DocsGenerator.GenerateFile(project, docsOutputFile, Console.WriteLine);
                Console.WriteLine("Docs data file generated.");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ERROR: {ex}");
            return 1;
        }

        return 0;
    }

    private static bool TryReadValue(string[] args, ref int index, out string value)
    {
        value = string.Empty;
        if (index + 1 >= args.Length)
        {
            return false;
        }

        string next = args[index + 1];
        if (next.StartsWith("-", StringComparison.Ordinal) || next.EndsWith(".opj", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        value = next;
        index++;
        return true;
    }

    private static void UnflagAll(Project project, string fileName)
    {
        bool updated = false;

        foreach (Hook hook in project.Manifests.SelectMany(m => m.Hooks))
        {
            if (!hook.Flagged)
            {
                continue;
            }

            hook.Flagged = false;
            hook.FlagReason = null;
            updated = true;
            Console.WriteLine($"Hook '{hook.Name}' has been unflagged.");
        }

        foreach (Modifier modifier in project.Manifests.SelectMany(m => m.Modifiers))
        {
            if (!modifier.Flagged)
            {
                continue;
            }

            modifier.Flagged = false;
            modifier.FlagReason = null;
            updated = true;
            Console.WriteLine($"Modifier '{modifier.Name}' has been unflagged.");
        }

        foreach (Field field in project.Manifests.SelectMany(m => m.Fields))
        {
            if (!field.Flagged)
            {
                continue;
            }

            field.Flagged = false;
            field.FlagReason = null;
            updated = true;
            Console.WriteLine($"Field '{field.TypeName}::{field.Name}' has been unflagged.");
        }

        if (updated)
        {
            project.Save(fileName);
        }
    }
}
