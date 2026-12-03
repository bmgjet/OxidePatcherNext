using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.Metadata;
using Mono.Cecil.Cil;
using Mono.Collections.Generic;
using Oxide.Patcher.Patching;
using MethodDefinition = Mono.Cecil.MethodDefinition;

namespace Oxide.Patcher.Common;

/// <summary>
/// Contains code decompiling utility methods.
/// </summary>
public static class Decompiler
{
    private static readonly DecompilerSettings DecompilerSettings = new()
    {
        UsingDeclarations = false
    };

    private static readonly Dictionary<string, (PEFile PeFile, CSharpDecompiler Decompiler)> DecompilerCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, CachingAssemblyResolver> ResolverCache = new(StringComparer.OrdinalIgnoreCase);

    internal static IAssemblyResolver GetResolver(string targetDirectory, MetadataFile mainFile)
    {
        string? targetFramework = mainFile.DetectTargetFrameworkId();
        string? runtimePack = mainFile.DetectRuntimePack();
        string mscorlibPath = Path.Combine(targetDirectory, "mscorlib.dll");
        if (File.Exists(mscorlibPath))
        {
            if (string.IsNullOrWhiteSpace(targetFramework))
            {
                targetFramework = ".NETFramework,Version=v4.8";
            }

            if (targetFramework.StartsWith(".NETFramework", StringComparison.OrdinalIgnoreCase))
            {
                runtimePack = null;
            }
        }

        return ResolverCache.GetOrAdd(targetDirectory, dir => new CachingAssemblyResolver(
            new UniversalAssemblyResolver(dir, true, targetFramework, runtimePack, PEStreamOptions.PrefetchEntireImage),
            dir));
    }

    private sealed class CachingAssemblyResolver : IAssemblyResolver
    {
        private readonly UniversalAssemblyResolver _inner;
        private readonly string _targetDirectory;
        private readonly ConcurrentDictionary<string, MetadataFile> _cache = new();

        public CachingAssemblyResolver(UniversalAssemblyResolver inner, string targetDirectory)
        {
            _inner = inner;
            _targetDirectory = targetDirectory;
        }

        public MetadataFile Resolve(IAssemblyReference reference) =>
            _cache.GetOrAdd(reference.FullName, _ => ResolveCore(reference));

        public MetadataFile ResolveModule(MetadataFile mainModule, string moduleName) => _inner.ResolveModule(mainModule, moduleName);

        public Task<MetadataFile> ResolveAsync(IAssemblyReference reference) => Task.FromResult(Resolve(reference));

        public Task<MetadataFile> ResolveModuleAsync(MetadataFile mainModule, string moduleName) => Task.FromResult(ResolveModule(mainModule, moduleName));

        private MetadataFile ResolveCore(IAssemblyReference reference)
        {
            try
            {
                return _inner.Resolve(reference);
            }
            catch (ResolutionException)
            {
                string? path = FindAssembly(reference.Name);
                if (path == null)
                {
                    throw;
                }

                using FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return new PEFile(path, stream, PEStreamOptions.PrefetchEntireImage);
            }
        }

        private string? FindAssembly(string name)
        {
            string runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
            string[] searchDirectories =
            {
                _targetDirectory,
                runtimeDirectory,
                AppContext.BaseDirectory
            };

            foreach (string directory in searchDirectories)
            {
                if (string.IsNullOrWhiteSpace(directory))
                {
                    continue;
                }

                string candidate = Path.Combine(directory, $"{name}.dll");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Decompiles the specified method body to MSIL.
    /// </summary>
    public static string? DecompileToIL(MethodBody? body)
    {
        if (body?.Instructions == null)
        {
            return null;
        }

        StringBuilder sb = new();
        Collection<Instruction> instructions = body.Instructions;
        for (int i = 0; i < instructions.Count; i++)
        {
            sb.AppendLine(instructions[i].ToString().Replace("\n", "\\n"));
        }

        return sb.ToString();
    }

    public static SyntaxTree GetSyntaxTree(MethodDefinition methodDefinition)
    {
        using DecompilerWrapper decompiler = GetDecompiler(methodDefinition);
        MethodDefinitionHandle handle = (MethodDefinitionHandle)MetadataTokens.EntityHandle(methodDefinition.MetadataToken.ToInt32());
        return decompiler.Decompile(handle);
    }

    public static async Task<string> GetSourceCode(MethodDefinition methodDefinition, ILWeaver? weaver = null)
    {
        try
        {
            return await Task.Run(() =>
            {
                EntityHandle handle = MetadataTokens.EntityHandle(methodDefinition.MetadataToken.ToInt32());
                using DecompilerWrapper decompiler = GetDecompiler(methodDefinition, weaver);
                return decompiler.DecompileAsString(handle);
            });
        }
        catch (Exception ex)
        {
            return "Error in creating source code from IL: " + ex;
        }
    }

    private static DecompilerWrapper GetDecompiler(MethodDefinition methodDefinition, ILWeaver? weaver = null, bool writeToStream = false)
    {
        string targetDirectory = PatcherContext.TargetDirectory;

        if (weaver != null || writeToStream)
        {
            weaver?.Apply(methodDefinition.Body);

            MemoryStream assemblyStream = new();
            methodDefinition.Module.Assembly.Write(assemblyStream);
            assemblyStream.Position = 0;

            PEFile tempPeFile = new("temporary", assemblyStream);
            IAssemblyResolver tempResolver = GetResolver(targetDirectory, tempPeFile);

            return new DecompilerWrapper(new CSharpDecompiler(tempPeFile, tempResolver, DecompilerSettings), tempPeFile, assemblyStream, ownsPeFile: true);
        }

        string assemblyName = methodDefinition.Module.Assembly.Name.Name;
        string originalPath = Path.Combine(targetDirectory, $"{assemblyName}_Original.dll");
        string path = File.Exists(originalPath) ? originalPath : Path.Combine(targetDirectory, $"{assemblyName}.dll");

        lock (DecompilerCache)
        {
            if (!DecompilerCache.TryGetValue(path, out (PEFile PeFile, CSharpDecompiler Decompiler) cached))
            {
                PEFile peFile;
                using (FileStream fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    peFile = new PEFile(path, fs, PEStreamOptions.PrefetchEntireImage);
                }

                IAssemblyResolver resolver = GetResolver(targetDirectory, peFile);
                cached = (peFile, new CSharpDecompiler(peFile, resolver, DecompilerSettings));
                DecompilerCache[path] = cached;
            }

            return new DecompilerWrapper(cached.Decompiler, cached.PeFile, null, ownsPeFile: false);
        }
    }

    private readonly struct DecompilerWrapper : IDisposable
    {
        private readonly CSharpDecompiler _decompiler;
        private readonly PEFile _peFile;
        private readonly MemoryStream? _assemblyStream;
        private readonly bool _ownsPeFile;

        public DecompilerWrapper(CSharpDecompiler decompiler, PEFile peFile, MemoryStream? assemblyStream, bool ownsPeFile)
        {
            _decompiler = decompiler;
            _peFile = peFile;
            _assemblyStream = assemblyStream;
            _ownsPeFile = ownsPeFile;
        }

        public string DecompileAsString(EntityHandle handle) => _decompiler.DecompileAsString(handle);

        public SyntaxTree Decompile(EntityHandle handle) => _decompiler.Decompile(handle);

        public void Dispose()
        {
            if (_ownsPeFile)
            {
                _peFile.Dispose();
            }

            _assemblyStream?.Dispose();
        }
    }
}
