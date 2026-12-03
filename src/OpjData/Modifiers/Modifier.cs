using System.Linq;
using Mono.Cecil;
using Oxide.Patcher.Common;

namespace Oxide.Patcher.Modifiers;

/// <summary>
/// Represents an access-modifier change applied to a field, method, property or type.
/// </summary>
public class Modifier
{
    public string Name { get; set; } = string.Empty;

    public string AssemblyName { get; set; } = string.Empty;

    public string TypeName { get; set; } = string.Empty;

    public ModifierType Type { get; set; }

    public Exposure[] TargetExposure { get; set; } = System.Array.Empty<Exposure>();

    public bool Flagged { get; set; }

    public string? FlagReason { get; set; }

    public ModifierSignature Signature { get; set; } = null!;

    public string MSILHash { get; set; } = string.Empty;

    public Modifier()
    {
    }

    private Modifier(MemberReference memberRef, string assemblyName, string typeName)
    {
        Name = $"{memberRef.DeclaringType}::{memberRef.Name}";
        TypeName = typeName;
        AssemblyName = assemblyName;
        Signature = Utility.GetModifierSignature(memberRef);
        TargetExposure = Signature.Exposure;
    }

    public Modifier(FieldDefinition field, string assembly) : this(field, assembly, field.DeclaringType.FullName)
    {
        Type = ModifierType.Field;

        if (field.IsStatic)
        {
            AddStaticExposure();
        }
    }

    public Modifier(MethodDefinition method, string assembly) : this(method, assembly, method.DeclaringType.FullName)
    {
        Type = ModifierType.Method;

        if (method.IsStatic)
        {
            AddStaticExposure();
        }

        if (method.HasBody)
        {
            MSILHash = new Patching.ILWeaver(method.Body).Hash;
        }
    }

    public Modifier(PropertyDefinition property, string assembly) : this(property, assembly, property.DeclaringType.FullName)
    {
        Type = ModifierType.Property;

        if (property.GetMethod?.IsStatic != false && (property.SetMethod == null || property.SetMethod.IsStatic))
        {
            AddStaticExposure();
        }
    }

    public Modifier(TypeDefinition type, string assembly) : this(type, assembly, type.FullName)
    {
        Name = type.FullName;
        Type = ModifierType.Type;

        if (type.IsAbstract && type.IsSealed)
        {
            AddStaticExposure();
        }
    }

    private void AddStaticExposure()
    {
        Exposure[] exposures = new Exposure[TargetExposure.Length + 1];
        exposures[TargetExposure.Length] = Exposure.Static;

        for (int i = 0; i < TargetExposure.Length; i++)
        {
            exposures[i] = TargetExposure[i];
        }

        TargetExposure = exposures;
    }

    public bool HasTargetExposure(Exposure exposure) => TargetExposure.Contains(exposure);
}
