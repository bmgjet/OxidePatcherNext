using Mono.Cecil;
using Mono.Cecil.Cil;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Oxide.Patcher.Patching
{
    internal static class CoreLibReferenceNormalizer
    {
        private static readonly HashSet<string> PrimitiveTypes = new(StringComparer.Ordinal)
        {
            "System.Boolean",
            "System.Byte",
            "System.SByte",
            "System.Char",
            "System.Int16",
            "System.UInt16",
            "System.Int32",
            "System.UInt32",
            "System.Int64",
            "System.UInt64",
            "System.Single",
            "System.Double",
            "System.String",
            "System.Object",
            "System.IntPtr",
            "System.UIntPtr",
            "System.TypedReference",
            "System.Void"
        };

        public static void Normalize(AssemblyDefinition assembly)
        {
            ModuleDefinition module = assembly.MainModule;
            AssemblyNameReference corelib = module.AssemblyReferences.FirstOrDefault(reference =>
                string.Equals(reference.Name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase));

            if (corelib == null)
            {
                return;
            }

            AssemblyNameReference runtime = module.AssemblyReferences.FirstOrDefault(reference =>
                string.Equals(reference.Name, "System.Runtime", StringComparison.OrdinalIgnoreCase));

            if (runtime == null)
            {
                runtime = new AssemblyNameReference("System.Runtime", new Version(0, 0, 0, 0));
                module.AssemblyReferences.Add(runtime);
            }

            TypeReference Remap(TypeReference type)
            {
                if (type == null || type is TypeSpecification || !PrimitiveTypes.Contains(type.FullName))
                {
                    return type;
                }

                if (type.Scope is not AssemblyNameReference scope ||
                    !string.Equals(scope.Name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase))
                {
                    return type;
                }

                TypeReference existing = module.GetTypeReferences().FirstOrDefault(reference =>
                    reference.FullName == type.FullName &&
                    reference.Scope is AssemblyNameReference referenceScope &&
                    string.Equals(referenceScope.Name, "System.Runtime", StringComparison.OrdinalIgnoreCase));

                return existing ?? new TypeReference("System", type.Name, module, runtime);
            }

            foreach (TypeDefinition type in module.GetTypes())
            {
                foreach (FieldDefinition field in type.Fields)
                {
                    field.FieldType = Remap(field.FieldType);
                }

                foreach (PropertyDefinition property in type.Properties)
                {
                    property.PropertyType = Remap(property.PropertyType);
                }

                foreach (MethodDefinition method in type.Methods)
                {
                    method.ReturnType = Remap(method.ReturnType);

                    foreach (ParameterDefinition parameter in method.Parameters)
                    {
                        parameter.ParameterType = Remap(parameter.ParameterType);
                    }

                    if (!method.HasBody)
                    {
                        continue;
                    }

                    foreach (VariableDefinition variable in method.Body.Variables)
                    {
                        variable.VariableType = Remap(variable.VariableType);
                    }

                    foreach (ExceptionHandler handler in method.Body.ExceptionHandlers)
                    {
                        if (handler.CatchType != null)
                        {
                            handler.CatchType = Remap(handler.CatchType);
                        }
                    }

                    foreach (Instruction instruction in method.Body.Instructions)
                    {
                        if (instruction.Operand is TypeReference typeReference)
                        {
                            instruction.Operand = Remap(typeReference);
                        }
                    }
                }
            }

            bool corelibStillReferenced = module.GetTypeReferences().Any(reference =>
                reference.Scope is AssemblyNameReference scope &&
                string.Equals(scope.Name, "System.Private.CoreLib", StringComparison.OrdinalIgnoreCase));

            if (!corelibStillReferenced)
            {
                module.AssemblyReferences.Remove(corelib);
            }
        }
    }
}
