using System.IO;
using System.Linq;
using Mono.Cecil;
using Oxide.Patcher.Patching.OxideDefinitions;

namespace Oxide.Patcher.Fields;

/// <summary>
/// Represents a field injected into an existing type.
/// </summary>
public class Field
{
    public string Name { get; set; } = string.Empty;

    public string AssemblyName { get; set; } = string.Empty;

    public string TypeName { get; set; } = string.Empty;

    /// <summary>The type of the field to add, in the form Assembly|TypeFullName.</summary>
    public string FieldType { get; set; } = string.Empty;

    public bool Flagged { get; set; }

    public string? FlagReason { get; set; }

    public Field()
    {
    }

    public Field(TypeDefinition type, string assembly)
    {
        Name = "NewField";
        TypeName = type.FullName;
        FieldType = string.Empty;
        AssemblyName = assembly;
    }

    private void ShowMessage(string message, string header, Patching.Patcher? patcher = null)
    {
        if (patcher != null)
        {
            patcher.Log(message);
        }
        else
        {
            PatcherContext.ReportError(message, header);
        }
    }

    internal bool IsValid(Project project, bool warn = false, bool skipOriginal = false)
    {
        string directory = project.TargetDirectory;
        string assemblyName = Path.GetFileNameWithoutExtension(AssemblyName);
        if (!skipOriginal)
        {
            assemblyName += "_Original";
        }

        string targetAssemblyFile = Path.Combine(directory, $"{assemblyName}.dll");
        if (!File.Exists(targetAssemblyFile))
        {
            // Fall back to the current assembly when the original has not been created yet.
            targetAssemblyFile = Path.Combine(directory, AssemblyName);
        }

        AssemblyDefinition targetAssembly;
        try
        {
            targetAssembly = AssemblyDefinition.ReadAssembly(new MemoryStream(File.ReadAllBytes(targetAssemblyFile)));
        }
        catch
        {
            if (warn)
            {
                ShowMessage($"The assembly '{AssemblyName}' could not be read to validate field '{Name}'.", "Target assembly missing");
            }

            return false;
        }

        TypeDefinition? target = targetAssembly.MainModule.GetType(TypeName);
        if (target == null)
        {
            if (warn)
            {
                ShowMessage($"The type '{TypeName}' in '{AssemblyName}' to add the field '{Name}' into could not be found!", "Target type missing");
            }

            return false;
        }

        if (target.Fields.Any(x => x.Name == Name))
        {
            if (warn)
            {
                ShowMessage($"A field with the name '{Name}' already exists in the targetted class!", "Duplicate name");
            }

            return false;
        }

        Manifest? manifest = project.GetManifest(AssemblyName);
        if (manifest != null)
        {
            foreach (Field field in manifest.Fields)
            {
                if (field == this || field.Name != Name)
                {
                    continue;
                }

                if (warn)
                {
                    ShowMessage($"A field with the name '{Name}' is already being added to the targetted class!", "Duplicate name");
                }

                return false;
            }
        }

        if (string.IsNullOrEmpty(FieldType))
        {
            return true;
        }

        if (!OxideDefinitions.TryParseType(FieldType, out _, out string error))
        {
            if (warn)
            {
                ShowMessage($"Couldn't resolve the field type: {error}", "Error resolving field type");
            }

            return false;
        }

        return true;
    }
}
