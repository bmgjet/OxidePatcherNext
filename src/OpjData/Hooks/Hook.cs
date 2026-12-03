using System;
using System.Reflection;
using Mono.Cecil;
using Newtonsoft.Json;
using Oxide.Patcher.Common.JsonHelpers;
using Oxide.Patcher.Patching;

namespace Oxide.Patcher.Hooks
{
    /// <summary>
    /// Represents a hook that is applied to a single method and calls an Oxide hook.
    /// </summary>
    [JsonConverter(typeof(HookConverter))]
    public abstract class Hook
    {
        /// <summary>
        /// Gets a human friendly type name for this hook.
        /// </summary>
        public string HookTypeName => GetType().GetCustomAttribute<HookType>()?.Name ?? GetType().Name;

        /// <summary>
        /// Gets or sets a name for this hook.
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the name of the Oxide hook to call.
        /// </summary>
        public string HookName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the description of the Oxide hook to call.
        /// </summary>
        public string? HookDescription { get; set; }

        /// <summary>
        /// Gets or sets the name of the assembly in which the target type resides.
        /// </summary>
        public string AssemblyName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets the fully qualified name for the type in which the target method resides.
        /// </summary>
        public string TypeName { get; set; } = string.Empty;

        /// <summary>
        /// Gets or sets if this hook has been flagged.
        /// </summary>
        public bool Flagged { get; set; }

        /// <summary>
        /// Gets or sets a short human readable reason this hook was flagged, if known.
        /// </summary>
        public string? FlagReason { get; set; }

        /// <summary>
        /// Gets or sets the target method signature.
        /// </summary>
        public MethodSignature Signature { get; set; } = null!;

        /// <summary>
        /// Gets or sets the MSIL hash of the target method.
        /// </summary>
        public string? MSILHash { get; set; }

        /// <summary>
        /// Gets or sets the base hook name.
        /// </summary>
        public string? BaseHookName { get; set; }

        /// <summary>
        /// Gets or sets the hook category.
        /// </summary>
        public string? HookCategory { get; set; }

        /// <summary>
        /// Gets or sets the base hook.
        /// </summary>
        [JsonIgnore]
        public Hook? BaseHook { get; set; }

        /// <summary>
        /// Gets or sets the hook cloned from this one.
        /// </summary>
        [JsonIgnore]
        public Hook? ChildHook { get; set; }

        protected void ShowMessage(string message, string header, Patching.Patcher? patcher)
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

        /// <summary>
        /// Prepares this hook for patching, ensuring all base hooks are patched first.
        /// </summary>
        public bool PreparePatch(MethodDefinition original, ILWeaver weaver, Patching.Patcher? patcher = null)
        {
            if (BaseHook != null)
            {
                return BaseHook.PreparePatch(original, weaver, patcher) && BaseHook.ApplyPatch(original, weaver, patcher);
            }

            return true;
        }

        /// <summary>
        /// Patches this hook into the target weaver.
        /// </summary>
        public abstract bool ApplyPatch(MethodDefinition original, ILWeaver weaver, Patching.Patcher? patcher = null);

        /// <summary>
        /// The hook implementations supported by the patcher.
        /// </summary>
        public static readonly Type[] HookTypes =
        {
            typeof(Simple),
            typeof(Modify),
            typeof(InitOxide)
        };

        /// <summary>
        /// The default hook implementation.
        /// </summary>
        public static readonly Type DefaultHookType = typeof(Simple);

        /// <summary>
        /// Gets a hook type by name.
        /// </summary>
        public static Type? GetHookType(string name)
        {
            foreach (Type type in HookTypes)
            {
                if (type.Name == name)
                {
                    return type;
                }
            }

            return null;
        }
    }
}
