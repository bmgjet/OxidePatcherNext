using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Oxide.Patcher.Hooks;

namespace Oxide.Patcher;

/// <summary>
/// An Oxide patcher project (.opj).
/// </summary>
public class Project
{
    public string Name { get; set; } = "Untitled Project";

    /// <summary>The directory containing the managed assemblies to patch.</summary>
    public string TargetDirectory { get; set; } = string.Empty;

    public List<Manifest> Manifests { get; set; } = new();

    public static JsonSerializerSettings JsonSettings => new()
    {
        NullValueHandling = NullValueHandling.Ignore,
        Formatting = Formatting.Indented
    };

    public void Save(string filename)
    {
        string? directory = Path.GetDirectoryName(Path.GetFullPath(filename));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(filename, JsonConvert.SerializeObject(this, JsonSettings));
    }

    public static Project? Load(string filename, string overrideTarget = "")
    {
        if (!File.Exists(filename))
        {
            return new Project();
        }

        string text = File.ReadAllText(filename);
        try
        {
            Project? project = JsonConvert.DeserializeObject<Project>(text, JsonSettings);
            if (project == null)
            {
                return new Project();
            }

            project.Manifests ??= new List<Manifest>();
            if (!string.IsNullOrWhiteSpace(overrideTarget))
            {
                project.TargetDirectory = overrideTarget;
            }

            foreach (Manifest manifest in project.Manifests)
            {
                manifest.Hooks ??= new List<Hook>();
                manifest.Modifiers ??= new List<Modifiers.Modifier>();
                manifest.Fields ??= new List<Fields.Field>();

                foreach (Hook hook in manifest.Hooks)
                {
                    if (string.IsNullOrEmpty(hook.BaseHookName))
                    {
                        continue;
                    }

                    Hook? baseHook = manifest.Hooks.Find(x => x.Name == hook.BaseHookName);
                    if (baseHook == null)
                    {
                        PatcherContext.ReportError(
                            $"Could not find base hook '{hook.BaseHookName}' for hook '{hook.Name}'",
                            "Base hook missing!");
                    }
                    else
                    {
                        hook.BaseHook = baseHook;
                        baseHook.ChildHook = hook;
                    }
                }
            }

            return project;
        }
        catch (JsonException ex)
        {
            PatcherContext.ReportError(
                $"There was a problem loading the project file!\n{ex.Message}\nAre all file paths properly escaped?",
                "JSON Exception");
            return null;
        }
    }

    public void AddManifest(string assemblyname)
    {
        if (GetManifest(assemblyname) != null)
        {
            return;
        }

        Manifests.Add(new Manifest { AssemblyName = assemblyname });
    }

    public void RemoveManifest(string assemblyname)
    {
        Manifest? manifest = GetManifest(assemblyname);
        if (manifest != null)
        {
            Manifests.Remove(manifest);
        }
    }

    public Manifest? GetManifest(string assemblyname) =>
        Manifests.Find(m => string.Equals(m.AssemblyName, assemblyname, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<Hook> AllHooks()
    {
        foreach (Manifest manifest in Manifests)
        {
            foreach (Hook hook in manifest.Hooks)
            {
                yield return hook;
            }
        }
    }

    public IEnumerable<Modifiers.Modifier> AllModifiers()
    {
        foreach (Manifest manifest in Manifests)
        {
            foreach (Modifiers.Modifier modifier in manifest.Modifiers)
            {
                yield return modifier;
            }
        }
    }

    public IEnumerable<Fields.Field> AllFields()
    {
        foreach (Manifest manifest in Manifests)
        {
            foreach (Fields.Field field in manifest.Fields)
            {
                yield return field;
            }
        }
    }
}
