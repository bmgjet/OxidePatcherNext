using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Metadata;
using Mono.Cecil;
using Newtonsoft.Json;
using Oxide.Patcher.Common;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Patching;
using DecompilerAssemblyResolver = ICSharpCode.Decompiler.Metadata.IAssemblyResolver;

namespace Oxide.Patcher.Docs;

public static class DocsGenerator
{
    internal static AssemblyLoader? AssemblyLoader;
    internal static string TargetDirectory = string.Empty;

    public static void GenerateFile(Project project, string outputFile = "docs.json", Action<string>? log = null, Action<int, int>? progress = null)
    {
        AssemblyLoader = new AssemblyLoader(project, string.Empty);
        TargetDirectory = project.TargetDirectory;
        DocsData docsData = new();
        List<DocsHook> hooks = new();

        int totalWork = project.Manifests.Sum(manifest => 1 + manifest.Hooks.Count * 2) + 1;
        int completedWork = 0;

        void Advance(int amount = 1)
        {
            completedWork += amount;
            progress?.Invoke(Math.Min(completedWork, totalWork), totalWork);
        }

        progress?.Invoke(0, totalWork);

        foreach (Manifest manifest in project.Manifests)
        {
            AssemblyDefinition? docsAssembly = AssemblyLoader.LoadAssembly(manifest.AssemblyName);
            if (docsAssembly == null)
            {
                log?.Invoke($"Skipping missing assembly {manifest.AssemblyName}");
                Advance(1 + manifest.Hooks.Count * 2);
                continue;
            }

            Advance();

            Dictionary<Hook, Hook> cloneHooks = manifest.Hooks.Where(h => h.BaseHook != null).ToDictionary(h => h.BaseHook!);
            Dictionary<string, TypeDefinition> typesByName = docsAssembly.Modules
                .SelectMany(m => m.GetTypes())
                .GroupBy(t => t.FullName)
                .ToDictionary(g => g.Key, g => g.First());

            foreach (Hook hook in manifest.Hooks)
            {
                if (!ShouldApplyPatch(hook, cloneHooks))
                {
                    Advance();
                    continue;
                }

                try
                {
                    MethodDefinition methodDef = GetMethod(typesByName, hook.TypeName, hook.Signature)
                        ?? throw new Exception($"Failed to find method definition for hook {hook.Name}");

                    ILWeaver weaver = new(methodDef.Body) { Module = methodDef.Module };
                    hook.PreparePatch(methodDef, weaver);
                    hook.ApplyPatch(methodDef, weaver);
                    weaver.Apply(methodDef.Body);
                }
                catch (Exception e)
                {
                    ReportHookError(hook, e, log);
                }
                finally
                {
                    Advance();
                }
            }

            using MemoryStream stream = new();
            docsAssembly.Write(stream);
            stream.Position = 0;
            using PEFile peFile = new(docsAssembly.Name.Name, stream, PEStreamOptions.PrefetchEntireImage);
            DecompilerAssemblyResolver resolver = Decompiler.GetResolver(project.TargetDirectory, peFile);
            CSharpDecompiler decompiler = new(peFile, resolver, new DecompilerSettings { UsingDeclarations = true });

            foreach (Hook hook in manifest.Hooks)
            {
                if (hook.Flagged)
                {
                    log?.Invoke($"Skipping flagged hook {hook.Name}");
                    Advance();
                    continue;
                }

                if (hook.BaseHook != null && hook.BaseHook.Flagged)
                {
                    Advance();
                    continue;
                }

                try
                {
                    MethodDefinition? methodDef = GetMethod(typesByName, hook.TypeName, hook.Signature);
                    if (methodDef == null)
                    {
                        continue;
                    }

                    hooks.Add(new DocsHook(hook, methodDef, decompiler, project.TargetDirectory));
                }
                catch (NotSupportedException)
                {
                }
                catch (DecompilerException ex)
                {
                    log?.Invoke($"Failed to decompile method for hook {hook.Name}: {ex.Message}{(ex.InnerException != null ? " | " + ex.InnerException.Message : string.Empty)}");
                }
                catch (Exception e)
                {
                    ReportHookError(hook, e, log);
                }
                finally
                {
                    Advance();
                }
            }
        }

        docsData.Hooks = hooks.ToArray();

        string? directory = Path.GetDirectoryName(Path.GetFullPath(outputFile));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(outputFile, JsonConvert.SerializeObject(docsData, new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.Indented
        }));
        Advance();

        log?.Invoke($"Docs data written to {outputFile}");
    }

    private static bool ShouldApplyPatch(Hook hook, Dictionary<Hook, Hook> cloneHooks)
    {
        if (hook.Flagged)
        {
            return false;
        }

        if (hook.BaseHook != null && hook.BaseHook.Flagged)
        {
            return false;
        }

        if (!cloneHooks.TryGetValue(hook, out Hook? cloneHook))
        {
            return true;
        }

        return cloneHook.Flagged;
    }

    private static void ReportHookError(Hook hook, Exception e, Action<string>? log)
    {
        log?.Invoke($"There was an error while generating docs data for '{hook.Name}'. ({e})");
    }

    private static MethodDefinition? GetMethod(Dictionary<string, TypeDefinition> typesByName, string typeName, MethodSignature signature)
    {
        if (!typesByName.TryGetValue(typeName, out TypeDefinition? type))
        {
            return null;
        }

        try
        {
            return type.Methods.Single(m => MethodSignatureMatches(Utility.GetMethodSignature(m), signature));
        }
        catch
        {
            return null;
        }
    }

    // Ignore exposure for docs purposes.
    private static bool MethodSignatureMatches(MethodSignature obj1, MethodSignature othersig)
    {
        if (obj1.Name != othersig.Name)
        {
            return false;
        }

        if (obj1.Parameters.Length != othersig.Parameters.Length)
        {
            return false;
        }

        for (int i = 0; i < obj1.Parameters.Length; i++)
        {
            if (obj1.Parameters[i] != othersig.Parameters[i])
            {
                return false;
            }
        }

        return true;
    }
}
