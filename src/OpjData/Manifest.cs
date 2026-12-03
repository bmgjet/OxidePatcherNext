using System.Collections.Generic;
using Newtonsoft.Json;
using Oxide.Patcher.Common.JsonHelpers;
using Oxide.Patcher.Fields;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Modifiers;

namespace Oxide.Patcher;

/// <summary>
/// A set of changes to make to an assembly.
/// </summary>
public class Manifest
{
    /// <summary>The file name of the assembly in the target directory.</summary>
    public string AssemblyName { get; set; } = string.Empty;

    [JsonConverter(typeof(HooksListConverter))]
    public List<Hook> Hooks { get; set; } = new();

    public List<Modifier> Modifiers { get; set; } = new();

    public List<Field> Fields { get; set; } = new();
}
