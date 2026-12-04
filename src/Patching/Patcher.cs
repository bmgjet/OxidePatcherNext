using Mono.Cecil;
using Oxide.Patcher.Fields;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Modifiers;
using Oxide.Patcher.Patching.OxideDefinitions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Oxide.Patcher.Common;
using FieldAttributes = Mono.Cecil.FieldAttributes;
using MethodAttributes = Mono.Cecil.MethodAttributes;
using TypeAttributes = Mono.Cecil.TypeAttributes;

namespace Oxide.Patcher.Patching
{
    /// <summary>
    /// Responsible for performing the actual patch process
    /// </summary>
    public class Patcher
    {
        /// <summary>
        /// Gets the project that this patcher will patch
        /// </summary>
        public Project PatchProject { get; }

        /// <summary>
        /// Is this a Console or Window Patcher?
        /// </summary>
        public bool IsConsole { get; }

        /// <summary>
        /// Called when a log message has been written
        /// </summary>
        public event Action<string> OnLogMessage;

        /// <summary>
        /// Reports completed work units and the total work units for a patch run.
        /// </summary>
        public event Action<int, int> OnProgress;

        /// <summary>
        /// Directory where the patcher resides
        /// </summary>
        public string Directory { get; }

        /// <summary>
        /// Initializes a new instance of the Patcher class
        /// </summary>
        /// <param name="patchproject"></param>
        /// <param name="console"></param>
        public Patcher(Project patchproject, bool console = false)
        {
            PatchProject = patchproject;
            IsConsole = console;
            Directory = AppContext.BaseDirectory;
        }

        /// <summary>
        /// Gets the correct Assembly FilePath
        /// </summary>
        /// <param name="assemblyname"></param>
        /// <param name="original"></param>
        private string GetAssemblyFilename(string assemblyname, bool original)
        {
            if (original)
            {
                return Path.Combine(PatchProject.TargetDirectory, Path.GetFileNameWithoutExtension(assemblyname) + "_Original" + Path.GetExtension(assemblyname));
            }

            return Path.Combine(PatchProject.TargetDirectory, assemblyname);
        }

        /// <summary>
        /// Logs to console / window output and to log file
        /// </summary>
        /// <param name="format"></param>
        /// <param name="args"></param>
        internal void Log(string format, params object[] args)
        {
            string line = string.Format(format, args);
            WriteToLog(line);
            if (IsConsole)
            {
                Console.WriteLine(line);
            }
            else
            {
                OnLogMessage?.Invoke(line);
            }
        }

        /// <summary>
        /// Writes text to log file
        /// </summary>
        /// <param name="line"></param>
        private static readonly object LogLock = new();

        private void WriteToLog(string line)
        {
            try
            {
                lock (LogLock)
                {
                    File.AppendAllText(Path.Combine(Directory, "log.txt"), line + Environment.NewLine);
                }
            }
            catch
            {
                // Logging must never break a patch run.
            }
        }

        private void EnsureOxideRuntime()
        {
            try
            {
                OxideRuntime.EnsureInstalled(PatchProject.TargetDirectory, message => Log("{0}", message));
            }
            catch (Exception ex)
            {
                Log("WARNING: Could not install missing Oxide runtime files: {0}", ex.Message);
            }
        }

        public Dictionary<string, AssemblyDefinition> Patch(bool save = true, bool applyModifiers = true)
        {
            Dictionary<string, AssemblyDefinition> patchedAssemblies = new Dictionary<string, AssemblyDefinition>();

            if (PatchProject == null)
            {
                return patchedAssemblies;
            }

            int totalWork = PatchProject.Manifests.Sum(manifest =>
                manifest.Fields.Count +
                manifest.Hooks.Count +
                (applyModifiers ? manifest.Modifiers.Count : 0) +
                (save ? 1 : 0));
            int completedWork = 0;

            void AdvanceWork(int amount = 1)
            {
                completedWork += amount;
                OnProgress?.Invoke(Math.Min(completedWork, totalWork), totalWork);
            }

            OnProgress?.Invoke(0, totalWork);

            EnsureOxideRuntime();

            ReaderParameters readerParams = new ReaderParameters
            {
                AssemblyResolver = new PatcherAssemblyResolver(PatchProject.TargetDirectory)
            };

            DateTime now = DateTime.Now;
            WriteToLog("----------------------------------------");
            WriteToLog($"{now.ToShortDateString()} {now:hh:mm:ss tt zzz}");
            WriteToLog("----------------------------------------");

            // First pass, perform injections in all assemblies that may be referenced in the second pass
            foreach (Manifest manifest in PatchProject.Manifests)
            {
                // Get the assembly filename
                string filename = GetAssemblyFilename(manifest.AssemblyName, true);
                if (!File.Exists(filename))
                {
                    filename = GetAssemblyFilename(manifest.AssemblyName, false);
                    if (!File.Exists(filename))
                    {
                        WriteToLog($"Failed to locate target assembly {manifest.AssemblyName}");
                        throw new FileNotFoundException($"Failed to locate target assembly {manifest.AssemblyName}", filename);
                    }

                    string originalFilename = GetAssemblyFilename(manifest.AssemblyName, true);
                    File.Copy(filename, originalFilename, true);
                    filename = originalFilename;
                }

                // Load it
                Log("Loading assembly {0}", manifest.AssemblyName);
                AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(filename)), readerParams);

                InjectCustomFields(manifest.Fields, assembly);
                if (manifest.Fields.Count > 0)
                {
                    AdvanceWork(manifest.Fields.Count);
                }

                // Save it
                Log("First pass saving assembly {0}", manifest.AssemblyName);
                patchedAssemblies[manifest.AssemblyName] = assembly;
            }

            // Second pass, can use newly injected functionality
            foreach (Manifest manifest in PatchProject.Manifests)
            {
                // Load assembly
                Log("Loading assembly {0}", manifest.AssemblyName);
                if (!patchedAssemblies.TryGetValue(manifest.AssemblyName, out AssemblyDefinition assembly))
                {
                    continue;
                }

                List<Hook> baseHooks = manifest.Hooks.Where(hook => hook.BaseHook != null).Select(x => x.BaseHook).ToList();
                Dictionary<Hook, Hook> cloneHooks = manifest.Hooks.Where(hook => hook.BaseHook != null).ToDictionary(hook => hook.BaseHook);

                // Loop each hook
                foreach (Hook hook in manifest.Hooks)
                {
                    InjectHook(hook, assembly, baseHooks, cloneHooks);
                    AdvanceWork();
                }

                // Loop each access modifier
                if (applyModifiers)
                {
                    foreach (Modifier modifier in manifest.Modifiers)
                    {
                        ApplyModifier(modifier, assembly);
                        AdvanceWork();
                    }
                }

                CoreLibReferenceNormalizer.Normalize(assembly);

                if (save)
                {
                    Log("Saving assembly {0}", manifest.AssemblyName);
                    assembly.Write(GetAssemblyFilename(manifest.AssemblyName, false));
                    AdvanceWork();
                }
            }

            return patchedAssemblies;
        }

        public AssemblyDefinition PatchSingleAssembly(string assemblyName)
        {
            if (!assemblyName.EndsWith(".dll"))
            {
                assemblyName += ".dll";
            }

            ReaderParameters readerParams = new ReaderParameters
            {
                AssemblyResolver = new PatcherAssemblyResolver(PatchProject.TargetDirectory)
            };

            foreach (Manifest manifest in PatchProject.Manifests)
            {
                if (manifest.AssemblyName != assemblyName)
                {
                    continue;
                }

                // Get the assembly filename
                string filename = GetAssemblyFilename(manifest.AssemblyName, true);
                if (!File.Exists(filename))
                {
                    string current = GetAssemblyFilename(manifest.AssemblyName, false);
                    if (!File.Exists(current))
                    {
                        throw new FileNotFoundException($"Failed to locate target assembly {manifest.AssemblyName}", current);
                    }

                    File.Copy(current, filename, true);
                }

                // Load it
                Log("Loading assembly {0}", manifest.AssemblyName);
                AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(filename)), readerParams);

                InjectCustomFields(manifest.Fields, assembly);
                CoreLibReferenceNormalizer.Normalize(assembly);

                return assembly;
            }

            return null;
        }

        private void InjectHook(Hook hook, AssemblyDefinition assemblyDefinition, List<Hook> baseHooks, Dictionary<Hook, Hook> cloneHooks)
        {
            bool cloneFlagged = cloneHooks.TryGetValue(hook, out Hook cloneHook) && cloneHook.Flagged;

            if (baseHooks.Contains(hook) && !hook.Flagged && !cloneFlagged)
            {
                return;
            }

            // Check if it's flagged
            if (hook.BaseHook != null && hook.BaseHook.Flagged)
            {
                Log("Ignored hook {0} as its base hook {1} is flagged", hook.Name, hook.BaseHook.Name);
                return;
            }

            if (hook.Flagged)
            {
                // Log
                Log("Ignored hook {0} as it is flagged", hook.Name);
                return;
            }

            // Locate the method
            MethodDefinition method = GetMethodDefinition(assemblyDefinition, hook.TypeName, hook.Signature);

            // Let the hook do it's work
            ILWeaver weaver = new ILWeaver(method.Body, method.Module);

            try
            {
                // Apply
                if (hook.PreparePatch(method, weaver, this) && hook.ApplyPatch(method, weaver, this))
                {
                    weaver.Apply(method.Body);

                    Hook baseHook = hook;
                    if (baseHook.BaseHook != null)
                    {
                        List<string> patchedHooks = new List<string> { hook.Name };
                        while (baseHook.BaseHook != null)
                        {
                            baseHook = baseHook.BaseHook;
                            patchedHooks.Add(baseHook.Name);
                        }

                        patchedHooks.Reverse();
                        Log("Applied hooks {0} to {1}::{2}", string.Join(", ", patchedHooks), baseHook.TypeName, baseHook.Signature.Name);
                    }
                    else
                    {
                        Log("Applied hook {0} to {1}::{2}", hook.Name, hook.TypeName, hook.Signature.Name);
                    }
                }
                else
                {
                    Log("Failed to apply hook {0}, invalid injection index specified!", hook.Name);
                    hook.Flagged = true;
                    hook.FlagReason = "Invalid injection index.";
                }
            }
            catch (Exception ex)
            {
                Log("Failed to apply hook {0}", hook.Name);
                Log(ex.ToString());
            }
        }

        private void InjectCustomFields(IEnumerable<Field> fields, AssemblyDefinition assemblyDefinition)
        {
            // Loop each additional field
            foreach (Field field in fields)
            {
                if (field.Flagged)
                {
                    Log($"Ignored adding field {field.TypeName}::{field.Name} as it is flagged");
                    continue;
                }

                if (string.IsNullOrEmpty(field.FieldType))
                {
                    Log($"Ignored adding field {field.TypeName}::{field.Name} as it has no target type");
                    continue;
                }

                TypeReference? fieldType = null;
                string[] fieldTypeParts = field.FieldType.Split('|');
                if (fieldTypeParts.Length == 2 &&
                    TryGetWellKnownType(assemblyDefinition.MainModule, fieldTypeParts[0], fieldTypeParts[1], out TypeReference wellKnownType))
                {
                    fieldType = assemblyDefinition.MainModule.Import(wellKnownType);
                }
                else if (OxideDefinitions.OxideDefinitions.TryParseType(field.FieldType, out OxideTypeDefinition def, out string error))
                {
                    fieldType = assemblyDefinition.MainModule.Import(def.GetTypeReference());
                }
                else
                {
                    Log($"Failed to add field {field.TypeName}::{field.Name}, {error}");
                    continue;
                }

                FieldDefinition newField = new FieldDefinition(field.Name,
                    FieldAttributes.Public | FieldAttributes.NotSerialized,
                    fieldType);

                TypeDefinition target = assemblyDefinition.MainModule.GetType(field.TypeName);
                target.Fields.Add(newField);

                Log($"Applied new field {field.Name} to {field.TypeName}");
            }
        }

        private static bool TryGetWellKnownType(ModuleDefinition module, string assemblyName, string typeName, out TypeReference type)
        {
            string name = assemblyName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? assemblyName[..^4]
                : assemblyName;

            if (string.Equals(name, "mscorlib", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "System.Runtime", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "netstandard", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
            {
                switch (typeName)
                {
                    case "System.Boolean": type = module.TypeSystem.Boolean; return true;
                    case "System.Byte": type = module.TypeSystem.Byte; return true;
                    case "System.SByte": type = module.TypeSystem.SByte; return true;
                    case "System.Char": type = module.TypeSystem.Char; return true;
                    case "System.Int16": type = module.TypeSystem.Int16; return true;
                    case "System.UInt16": type = module.TypeSystem.UInt16; return true;
                    case "System.Int32": type = module.TypeSystem.Int32; return true;
                    case "System.UInt32": type = module.TypeSystem.UInt32; return true;
                    case "System.Int64": type = module.TypeSystem.Int64; return true;
                    case "System.UInt64": type = module.TypeSystem.UInt64; return true;
                    case "System.Single": type = module.TypeSystem.Single; return true;
                    case "System.Double": type = module.TypeSystem.Double; return true;
                    case "System.String": type = module.TypeSystem.String; return true;
                    case "System.Object": type = module.TypeSystem.Object; return true;
                    case "System.IntPtr": type = module.TypeSystem.IntPtr; return true;
                    case "System.UIntPtr": type = module.TypeSystem.UIntPtr; return true;
                    case "System.TypedReference": type = module.TypeSystem.TypedReference; return true;
                    case "System.Void": type = module.TypeSystem.Void; return true;
                }
            }

            type = null;
            return false;
        }

        private void ApplyModifier(Modifier modifier, AssemblyDefinition assembly)
        {
            if (modifier.Flagged)
            {
                // Log
                Log($"Ignored modifier changes to {modifier.Name} as it is flagged");
                return;
            }

            switch (modifier.Type)
            {
                case ModifierType.Field:
                {
                    FieldDefinition field = GetFieldDefinition(assembly, modifier.TypeName, modifier.Signature);

                    if (modifier.Signature.Exposure[0] != modifier.TargetExposure[0])
                    {
                        ReplaceExposure(modifier, field);
                    }

                    switch (modifier.TargetExposure.Length)
                    {
                        case 1 when field.IsStatic:
                        {
                            field.Attributes -= FieldAttributes.Static;

                            break;
                        }

                        case 2 when !field.IsStatic:
                        {
                            field.Attributes |= FieldAttributes.Static;

                            break;
                        }
                    }

                    Log($"Applied modifier changes to field {modifier.TypeName}::{modifier.Name}");

                    break;
                }

                case ModifierType.Method:
                {
                    MethodDefinition method = GetMethodDefinition(assembly, modifier.TypeName, modifier.Signature);

                    if (modifier.Signature.Exposure[0] != modifier.TargetExposure[0])
                    {
                        ReplaceExposure(modifier, method);
                    }

                    switch (modifier.TargetExposure.Length)
                    {
                        case 1:
                            if (method.IsStatic)
                            {
                                method.Attributes -= MethodAttributes.Static;
                            }

                            break;

                        case 2:
                            if (!method.IsStatic)
                            {
                                method.Attributes |= MethodAttributes.Static;
                            }

                            break;
                    }

                    Log($"Applied modifier changes to method {modifier.TypeName}::{modifier.Signature.Name}");

                    break;
                }

                case ModifierType.Property:
                {
                    PropertyDefinition property =
                        GetPropertyDefinition(assembly, modifier.TypeName, modifier.Signature);

                    MethodDefinition getMethod = property.GetMethod;

                    if (getMethod != null && modifier.Signature.Exposure[0] != modifier.TargetExposure[0])
                    {
                        ReplaceExposure(modifier, getMethod);
                    }

                    MethodDefinition setMethod = property.SetMethod;

                    if (setMethod != null && modifier.Signature.Exposure[1] != modifier.TargetExposure[1])
                    {
                        ReplaceExposure(modifier, setMethod, 1);
                    }

                    switch (modifier.TargetExposure.Length)
                    {
                        case 1:
                            if (getMethod != null && getMethod.IsStatic)
                            {
                                getMethod.Attributes -= MethodAttributes.Static;
                            }

                            if (setMethod != null && setMethod.IsStatic)
                            {
                                setMethod.Attributes -= MethodAttributes.Static;
                            }

                            break;

                        case 2:
                            if (getMethod != null && setMethod == null && !getMethod.IsStatic)
                            {
                                getMethod.Attributes |= MethodAttributes.Static;
                            }

                            break;

                        case 3:
                            if (getMethod != null && !getMethod.IsStatic)
                            {
                                getMethod.Attributes |= MethodAttributes.Static;
                            }

                            if (setMethod != null && !setMethod.IsStatic)
                            {
                                setMethod.Attributes |= MethodAttributes.Static;
                            }

                            break;
                    }

                    Log($"Applied modifier changes to property {modifier.TypeName}::{modifier.Name}");

                    break;
                }

                case ModifierType.Type:
                {
                    TypeDefinition typeDef = GetTypeDefinition(assembly, modifier.TypeName);

                    if (modifier.Signature.Exposure[0] != modifier.TargetExposure[0])
                    {
                        ReplaceExposure(modifier, typeDef);
                    }

                    switch (modifier.TargetExposure.Length)
                    {
                        case 1:
                            if (typeDef.IsAbstract && typeDef.IsSealed)
                            {
                                typeDef.Attributes -= TypeAttributes.Abstract | TypeAttributes.Sealed;
                            }

                            break;

                        case 2:
                            if (!typeDef.IsAbstract && !typeDef.IsSealed)
                            {
                                typeDef.Attributes |= TypeAttributes.Abstract | TypeAttributes.Sealed;
                            }

                            break;
                    }

                    Log($"Applied modifier changes to type {modifier.TypeName}");

                    break;
                }
            }
        }

        private void ReplaceExposure(Modifier modifier, FieldDefinition field)
        {
            switch (modifier.Signature.Exposure[0])
            {
                case Exposure.Private:
                    field.Attributes -= FieldAttributes.Private;
                    break;

                case Exposure.Protected:
                    field.Attributes -= FieldAttributes.Family;
                    break;

                case Exposure.Public:
                    field.Attributes -= FieldAttributes.Public;
                    break;

                case Exposure.Internal:
                    field.Attributes -= FieldAttributes.Assembly;
                    break;
            }

            switch (modifier.TargetExposure[0])
            {
                case Exposure.Private:
                    field.Attributes |= FieldAttributes.Private;
                    break;

                case Exposure.Protected:
                    field.Attributes |= FieldAttributes.Family;
                    break;

                case Exposure.Public:
                    field.Attributes |= FieldAttributes.Public;
                    break;

                case Exposure.Internal:
                    field.Attributes |= FieldAttributes.Assembly;
                    break;
            }
        }

        private void ReplaceExposure(Modifier modifier, MethodDefinition method, int index = 0)
        {
            switch (modifier.Signature.Exposure[index])
            {
                case Exposure.Private:
                    method.Attributes -= MethodAttributes.Private;
                    break;

                case Exposure.Protected:
                    method.Attributes -= MethodAttributes.Family;
                    break;

                case Exposure.Public:
                    method.Attributes -= MethodAttributes.Public;
                    break;

                case Exposure.Internal:
                    method.Attributes -= MethodAttributes.Assembly;
                    break;
            }

            switch (modifier.TargetExposure[index])
            {
                case Exposure.Private:
                    method.Attributes |= MethodAttributes.Private;
                    break;

                case Exposure.Protected:
                    method.Attributes |= MethodAttributes.Family;
                    break;

                case Exposure.Public:
                    method.Attributes |= MethodAttributes.Public;
                    break;

                case Exposure.Internal:
                    method.Attributes |= MethodAttributes.Assembly;
                    break;
            }
        }

        private void ReplaceExposure(Modifier modifier, TypeDefinition typeDefinition)
        {
            switch (modifier.Signature.Exposure[0])
            {
                case Exposure.Private:
                {
                    if (typeDefinition.IsNested)
                    {
                        typeDefinition.Attributes -= TypeAttributes.NestedPrivate;
                    }
                    else
                    {
                        typeDefinition.Attributes -= TypeAttributes.NotPublic;
                    }

                    break;
                }

                case Exposure.Public:
                {
                    if (typeDefinition.IsNested)
                    {
                        typeDefinition.Attributes -= TypeAttributes.NestedPublic;
                    }
                    else
                    {
                        typeDefinition.Attributes -= TypeAttributes.Public;
                    }

                    break;
                }
            }

            switch (modifier.TargetExposure[0])
            {
                case Exposure.Private:
                {
                    if (typeDefinition.IsNested)
                    {
                        typeDefinition.Attributes |= TypeAttributes.NestedPrivate;
                    }
                    else
                    {
                        typeDefinition.Attributes |= TypeAttributes.NotPublic;
                    }

                    break;
                }

                case Exposure.Public:
                {
                    if (typeDefinition.IsNested)
                    {
                        typeDefinition.Attributes |= TypeAttributes.NestedPublic;
                    }
                    else
                    {
                        typeDefinition.Attributes |= TypeAttributes.Public;
                    }

                    break;
                }
            }
        }

        private MethodDefinition GetMethodDefinition(AssemblyDefinition assemblyDefinition, string typeName, MethodSignature signature)
        {
            try
            {
                TypeDefinition type = assemblyDefinition.Modules
                                                        .SelectMany(m => m.GetTypes())
                                                        .Single(t => t.FullName == typeName);

                return type.Methods.Single(m => Utility.GetMethodSignature(m).Equals(signature));
            }
            catch
            {
                string message = $"Failed to locate method {typeName}::{signature.Name} in assembly {assemblyDefinition.FullName}";

                WriteToLog(message);
                throw new Exception(message);
            }
        }

        private MethodDefinition GetMethodDefinition(AssemblyDefinition assemblyDefinition, string typeName, ModifierSignature signature)
        {
            try
            {
                TypeDefinition type = assemblyDefinition.Modules
                                                        .SelectMany(m => m.GetTypes())
                                                        .Single(t => t.FullName == typeName);

                return type.Methods.Single(m => Utility.GetModifierSignature(m).Equals(signature));
            }
            catch
            {
                string message = $"Failed to locate method {typeName}::{signature.Name} in assembly {assemblyDefinition.FullName}";

                WriteToLog(message);
                throw new Exception(message);
            }
        }

        private FieldDefinition GetFieldDefinition(AssemblyDefinition assembly, string typeName, ModifierSignature signature)
        {
            try
            {
                TypeDefinition type = assembly.Modules.SelectMany(m => m.GetTypes()).Single(t => t.FullName == typeName);
                return type.Fields.Single(m => Utility.GetModifierSignature(m).Equals(signature));
            }
            catch (Exception)
            {
                string message = $"Failed to locate field {typeName}::{signature.Name} in assembly {assembly.FullName}";

                WriteToLog(message);
                throw new Exception(message);
            }
        }

        private PropertyDefinition GetPropertyDefinition(AssemblyDefinition assembly, string typeName, ModifierSignature signature)
        {
            try
            {
                TypeDefinition type = assembly.Modules.SelectMany(m => m.GetTypes()).Single(t => t.FullName == typeName);
                return type.Properties.Single(m => Utility.GetModifierSignature(m).Equals(signature));
            }
            catch (Exception)
            {
                string message = $"Failed to locate property {typeName}::{signature.Name} in assembly {assembly.FullName}";

                WriteToLog(message);
                throw new Exception(message);
            }
        }

        private TypeDefinition GetTypeDefinition(AssemblyDefinition assembly, string typeName)
        {
            try
            {
                return assembly.Modules.SelectMany(m => m.GetTypes()).Single(t => t.FullName == typeName);
            }
            catch (Exception)
            {
                string message = $"Failed to locate type {typeName} in assembly {assembly.FullName}";

                WriteToLog(message);
                throw new Exception(message);
            }
        }
    }
}
