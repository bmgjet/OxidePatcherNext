using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Patching;
using AssemblyDefinition = Mono.Cecil.AssemblyDefinition;
using CecilFieldAttributes = Mono.Cecil.FieldAttributes;
using CecilMethodAttributes = Mono.Cecil.MethodAttributes;
using CecilTypeAttributes = Mono.Cecil.TypeAttributes;
using Instruction = Mono.Cecil.Cil.Instruction;
using MethodDefinition = Mono.Cecil.MethodDefinition;
using OpCode = Mono.Cecil.Cil.OpCode;
using OpCodes = Mono.Cecil.Cil.OpCodes;
using TypeDefinition = Mono.Cecil.TypeDefinition;
using TypeReference = Mono.Cecil.TypeReference;

namespace Oxide.Patcher.Common;

internal sealed record CSharpIlResult(
    IReadOnlyList<Modify.InstructionData> Instructions,
    string IlText,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

internal static class CSharpIlCompiler
{
    private const string GeneratedTypeName = "Oxide.Patcher.Generated.PatchTarget";
    private const string GeneratedMethodName = "Execute";

    private static readonly Dictionary<short, string> OpCodeNames =
        typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(field => (OpCode)field.GetValue(null)!)
            .GroupBy(opCode => opCode.Value)
            .ToDictionary(group => group.Key, group => typeof(OpCodes)
                .GetFields(BindingFlags.Public | BindingFlags.Static)
                .First(field => ((OpCode)field.GetValue(null)!).Value == group.Key)
                .Name
                .ToLowerInvariant());

    public static string BuildTemplate(MethodDefinition target, string? decompiledSource, bool includeDecompiledBody = false)
    {
        (List<string> usings, string body) = includeDecompiledBody
            ? ExtractFromDecompiledSource(decompiledSource, target.Name)
            : (new List<string>(), string.Empty);
        string returnType = GetCSharpTypeName(target.ReturnType);
        string instanceKeyword = target.IsStatic ? "static " : string.Empty;
        string parameters = string.Join(
            ", ",
            target.Parameters.Select((parameter, index) =>
                $"{GetCSharpTypeName(parameter.ParameterType)} {EscapeIdentifier(string.IsNullOrWhiteSpace(parameter.Name) ? $"arg{index}" : parameter.Name)}"));

        TypeDefinition declaringType = target.DeclaringType;
        bool canDerive = declaringType.IsClass && !declaringType.IsSealed && !declaringType.IsValueType;
        string baseType = canDerive ? $" : {GetCSharpTypeName(declaringType)}" : string.Empty;

        StringBuilder template = new();
        template.AppendLine("#nullable disable");
        foreach (string usingDirective in new[]
                 {
                     "using System;",
                     "using System.Collections.Generic;",
                     "using System.Linq;",
                     "using System.Text;",
                     "using System.Threading.Tasks;"
                 }.Concat(usings).Distinct())
        {
            template.AppendLine(usingDirective);
        }

        template.AppendLine();
        template.AppendLine("namespace Oxide.Patcher.Generated");
        template.AppendLine("{");
        template.AppendLine($"    public abstract class PatchTarget{baseType}");
        template.AppendLine("    {");
        template.AppendLine($"        public {instanceKeyword}{returnType} {GeneratedMethodName}({parameters})");
        template.AppendLine("        {");
        if (string.IsNullOrWhiteSpace(body))
        {
            template.AppendLine("            // Write C# statements here, compile, then use the generated instructions.");
        }
        else
        {
            foreach (string line in body.Replace("\r\n", "\n").Split('\n'))
            {
                template.Append("            ");
                template.AppendLine(line);
            }
        }

        template.AppendLine("        }");
        template.AppendLine("    }");
        template.AppendLine("}");
        return template.ToString();
    }

    public static CSharpIlResult Compile(string code, string targetDirectory, string assemblyName)
    {
        List<string> errors = new();
        List<string> warnings = new();
        if (string.IsNullOrWhiteSpace(code))
        {
            errors.Add("The C# editor is empty.");
            return new CSharpIlResult(Array.Empty<Modify.InstructionData>(), string.Empty, errors, warnings);
        }

        CSharpParseOptions parseOptions = new(LanguageVersion.Latest);
        CSharpCompilationOptions compilationOptions = new(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release,
            allowUnsafe: true,
            nullableContextOptions: NullableContextOptions.Disable);

        List<MetadataReference> references = BuildReferences(targetDirectory, assemblyName, warnings);
        if (references.Count == 0)
        {
            errors.Add("No reference assemblies were found for the project.");
            return new CSharpIlResult(Array.Empty<Modify.InstructionData>(), string.Empty, errors, warnings);
        }

        SyntaxTree parsedTree = CSharpSyntaxTree.ParseText(code, parseOptions);
        CSharpCompilation analysisCompilation = CSharpCompilation.Create(
            $"OxidePatcher.Analysis.{Guid.NewGuid():N}",
            new[] { parsedTree },
            references,
            compilationOptions);
        SemanticModel semanticModel = analysisCompilation.GetSemanticModel(parsedTree);
        CSharpSyntaxNode rewrittenRoot = (CSharpSyntaxNode)new ForeachRewriter(semanticModel).Visit(parsedTree.GetRoot())!;
        SyntaxTree syntaxTree = CSharpSyntaxTree.Create(rewrittenRoot, parseOptions);

        string generatedAssemblyName = $"OxidePatcher.Generated.{Guid.NewGuid():N}";
        CSharpCompilation compilation = CSharpCompilation.Create(
            generatedAssemblyName,
            new[] { syntaxTree },
            references,
            compilationOptions);

        using MemoryStream assemblyStream = new();
        EmitResult emitResult = compilation.Emit(assemblyStream);
        foreach (Diagnostic diagnostic in emitResult.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
        {
            errors.Add(diagnostic.ToString());
        }

        if (!emitResult.Success || errors.Count > 0)
        {
            return new CSharpIlResult(Array.Empty<Modify.InstructionData>(), string.Empty, errors, warnings);
        }

        assemblyStream.Position = 0;
        using AssemblyDefinition generated = AssemblyDefinition.ReadAssembly(assemblyStream);
        TypeDefinition? type = generated.MainModule.Types.FirstOrDefault(t => t.FullName == GeneratedTypeName);
        MethodDefinition? method = type?.Methods.FirstOrDefault(m => m.Name == GeneratedMethodName);
        if (method?.HasBody != true)
        {
            errors.Add($"The generated '{GeneratedTypeName}' type or '{GeneratedMethodName}' method was not found.");
            return new CSharpIlResult(Array.Empty<Modify.InstructionData>(), string.Empty, errors, warnings);
        }

        if (method.Body.HasExceptionHandlers)
        {
            errors.Add("Generated code contains try/catch/finally handlers (often from an unsupported foreach or using block), which the Modify instruction format cannot represent.");
            return new CSharpIlResult(Array.Empty<Modify.InstructionData>(), string.Empty, errors, warnings);
        }

        if (method.Body.Variables.Count > 0)
        {
            warnings.Add(
                $"Generated code uses {method.Body.Variables.Count} local variable(s). Local indexes are copied as-is and may collide with the target method's existing locals.");
        }

        List<Instruction> instructions = method.Body.Instructions.ToList();
        Dictionary<Instruction, int> indices = instructions
            .Select((instruction, index) => (instruction, index))
            .ToDictionary(pair => pair.instruction, pair => pair.index);

        List<Modify.InstructionData> data = new();
        foreach (Instruction instruction in instructions)
        {
            if (!TryMapInstruction(instruction, indices, out Modify.InstructionData? mapped, out string error))
            {
                errors.Add($"IL offset {instruction.Offset:X4} ({instruction.OpCode.Name}): {error}");
                continue;
            }

            data.Add(mapped!);
        }

        if (errors.Count > 0)
        {
            return new CSharpIlResult(Array.Empty<Modify.InstructionData>(), string.Empty, errors, warnings);
        }

        return new CSharpIlResult(
            data,
            Decompiler.DecompileToIL(method.Body) ?? string.Empty,
            errors,
            warnings);
    }

    private static List<MetadataReference> BuildReferences(string targetDirectory, string assemblyName, List<string> warnings)
    {
        List<MetadataReference> references = new();
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);

        void AddImage(string simpleName, byte[] image, string description)
        {
            if (!names.Add(simpleName))
            {
                return;
            }

            try
            {
                references.Add(MetadataReference.CreateFromImage(image));
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not reference {description}: {ex.Message}");
            }
        }

        void AddFile(string path)
        {
            if (!File.Exists(path) || !string.Equals(Path.GetExtension(path), ".dll", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string simpleName = Path.GetFileNameWithoutExtension(path);
            if (!names.Add(simpleName))
            {
                return;
            }

            try
            {
                _ = AssemblyName.GetAssemblyName(path);
            }
            catch
            {
                return;
            }

            try
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not reference {Path.GetFileName(path)}: {ex.Message}");
            }
        }

        void AddEmbeddedOxideCore()
        {
            try
            {
                using Stream? stream = typeof(global::Oxide.Patcher.PatcherContext).Assembly
                    .GetManifestResourceStream("Oxide.Patcher.Assets.Oxide.Core.dll");
                if (stream == null)
                {
                    warnings.Add("The embedded Oxide.Core.dll resource could not be found.");
                    return;
                }

                using MemoryStream buffer = new();
                stream.CopyTo(buffer);
                AddImage("Oxide.Core", buffer.ToArray(), "embedded Oxide.Core.dll");
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not reference embedded Oxide.Core.dll: {ex.Message}");
            }
        }

        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string trustedAssemblies)
        {
            foreach (string path in trustedAssemblies.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                AddFile(path);
            }
        }

        if (!Directory.Exists(targetDirectory))
        {
            warnings.Add($"The project target directory does not exist: {targetDirectory}");
            return references;
        }

        HashSet<string> targetFiles = Directory
            .EnumerateFiles(targetDirectory, "*.dll", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => name != null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)!;

        bool targetAssemblyAdded = false;
        foreach (string path in Directory
                     .EnumerateFiles(targetDirectory, "*.dll", SearchOption.TopDirectoryOnly)
                     .Where(path =>
                     {
                         string fileName = Path.GetFileName(path);
                         if (!fileName.EndsWith("_Original.dll", StringComparison.OrdinalIgnoreCase))
                         {
                             return true;
                         }

                         string originalBase = fileName[..^"_Original.dll".Length] + ".dll";
                         return !targetFiles.Contains(originalBase);
                     })
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(GetAssemblySimpleName(path), assemblyName, StringComparison.OrdinalIgnoreCase))
            {
                if (!targetAssemblyAdded)
                {
                    targetAssemblyAdded = true;
                    try
                    {
                        AddImage(assemblyName, CreateAccessibleAssemblyImage(path, targetDirectory), $"{Path.GetFileName(path)} (accessible copy)");
                    }
                    catch (Exception ex)
                    {
                        warnings.Add($"Could not create an accessible reference for {Path.GetFileName(path)}: {ex.Message}");
                        AddFile(path);
                    }
                }

                continue;
            }

            AddFile(path);
        }

        if (!names.Contains("Oxide.Core"))
        {
            AddEmbeddedOxideCore();
        }

        string? runtimeDirectory = FindTargetRuntimeDirectory(targetDirectory);
        if (runtimeDirectory != null)
        {
            foreach (string path in Directory
                         .EnumerateFiles(runtimeDirectory, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
            {
                AddFile(path);
            }
        }

        return references;
    }

    private static string? GetAssemblySimpleName(string path)
    {
        try
        {
            return AssemblyName.GetAssemblyName(path).Name;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] CreateAccessibleAssemblyImage(string path, string targetDirectory)
    {
        using MemoryStream input = new(File.ReadAllBytes(path), writable: false);
        using PatcherAssemblyResolver resolver = new(targetDirectory);
        using AssemblyDefinition assembly = AssemblyDefinition.ReadAssembly(input, new ReaderParameters
        {
            AssemblyResolver = resolver
        });
        foreach (ModuleDefinition module in assembly.Modules)
        {
            foreach (TypeDefinition type in module.Types)
            {
                MakeTypeAccessible(type);
            }
        }

        using MemoryStream output = new();
        assembly.Write(output);
        return output.ToArray();
    }

    private static void MakeTypeAccessible(TypeDefinition type)
    {
        if (type.IsNested)
        {
            if ((type.Attributes & CecilTypeAttributes.VisibilityMask) != CecilTypeAttributes.NestedPublic)
            {
                type.Attributes = (type.Attributes & ~CecilTypeAttributes.VisibilityMask) | CecilTypeAttributes.NestedPublic;
            }
        }
        else if ((type.Attributes & CecilTypeAttributes.VisibilityMask) == CecilTypeAttributes.NotPublic)
        {
            type.Attributes = (type.Attributes & ~CecilTypeAttributes.VisibilityMask) | CecilTypeAttributes.Public;
        }

        foreach (FieldDefinition field in type.Fields)
        {
            if ((field.Attributes & CecilFieldAttributes.FieldAccessMask) != CecilFieldAttributes.Public)
            {
                field.Attributes = (field.Attributes & ~CecilFieldAttributes.FieldAccessMask) | CecilFieldAttributes.Public;
            }
        }

        foreach (MethodDefinition method in type.Methods)
        {
            if ((method.Attributes & CecilMethodAttributes.MemberAccessMask) != CecilMethodAttributes.Public)
            {
                method.Attributes = (method.Attributes & ~CecilMethodAttributes.MemberAccessMask) | CecilMethodAttributes.Public;
            }
        }

        foreach (TypeDefinition nested in type.NestedTypes)
        {
            MakeTypeAccessible(nested);
        }
    }

    private static string? FindTargetRuntimeDirectory(string targetDirectory)
    {
        try
        {
            return Directory
                .EnumerateDirectories(targetDirectory, "shared", SearchOption.AllDirectories)
                .SelectMany(shared => Directory.EnumerateDirectories(
                    shared,
                    "Microsoft.NETCore.App",
                    SearchOption.TopDirectoryOnly))
                .SelectMany(runtime => Directory.EnumerateDirectories(runtime))
                .Where(directory =>
                    File.Exists(Path.Combine(directory, "System.Runtime.dll")) &&
                    File.Exists(Path.Combine(directory, "System.Private.CoreLib.dll")))
                .OrderByDescending(directory => GetRuntimeVersion(Path.GetFileName(directory)))
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static Version GetRuntimeVersion(string? directoryName) =>
        Version.TryParse(directoryName, out Version? version) ? version : new Version(0, 0);

    private static bool TryMapInstruction(
        Instruction instruction,
        IReadOnlyDictionary<Instruction, int> indices,
        out Modify.InstructionData? mapped,
        out string error)
    {
        mapped = null;
        error = string.Empty;
        if (!OpCodeNames.TryGetValue(instruction.OpCode.Value, out string? opCodeName))
        {
            error = "The opcode is not available in the target instruction table.";
            return false;
        }

        object? operand = instruction.Operand;
        Modify.InstructionData data = new()
        {
            OpCode = opCodeName
        };

        switch (operand)
        {
            case null:
                data.OpType = Modify.OpType.None;
                break;

            case sbyte value:
                data.OpType = Modify.OpType.SByte;
                data.Operand = value;
                break;

            case byte value:
                data.OpType = Modify.OpType.Byte;
                data.Operand = value;
                break;

            case int value:
                data.OpType = Modify.OpType.Int32;
                data.Operand = value;
                break;

            case long value:
                data.OpType = Modify.OpType.Int64;
                data.Operand = value;
                break;

            case float value:
                data.OpType = Modify.OpType.Single;
                data.Operand = value;
                break;

            case double value:
                data.OpType = Modify.OpType.Double;
                data.Operand = value;
                break;

            case string value:
                data.OpType = Modify.OpType.String;
                data.Operand = value;
                break;

            case VariableDefinition variable:
                data.OpType = Modify.OpType.Variable;
                data.Operand = variable.Index;
                break;

            case ParameterDefinition parameter:
                data.OpType = Modify.OpType.Parameter;
                data.Operand = parameter.Index;
                break;

            case MethodReference method:
                data.OpType = Modify.OpType.Method;
                data.Operand = FormatMethod(method);
                break;

            case FieldReference field:
                data.OpType = Modify.OpType.Field;
                data.Operand = FormatField(field);
                break;

            case TypeReference type:
                data.OpType = Modify.OpType.Type;
                data.Operand = FormatType(type);
                break;

            case Instruction target:
                if (!indices.TryGetValue(target, out int targetIndex))
                {
                    error = "A branch target points outside the generated instruction list.";
                    return false;
                }

                data.OpType = Modify.OpType.Instruction;
                data.Operand = targetIndex;
                data.ReferencesNewInstruction = true;
                break;

            case Instruction[] _:
                error = "switch instructions are not supported by the Modify instruction format.";
                return false;

            default:
                error = $"Unsupported operand type {operand.GetType().Name}.";
                return false;
        }

        mapped = data;
        return true;
    }

    private static string FormatMethod(MethodReference method)
    {
        string assembly = GetScopeName(method.DeclaringType?.Scope ?? method.Module?.Assembly?.Name, method.Module);
        string type = FormatTypeKey(method.DeclaringType);
        string name = method.Name;
        if (method.HasParameters)
        {
            name += $"({string.Join(",", method.Parameters.Select(parameter => FormatTypeKey(parameter.ParameterType)))})";
        }

        return $"{assembly}|{type}|{name}";
    }

    private static string FormatField(FieldReference field) =>
        $"{GetScopeName(field.DeclaringType?.Scope ?? field.Module?.Assembly?.Name, field.Module)}|{FormatTypeKey(field.DeclaringType)}|{field.Name}";

    private static string FormatType(TypeReference type) =>
        $"{GetScopeName(type.Scope, type.Module)}|{FormatTypeKey(type)}";

    private static string FormatTypeKey(TypeReference? type)
    {
        if (type == null)
        {
            return "System.Object";
        }

        if (type is ByReferenceType byReference)
        {
            return FormatTypeKey(byReference.ElementType) + "&";
        }

        if (type is ArrayType array)
        {
            return FormatTypeKey(array.ElementType) + "[]";
        }

        if (type is GenericInstanceType generic)
        {
            return $"{FormatTypeKey(generic.ElementType)}[{string.Join(",", generic.GenericArguments.Select(FormatTypeKey))}]";
        }

        if (type is GenericParameter genericParameter)
        {
            return genericParameter.Name;
        }

        string name = type.FullName;
        int tick = name.IndexOf('`');
        if (tick >= 0)
        {
            int end = tick;
            while (end + 1 < name.Length && char.IsDigit(name[end + 1]))
            {
                end++;
            }

            name = name.Remove(tick, end - tick + 1);
        }

        return name;
    }

    private static string GetScopeName(object? scope, ModuleDefinition? fallbackModule)
    {
        string? name = scope switch
        {
            AssemblyNameReference reference => reference.Name,
            ModuleDefinition module => module.Assembly?.Name?.Name,
            ModuleReference reference => reference.Name,
            _ => fallbackModule?.Assembly?.Name?.Name
        };

        if (string.IsNullOrWhiteSpace(name))
        {
            name = "mscorlib";
        }

        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        if (string.Equals(name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "System.Runtime", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, "netstandard", StringComparison.OrdinalIgnoreCase))
        {
            return "mscorlib";
        }

        return name;
    }

    private static (List<string> Usings, string Body) ExtractFromDecompiledSource(string? source, string methodName)
    {
        List<string> usings = new();
        if (string.IsNullOrWhiteSpace(source))
        {
            return (usings, string.Empty);
        }

        try
        {
            SyntaxNode root = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();
            usings.AddRange(root.DescendantNodes()
                .OfType<UsingDirectiveSyntax>()
                .Select(usingDirective => usingDirective.ToString())
                .Distinct());

            BlockSyntax? bodyNode = root.DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(candidate => candidate.Identifier.Text == methodName)
                ?.Body;
            bodyNode ??= root.DescendantNodes()
                .OfType<LocalFunctionStatementSyntax>()
                .FirstOrDefault(candidate => candidate.Identifier.Text == methodName)
                ?.Body;

            string? body = bodyNode?.Statements.ToFullString();
            if (string.IsNullOrWhiteSpace(body))
            {
                bool looksLikeCompilationUnit = root.DescendantNodes().Any(node =>
                    node is TypeDeclarationSyntax or NamespaceDeclarationSyntax or FileScopedNamespaceDeclarationSyntax or
                        BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax);
                body = looksLikeCompilationUnit ? string.Empty : source;
            }

            return (usings, body?.Trim() ?? string.Empty);
        }
        catch
        {
            return (usings, source);
        }
    }

    private static string GetCSharpTypeName(TypeReference type)
    {
        if (type is ByReferenceType byReference)
        {
            return "ref " + GetCSharpTypeName(byReference.ElementType);
        }

        if (type is ArrayType array)
        {
            return GetCSharpTypeName(array.ElementType) + "[]";
        }

        if (type is GenericInstanceType generic)
        {
            return $"{GetCSharpTypeName(generic.ElementType)}<{string.Join(", ", generic.GenericArguments.Select(GetCSharpTypeName))}>";
        }

        if (type is GenericParameter genericParameter)
        {
            return EscapeIdentifier(genericParameter.Name);
        }

        return type.FullName switch
        {
            "System.Void" => "void",
            "System.Boolean" => "bool",
            "System.Byte" => "byte",
            "System.SByte" => "sbyte",
            "System.Char" => "char",
            "System.Int16" => "short",
            "System.UInt16" => "ushort",
            "System.Int32" => "int",
            "System.UInt32" => "uint",
            "System.Int64" => "long",
            "System.UInt64" => "ulong",
            "System.Single" => "float",
            "System.Double" => "double",
            "System.Decimal" => "decimal",
            "System.String" => "string",
            "System.Object" => "object",
            "System.IntPtr" => "nint",
            "System.UIntPtr" => "nuint",
            _ => "global::" + StripArity(type.FullName.Replace('+', '.').Replace('/', '.'))
        };
    }

    private static string StripArity(string name)
    {
        int tick = name.IndexOf('`');
        if (tick >= 0)
        {
            int end = tick;
            while (end + 1 < name.Length && char.IsDigit(name[end + 1]))
            {
                end++;
            }

            return name.Remove(tick, end - tick + 1);
        }

        return name;
    }

    private static string EscapeIdentifier(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "arg";
        }

        string escaped = name.Replace('.', '_').Replace('-', '_');
        if (!SyntaxFacts.IsValidIdentifier(escaped))
        {
            escaped = "arg_" + escaped;
        }

        return SyntaxFacts.GetKeywordKind(escaped) != SyntaxKind.None ? "@" + escaped : escaped;
    }

    private sealed class ForeachRewriter : CSharpSyntaxRewriter
    {
        private readonly SemanticModel _semanticModel;
        private int _counter;

        public ForeachRewriter(SemanticModel semanticModel)
        {
            _semanticModel = semanticModel;
        }

        public override SyntaxNode? VisitForEachStatement(ForEachStatementSyntax node)
        {
            if (node.AwaitKeyword != default ||
                !TryGetIndexableType(node.Expression, out bool isArray))
            {
                return base.VisitForEachStatement(node);
            }

            int index = _counter++;
            string listName = $"__csharpIlList{index}";
            string indexName = $"__csharpIlIndex{index}";
            string countMember = isArray ? "Length" : "Count";
            StatementSyntax visitedBody = (StatementSyntax)Visit(node.Statement)!;
            BlockSyntax bodyBlock = visitedBody as BlockSyntax ?? SyntaxFactory.Block(visitedBody);
            StatementSyntax itemDeclaration = SyntaxFactory.ParseStatement(
                $"{node.Type} {node.Identifier.Text} = {listName}[{indexName}];");
            BlockSyntax newBody = bodyBlock.WithStatements(bodyBlock.Statements.Insert(0, itemDeclaration));

            ForStatementSyntax forStatement = (ForStatementSyntax)SyntaxFactory.ParseStatement(
                $"for (int {indexName} = 0; {indexName} < {listName}.{countMember}; {indexName}++) {{ }}");
            forStatement = forStatement.WithStatement(newBody);

            StatementSyntax listDeclaration = SyntaxFactory.ParseStatement($"var {listName} = {node.Expression};");
            return SyntaxFactory.Block(listDeclaration, forStatement)
                .WithLeadingTrivia(node.GetLeadingTrivia())
                .WithTrailingTrivia(node.GetTrailingTrivia());
        }

        private bool TryGetIndexableType(ExpressionSyntax expression, out bool isArray)
        {
            isArray = false;
            ITypeSymbol? type = _semanticModel.GetTypeInfo(expression).Type;
            if (type is IArrayTypeSymbol)
            {
                isArray = true;
                return true;
            }

            if (type is not INamedTypeSymbol named)
            {
                return false;
            }

            string namespaceName = named.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            if (named.SpecialType == SpecialType.System_String)
            {
                isArray = true;
                return true;
            }

            if (namespaceName != "System.Collections.Generic")
            {
                return false;
            }

            return named.MetadataName is "List`1" or "IList`1" or "IReadOnlyList`1";
        }
    }
}
