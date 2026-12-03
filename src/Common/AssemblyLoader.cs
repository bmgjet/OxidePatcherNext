using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;
using Oxide.Patcher.Deobfuscation;
using Oxide.Patcher.Fields;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Modifiers;
using Oxide.Patcher.Patching;

namespace Oxide.Patcher.Common;

public sealed class VerificationResult
{
    public int MissingAssemblies { get; set; }
    public int MissingMethods { get; set; }
    public int ChangedMethods { get; set; }
    public int ChangedFields { get; set; }
    public int ChangedModifierMethods { get; set; }
    public int ChangedProperties { get; set; }
    public int ChangedAddedFields { get; set; }

    public bool HasChanges =>
        MissingAssemblies + MissingMethods + ChangedMethods + ChangedFields +
        ChangedModifierMethods + ChangedProperties + ChangedAddedFields > 0;

    public IEnumerable<string> Messages()
    {
        if (MissingAssemblies > 0)
            yield return $"{MissingAssemblies} {(MissingAssemblies == 1 ? "assembly is" : "assemblies are")} missing from the target directory.";

        if (MissingMethods > 0)
            yield return $"{MissingMethods} method(s) referenced by hooks no longer exist.";

        if (ChangedMethods > 0)
            yield return $"{ChangedMethods} method(s) referenced by hooks have changed.";

        if (ChangedFields > 0)
            yield return $"{ChangedFields} field(s) with altered modifiers have changed.";

        if (ChangedModifierMethods > 0)
            yield return $"{ChangedModifierMethods} method(s) with altered modifiers have changed.";

        if (ChangedProperties > 0)
            yield return $"{ChangedProperties} propert(ies) with altered modifiers have changed.";

        if (ChangedAddedFields > 0)
            yield return $"{ChangedAddedFields} injected field(s) are no longer valid.";
    }

    public override string ToString() => string.Join(Environment.NewLine, Messages());
}

public class AssemblyLoader : IDisposable
{
    private readonly Project _project;
    private readonly string _opjPath;
    private readonly bool _skipOriginal;
    private readonly object _gate = new();

    private readonly Dictionary<string, AssemblyDefinition> assemblydict = new(StringComparer.OrdinalIgnoreCase);

    public Dictionary<AssemblyDefinition, string> rassemblydict { get; } = new();

    private readonly PatcherAssemblyResolver _resolver;

    public AssemblyLoader(Project project, string opjPath, bool skipOriginal = false, bool deferLoading = false)
    {
        _project = project;
        _opjPath = opjPath;
        _skipOriginal = skipOriginal;

        if (!Directory.Exists(project.TargetDirectory))
        {
            throw new DirectoryNotFoundException($"Directory not found: {project.TargetDirectory}");
        }

        _resolver = new PatcherAssemblyResolver(project.TargetDirectory);

        if (!deferLoading)
        {
            LoadAssemblies();
        }
    }

    internal void LoadAssemblies()
    {
        foreach (Manifest manifest in _project.Manifests)
        {
            LoadAssembly(manifest.AssemblyName);
        }
    }

    /// <summary>
    /// Verifies the project and flags hooks/modifiers/fields that no longer match the assemblies.
    /// Returns a report that the caller is responsible for presenting.
    /// </summary>
    public VerificationResult VerifyProject()
    {
        VerificationResult result = new();

        lock (_gate)
        {
            foreach (Manifest manifest in _project.Manifests)
            {
                if (GetAssembly(manifest.AssemblyName) == null)
                {
                    result.MissingAssemblies++;
                    foreach (Hook hook in manifest.Hooks)
                    {
                        hook.Flagged = true;
                        hook.FlagReason = "Assembly no longer exists.";
                    }

                    continue;
                }

                foreach (Hook hook in manifest.Hooks)
                {
                    MethodDefinition? method = GetMethod(hook.AssemblyName, hook.TypeName, hook.Signature);
                    if (method == null)
                    {
                        result.MissingMethods++;
                        hook.Flagged = true;
                        hook.FlagReason = "Referenced method no longer exists.";
                        continue;
                    }

                    if (!method.HasBody)
                    {
                        continue;
                    }

                    string hash = new ILWeaver(method.Body).Hash;
                    if (hash != hook.MSILHash)
                    {
                        result.ChangedMethods++;
                        hook.MSILHash = hash;
                        hook.Flagged = true;
                        hook.FlagReason = "Referenced method has changed.";
                    }
                }

                foreach (Modifier modifier in manifest.Modifiers)
                {
                    switch (modifier.Type)
                    {
                        case ModifierType.Field:
                            if (GetField(modifier.AssemblyName, modifier.TypeName, modifier.Name, modifier.Signature) == null)
                            {
                                result.ChangedFields++;
                                modifier.Flagged = true;
                                modifier.FlagReason = "Altered modifier.";
                            }

                            break;

                        case ModifierType.Method:
                            if (GetMethod(modifier.AssemblyName, modifier.TypeName, modifier.Signature) == null)
                            {
                                result.ChangedModifierMethods++;
                                modifier.Flagged = true;
                                modifier.FlagReason = "Altered modifier.";
                            }

                            break;

                        case ModifierType.Property:
                            if (GetProperty(modifier.AssemblyName, modifier.TypeName, modifier.Name, modifier.Signature) == null)
                            {
                                result.ChangedProperties++;
                                modifier.Flagged = true;
                                modifier.FlagReason = "Altered modifier.";
                            }

                            break;
                    }
                }

                foreach (Field field in manifest.Fields)
                {
                    if (field.IsValid(_project, skipOriginal: _skipOriginal))
                    {
                        continue;
                    }

                    result.ChangedAddedFields++;
                    field.Flagged = true;
                    field.FlagReason = "Target field is no longer valid.";
                }
            }
        }

        if (result.HasChanges && !string.IsNullOrEmpty(_opjPath))
        {
            _project.Save(_opjPath);
        }

        return result;
    }

    internal AssemblyDefinition? LoadAssembly(string name)
    {
        lock (_gate)
        {
            if (assemblydict.TryGetValue(name, out AssemblyDefinition? assdef))
            {
                return assdef;
            }

            string file = $"{Path.GetFileNameWithoutExtension(name)}_Original{Path.GetExtension(name)}";
            string filename = Path.Combine(_project.TargetDirectory, file);
            if (!File.Exists(filename))
            {
                string oldfilename = Path.Combine(_project.TargetDirectory, name);
                if (!File.Exists(oldfilename))
                {
                    return null;
                }

                filename = CreateOriginal(oldfilename, filename);
            }

            assdef = AssemblyDefinition.ReadAssembly(
                new MemoryStream(File.ReadAllBytes(filename)),
                new ReaderParameters { AssemblyResolver = _resolver });
            assemblydict.Add(name, assdef);
            rassemblydict.Add(assdef, name);
            return assdef;
        }
    }

    public string CreateOriginal(string oldfile, string newfile)
    {
        if (_skipOriginal)
        {
            return oldfile;
        }

        AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(
            new MemoryStream(File.ReadAllBytes(oldfile)),
            new ReaderParameters { AssemblyResolver = _resolver });

        Deobfuscator? deob = Deobfuscators.Find(assembly);
        if (deob != null && PatcherContext.DeobfuscationPrompt?.Invoke(deob) == true)
        {
            if (deob.Deobfuscate(assembly))
            {
                if (File.Exists(newfile))
                {
                    File.Delete(newfile);
                }

                assembly.Write(newfile);
                return newfile;
            }

            PatcherContext.ReportError("Deobfuscation failed!", "Oxide Patcher");
        }

        // The obfuscated in-memory copy must not leak into the resolver; copy the file instead.
        File.Copy(oldfile, newfile, true);
        return newfile;
    }

    public MethodDefinition? GetMethod(string assemblyname, string typename, MethodSignature signature)
    {
        AssemblyDefinition? assdef = GetAssembly(assemblyname);
        if (assdef == null)
        {
            return null;
        }

        try
        {
            TypeDefinition type = assdef.Modules.SelectMany(m => m.GetTypes()).First(t => t.FullName == typename);
            return type.Methods.FirstOrDefault(m => Utility.GetMethodSignature(m).Equals(signature));
        }
        catch
        {
            return null;
        }
    }

    public MethodDefinition? GetMethod(string assemblyname, string typename, ModifierSignature signature)
    {
        AssemblyDefinition? assdef = GetAssembly(assemblyname);
        if (assdef == null)
        {
            return null;
        }

        try
        {
            TypeDefinition type = assdef.Modules.SelectMany(m => m.GetTypes()).First(t => t.FullName == typename);
            return type.Methods.FirstOrDefault(m => Utility.GetModifierSignature(m).Equals(signature));
        }
        catch
        {
            return null;
        }
    }

    public FieldDefinition? GetField(string assemblyname, string typename, string name, ModifierSignature signature)
    {
        AssemblyDefinition? assdef = GetAssembly(assemblyname);
        if (assdef == null)
        {
            return null;
        }

        try
        {
            TypeDefinition type = assdef.Modules.SelectMany(m => m.GetTypes()).First(t => t.FullName == typename);
            return type.Fields.FirstOrDefault(m => Utility.GetModifierSignature(m).Equals(signature));
        }
        catch
        {
            return null;
        }
    }

    public PropertyDefinition? GetProperty(string assemblyname, string typename, string name, ModifierSignature signature)
    {
        AssemblyDefinition? assdef = GetAssembly(assemblyname);
        if (assdef == null)
        {
            return null;
        }

        try
        {
            TypeDefinition type = assdef.Modules.SelectMany(m => m.GetTypes()).First(t => t.FullName == typename);
            return type.Properties.FirstOrDefault(m => Utility.GetModifierSignature(m).Equals(signature));
        }
        catch
        {
            return null;
        }
    }

    public TypeDefinition? GetType(string assemblyname, string typename)
    {
        AssemblyDefinition? assdef = GetAssembly(assemblyname);
        if (assdef == null)
        {
            return null;
        }

        try
        {
            return assdef.Modules.SelectMany(m => m.GetTypes()).FirstOrDefault(t => t.FullName == typename);
        }
        catch
        {
            return null;
        }
    }

    private AssemblyDefinition? GetAssembly(string assemblyname)
    {
        lock (_gate)
        {
            if (assemblydict.TryGetValue(assemblyname, out AssemblyDefinition? assdef))
            {
                return assdef;
            }
        }

        return LoadAssembly(assemblyname);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (AssemblyDefinition assembly in assemblydict.Values)
            {
                assembly.Dispose();
            }

            assemblydict.Clear();
            rassemblydict.Clear();
        }

        _resolver.Dispose();
    }
}
