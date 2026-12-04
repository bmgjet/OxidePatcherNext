using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Mono.Cecil;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Patcher.Common;
using Oxide.Patcher.Fields;
using Oxide.Patcher.Hooks;
using Oxide.Patcher.Modifiers;
using Oxide.Patcher.Ui;

namespace Oxide.Patcher.Mcp;

internal sealed class McpServer : IDisposable
{
    private const string ProtocolVersion = "2024-11-05";
    private readonly PatcherSession _session = new();
    private readonly TextReader _input;
    private readonly TextWriter _output;

    private McpServer(Stream input, Stream output)
    {
        _input = new StreamReader(input, new UTF8Encoding(false));
        _output = new StreamWriter(output, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public static int Run()
    {
        using McpServer server = new(Console.OpenStandardInput(), Console.OpenStandardOutput());
        return server.Loop();
    }

    private int Loop()
    {
        string? line;
        while ((line = _input.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JToken? id = null;
            try
            {
                JObject request = JObject.Parse(line);
                id = request["id"];
                string? method = request.Value<string>("method");
                if (string.IsNullOrWhiteSpace(method))
                {
                    if (id != null)
                    {
                        SendError(id, -32600, "Invalid request.");
                    }

                    continue;
                }

                if (method == "notifications/initialized" || method == "notifications/cancelled")
                {
                    continue;
                }

                JToken? result = method switch
                {
                    "initialize" => HandleInitialize(request),
                    "ping" => new JObject(),
                    "tools/list" => new JObject { ["tools"] = BuildTools() },
                    "tools/call" => HandleToolCall(request),
                    _ => null
                };

                if (result == null)
                {
                    if (id != null)
                    {
                        SendError(id, -32601, $"Method not found: {method}");
                    }

                    continue;
                }

                if (id != null)
                {
                    SendResult(id, result);
                }
            }
            catch (JsonException ex)
            {
                SendError(id, -32700, ex.Message);
            }
            catch (Exception ex)
            {
                SendError(id, -32603, ex.Message);
            }
        }

        return 0;
    }

    private static JObject HandleInitialize(JObject request)
    {
        string? clientVersion = request["params"]?["protocolVersion"]?.Value<string>();
        return new JObject
        {
            ["protocolVersion"] = string.IsNullOrWhiteSpace(clientVersion) ? ProtocolVersion : ProtocolVersion,
            ["capabilities"] = new JObject
            {
                ["tools"] = new JObject()
            },
            ["serverInfo"] = new JObject
            {
                ["name"] = "oxide-patcher",
                ["version"] = "3.0.0"
            },
            ["instructions"] = "Oxide Patcher MCP server. Open a project first, then inspect hooks/modifiers/fields, verify, patch, or generate docs."
        };
    }

    private JObject HandleToolCall(JObject request)
    {
        string name = request["params"]?["name"]?.Value<string>() ?? string.Empty;
        JObject args = request["params"]?["arguments"] as JObject ?? new JObject();

        try
        {
            JToken result = CallTool(name, args);
            string text = result.Type == JTokenType.String
                ? result.Value<string>() ?? string.Empty
                : result.ToString(Formatting.Indented);

            return new JObject
            {
                ["content"] = new JArray
                {
                    new JObject
                    {
                        ["type"] = "text",
                        ["text"] = text
                    }
                },
                ["isError"] = false
            };
        }
        catch (Exception ex)
        {
            return new JObject
            {
                ["content"] = new JArray
                {
                    new JObject
                    {
                        ["type"] = "text",
                        ["text"] = ex.Message
                    }
                },
                ["isError"] = true
            };
        }
    }

    private JToken CallTool(string name, JObject args)
    {
        return name switch
        {
            "open_project" => OpenProject(args),
            "project_summary" => BuildSummary(),
            "change_server_folder" => ChangeServerFolder(args),
            "list_hooks" => ListHooks(args),
            "list_modifiers" => ListModifiers(args),
            "list_fields" => ListFields(args),
            "list_flagged" => ListFlagged(),
            "get_hook" => GetHook(args),
            "get_modifier" => GetModifier(args),
            "get_field" => GetField(args),
            "flag_item" => FlagItem(args),
            "verify_project" => VerifyProject(),
            "patch_project" => PatchProject(),
            "generate_docs" => GenerateDocs(args),
            "search_methods" => SearchMethods(args),
            "get_method_il" => GetMethodIL(args),
            _ => throw new InvalidOperationException($"Unknown tool: {name}")
        };
    }

    private JObject OpenProject(JObject args)
    {
        string path = RequiredString(args, "project_path");
        string? serverFolder = args.Value<string>("server_folder");
        _session.Load(path, serverFolder);
        return BuildSummary();
    }

    private JObject BuildSummary()
    {
        Project project = RequireProject();
        int hooks = project.AllHooks().Count();
        int modifiers = project.AllModifiers().Count();
        int fields = project.AllFields().Count();
        int flagged = project.AllHooks().Count(h => h.Flagged) +
                      project.AllModifiers().Count(m => m.Flagged) +
                      project.AllFields().Count(f => f.Flagged);

        return new JObject
        {
            ["name"] = project.Name,
            ["project_path"] = _session.ProjectPath,
            ["server_folder"] = project.TargetDirectory,
            ["server_folder_missing"] = _session.Loader == null,
            ["assemblies"] = project.Manifests.Count,
            ["hooks"] = hooks,
            ["modifiers"] = modifiers,
            ["fields"] = fields,
            ["flagged"] = flagged,
            ["last_verification"] = VerificationToJson(_session.LastVerification)
        };
    }

    private JObject ChangeServerFolder(JObject args)
    {
        RequireProject();
        string path = RequiredString(args, "path");
        VerificationResult result = _session.ChangeServerFolder(path);
        JObject summary = BuildSummary();
        summary["verification"] = VerificationToJson(result);
        return summary;
    }

    private JObject ListHooks(JObject args)
    {
        Project project = RequireProject();
        string query = args.Value<string>("query") ?? string.Empty;
        bool flaggedOnly = args.Value<bool?>("flagged_only") ?? false;
        int limit = Clamp(args.Value<int?>("limit") ?? 100, 1, 500);
        int offset = Math.Max(0, args.Value<int?>("offset") ?? 0);

        List<Hook> matching = project.AllHooks()
            .Where(h => (!flaggedOnly || h.Flagged) && MatchesHook(h, query))
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new JObject
        {
            ["total"] = matching.Count,
            ["offset"] = offset,
            ["limit"] = limit,
            ["items"] = new JArray(matching.Skip(offset).Take(limit).Select(HookToJson))
        };
    }

    private JObject ListModifiers(JObject args)
    {
        Project project = RequireProject();
        string query = args.Value<string>("query") ?? string.Empty;
        bool flaggedOnly = args.Value<bool?>("flagged_only") ?? false;
        int limit = Clamp(args.Value<int?>("limit") ?? 100, 1, 500);
        int offset = Math.Max(0, args.Value<int?>("offset") ?? 0);

        List<Modifier> matching = project.AllModifiers()
            .Where(m => (!flaggedOnly || m.Flagged) && Matches(m.Name, query))
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new JObject
        {
            ["total"] = matching.Count,
            ["offset"] = offset,
            ["limit"] = limit,
            ["items"] = new JArray(matching.Skip(offset).Take(limit).Select(ModifierToJson))
        };
    }

    private JObject ListFields(JObject args)
    {
        Project project = RequireProject();
        string query = args.Value<string>("query") ?? string.Empty;
        bool flaggedOnly = args.Value<bool?>("flagged_only") ?? false;
        int limit = Clamp(args.Value<int?>("limit") ?? 100, 1, 500);
        int offset = Math.Max(0, args.Value<int?>("offset") ?? 0);

        List<Field> matching = project.AllFields()
            .Where(f => (!flaggedOnly || f.Flagged) && Matches($"{f.TypeName}::{f.Name}", query))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new JObject
        {
            ["total"] = matching.Count,
            ["offset"] = offset,
            ["limit"] = limit,
            ["items"] = new JArray(matching.Skip(offset).Take(limit).Select(FieldToJson))
        };
    }

    private JObject ListFlagged()
    {
        Project project = RequireProject();
        JArray items = new();

        foreach (Hook hook in project.AllHooks().Where(h => h.Flagged).OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase))
        {
            JObject item = HookToJson(hook);
            item["kind"] = "hook";
            items.Add(item);
        }

        foreach (Modifier modifier in project.AllModifiers().Where(m => m.Flagged).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            JObject item = ModifierToJson(modifier);
            item["kind"] = "modifier";
            items.Add(item);
        }

        foreach (Field field in project.AllFields().Where(f => f.Flagged).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            JObject item = FieldToJson(field);
            item["kind"] = "field";
            items.Add(item);
        }

        return new JObject
        {
            ["count"] = items.Count,
            ["items"] = items
        };
    }

    private JObject GetHook(JObject args)
    {
        Project project = RequireProject();
        string name = RequiredString(args, "name");
        Hook? hook = project.AllHooks().FirstOrDefault(h =>
            string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(h.HookName, name, StringComparison.OrdinalIgnoreCase));

        if (hook == null)
        {
            throw new InvalidOperationException($"Hook '{name}' was not found.");
        }

        JObject result = HookToJson(hook);
        bool includeIl = args.Value<bool?>("include_il") ?? false;
        if (includeIl && _session.Loader != null)
        {
            MethodDefinition? method = _session.Loader.GetMethod(hook.AssemblyName, hook.TypeName, hook.Signature);
            result["il"] = method == null ? null : Decompiler.DecompileToIL(method.Body);
        }

        return result;
    }

    private JObject GetModifier(JObject args)
    {
        Project project = RequireProject();
        string name = RequiredString(args, "name");
        Modifier? modifier = project.AllModifiers().FirstOrDefault(m =>
            string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

        if (modifier == null)
        {
            throw new InvalidOperationException($"Modifier '{name}' was not found.");
        }

        return ModifierToJson(modifier);
    }

    private JObject GetField(JObject args)
    {
        Project project = RequireProject();
        string name = RequiredString(args, "name");
        Field? field = project.AllFields().FirstOrDefault(f =>
            string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals($"{f.TypeName}::{f.Name}", name, StringComparison.OrdinalIgnoreCase));

        if (field == null)
        {
            throw new InvalidOperationException($"Field '{name}' was not found.");
        }

        return FieldToJson(field);
    }

    private JObject FlagItem(JObject args)
    {
        Project project = RequireProject();
        string kind = RequiredString(args, "kind").ToLowerInvariant();
        string name = RequiredString(args, "name");
        bool flagged = args.Value<bool?>("flagged") ?? true;
        string? reason = args.Value<string>("reason");
        if (flagged && string.IsNullOrWhiteSpace(reason))
        {
            reason = "Flagged via MCP.";
        }

        switch (kind)
        {
            case "hook":
            {
                Hook? hook = project.AllHooks().FirstOrDefault(h =>
                    string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(h.HookName, name, StringComparison.OrdinalIgnoreCase));

                if (hook == null)
                {
                    throw new InvalidOperationException($"Hook '{name}' was not found.");
                }

                hook.Flagged = flagged;
                hook.FlagReason = flagged ? reason : null;
                _session.Save();
                return HookToJson(hook);
            }

            case "modifier":
            {
                Modifier? modifier = project.AllModifiers().FirstOrDefault(m =>
                    string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

                if (modifier == null)
                {
                    throw new InvalidOperationException($"Modifier '{name}' was not found.");
                }

                modifier.Flagged = flagged;
                modifier.FlagReason = flagged ? reason : null;
                _session.Save();
                return ModifierToJson(modifier);
            }

            case "field":
            {
                Field? field = project.AllFields().FirstOrDefault(f =>
                    string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals($"{f.TypeName}::{f.Name}", name, StringComparison.OrdinalIgnoreCase));

                if (field == null)
                {
                    throw new InvalidOperationException($"Field '{name}' was not found.");
                }

                field.Flagged = flagged;
                field.FlagReason = flagged ? reason : null;
                _session.Save();
                return FieldToJson(field);
            }

            default:
                throw new InvalidOperationException("kind must be hook, modifier, or field.");
        }
    }

    private JObject VerifyProject()
    {
        RequireLoader();
        VerificationResult result = _session.Verify();
        return VerificationToJson(result);
    }

    private JObject PatchProject()
    {
        RequireLoader();
        PatchResult result = _session.PatchAsync(_ => { }, null, CancellationToken.None).GetAwaiter().GetResult();
        return new JObject
        {
            ["success"] = result.Success,
            ["failed_hooks"] = result.FailedHooks,
            ["error"] = result.Error,
            ["log"] = new JArray(result.Log)
        };
    }

    private JObject GenerateDocs(JObject args)
    {
        RequireLoader();
        string outputPath = RequiredString(args, "output_path");
        _session.GenerateDocsAsync(outputPath, _ => { }, null, CancellationToken.None).GetAwaiter().GetResult();
        return new JObject
        {
            ["output_path"] = outputPath,
            ["success"] = true
        };
    }

    private JObject SearchMethods(JObject args)
    {
        RequireLoader();
        string query = RequiredString(args, "query");
        string? assemblyFilter = args.Value<string>("assembly");
        int limit = Clamp(args.Value<int?>("limit") ?? 50, 1, 200);
        JArray results = new();

        foreach ((Manifest manifest, TypeDefinition type) in _session.EnumerateTypes())
        {
            if (!string.IsNullOrWhiteSpace(assemblyFilter) &&
                !string.Equals(manifest.AssemblyName, assemblyFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (MethodDefinition method in type.Methods)
            {
                if (!method.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !type.FullName.Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                results.Add(new JObject
                {
                    ["assembly"] = manifest.AssemblyName,
                    ["type"] = type.FullName,
                    ["method"] = method.Name,
                    ["signature"] = Utility.GetMethodSignature(method).ToString(),
                    ["has_body"] = method.HasBody,
                    ["is_static"] = method.IsStatic
                });

                if (results.Count >= limit)
                {
                    return new JObject
                    {
                        ["query"] = query,
                        ["count"] = results.Count,
                        ["truncated"] = true,
                        ["results"] = results
                    };
                }
            }
        }

        return new JObject
        {
            ["query"] = query,
            ["count"] = results.Count,
            ["truncated"] = false,
            ["results"] = results
        };
    }

    private JObject GetMethodIL(JObject args)
    {
        AssemblyLoader loader = RequireLoader();
        string assembly = RequiredString(args, "assembly");
        string typeName = RequiredString(args, "type_name");
        string methodName = RequiredString(args, "method_name");
        string? signature = args.Value<string>("signature");
        bool includeSource = args.Value<bool?>("include_source") ?? false;

        TypeDefinition? type = loader.GetType(assembly, typeName);
        if (type == null)
        {
            throw new InvalidOperationException($"Type '{typeName}' was not found in {assembly}.");
        }

        MethodDefinition? method = type.Methods.FirstOrDefault(m =>
            string.Equals(m.Name, methodName, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(signature) ||
             string.Equals(Utility.GetMethodSignature(m).ToString(), signature, StringComparison.Ordinal)));

        if (method == null)
        {
            throw new InvalidOperationException($"Method '{methodName}' was not found in {typeName}.");
        }

        JObject result = new()
        {
            ["assembly"] = assembly,
            ["type"] = typeName,
            ["method"] = method.Name,
            ["signature"] = Utility.GetMethodSignature(method).ToString(),
            ["il"] = Decompiler.DecompileToIL(method.Body)
        };

        if (includeSource)
        {
            result["source"] = Decompiler.GetSourceCode(method).GetAwaiter().GetResult();
        }

        return result;
    }

    private Project RequireProject()
    {
        return _session.Project ?? throw new InvalidOperationException("No project is open. Call open_project first.");
    }

    private AssemblyLoader RequireLoader()
    {
        RequireProject();
        return _session.Loader ?? throw new InvalidOperationException("The project server folder is missing. Call change_server_folder first.");
    }

    private static JObject HookToJson(Hook hook)
    {
        return new JObject
        {
            ["name"] = hook.Name,
            ["hook_name"] = hook.HookName,
            ["hook_type"] = hook.HookTypeName,
            ["assembly"] = hook.AssemblyName,
            ["type"] = hook.TypeName,
            ["signature"] = hook.Signature?.ToString(),
            ["category"] = hook.HookCategory,
            ["base_hook"] = hook.BaseHookName,
            ["flagged"] = hook.Flagged,
            ["flag_reason"] = hook.FlagReason
        };
    }

    private static JObject ModifierToJson(Modifier modifier)
    {
        return new JObject
        {
            ["name"] = modifier.Name,
            ["modifier_type"] = modifier.Type.ToString(),
            ["assembly"] = modifier.AssemblyName,
            ["type"] = modifier.TypeName,
            ["signature"] = modifier.Signature?.ToString(),
            ["exposure"] = new JArray(modifier.TargetExposure.Select(e => e.ToString())),
            ["flagged"] = modifier.Flagged,
            ["flag_reason"] = modifier.FlagReason
        };
    }

    private static JObject FieldToJson(Field field)
    {
        return new JObject
        {
            ["name"] = field.Name,
            ["full_name"] = $"{field.TypeName}::{field.Name}",
            ["assembly"] = field.AssemblyName,
            ["type"] = field.TypeName,
            ["field_type"] = field.FieldType,
            ["flagged"] = field.Flagged,
            ["flag_reason"] = field.FlagReason
        };
    }

    private static JObject? VerificationToJson(VerificationResult? result)
    {
        if (result == null)
        {
            return null;
        }

        return new JObject
        {
            ["has_changes"] = result.HasChanges,
            ["missing_assemblies"] = result.MissingAssemblies,
            ["missing_methods"] = result.MissingMethods,
            ["changed_methods"] = result.ChangedMethods,
            ["changed_fields"] = result.ChangedFields,
            ["changed_modifier_methods"] = result.ChangedModifierMethods,
            ["changed_properties"] = result.ChangedProperties,
            ["changed_added_fields"] = result.ChangedAddedFields,
            ["messages"] = new JArray(result.Messages())
        };
    }

    private static bool MatchesHook(Hook hook, string query)
    {
        return Matches(hook.Name, query) ||
               Matches(hook.HookName, query) ||
               Matches(hook.TypeName, query) ||
               Matches(hook.AssemblyName, query) ||
               Matches(hook.HookCategory, query);
    }

    private static bool Matches(string? value, string query) =>
        string.IsNullOrWhiteSpace(query) || (value?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);

    private static string RequiredString(JObject args, string key)
    {
        string? value = args.Value<string>(key);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException($"Missing required argument '{key}'.");
        }

        return value;
    }

    private static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));

    private void SendResult(JToken id, JToken result)
    {
        Send(new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result
        });
    }

    private void SendError(JToken? id, int code, string message)
    {
        Send(new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JObject
            {
                ["code"] = code,
                ["message"] = message
            }
        });
    }

    private void Send(JObject message)
    {
        _output.WriteLine(message.ToString(Formatting.None));
        _output.Flush();
    }

    public void Dispose()
    {
        _session.Dispose();
        _input.Dispose();
        _output.Dispose();
    }

    private static JArray BuildTools()
    {
        return new JArray
        {
            Tool(
                "open_project",
                "Open an Oxide .opj project. Optionally override the server managed folder.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["project_path"] = StringProperty("Path to the .opj file."),
                        ["server_folder"] = StringProperty("Optional server folder containing the managed assemblies.")
                    },
                    "project_path")),
            Tool(
                "project_summary",
                "Return project name, target folder, counts and verification state.",
                Schema(new Dictionary<string, JObject>())),
            Tool(
                "change_server_folder",
                "Change the project server folder and re-verify the project.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["path"] = StringProperty("Folder containing Assembly-CSharp.dll or the Managed folder.")
                    },
                    "path")),
            Tool(
                "list_hooks",
                "List project hooks, optionally filtered or flagged-only.",
                ListSchema()),
            Tool(
                "list_modifiers",
                "List project modifiers, optionally filtered or flagged-only.",
                ListSchema()),
            Tool(
                "list_fields",
                "List injected fields, optionally filtered or flagged-only.",
                ListSchema()),
            Tool(
                "list_flagged",
                "List every flagged hook, modifier and field with its reason.",
                Schema(new Dictionary<string, JObject>())),
            Tool(
                "get_hook",
                "Get one hook by name or hook name, optionally including target IL.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["name"] = StringProperty("Hook name or Oxide hook name."),
                        ["include_il"] = BoolProperty("Include the target method IL.")
                    },
                    "name")),
            Tool(
                "get_modifier",
                "Get one modifier by name.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["name"] = StringProperty("Modifier name.")
                    },
                    "name")),
            Tool(
                "get_field",
                "Get one injected field by name.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["name"] = StringProperty("Field name or Type::Field.")
                    },
                    "name")),
            Tool(
                "flag_item",
                "Flag or unflag a hook, modifier or field.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["kind"] = EnumProperty("Item kind.", "hook", "modifier", "field"),
                        ["name"] = StringProperty("Item name."),
                        ["flagged"] = BoolProperty("True to flag, false to unflag."),
                        ["reason"] = StringProperty("Optional flag reason.")
                    },
                    "kind", "name", "flagged")),
            Tool(
                "verify_project",
                "Verify hooks, modifiers and fields against the current server assemblies.",
                Schema(new Dictionary<string, JObject>())),
            Tool(
                "patch_project",
                "Apply the project patch to the server assemblies.",
                Schema(new Dictionary<string, JObject>())),
            Tool(
                "generate_docs",
                "Generate an Oxide docs.json file for the project.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["output_path"] = StringProperty("Output docs.json path.")
                    },
                    "output_path")),
            Tool(
                "search_methods",
                "Search loaded assemblies for methods by name or type name.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["query"] = StringProperty("Method name or type name fragment."),
                        ["assembly"] = StringProperty("Optional assembly file name."),
                        ["limit"] = IntProperty("Maximum results, 1-200.", 50)
                    },
                    "query")),
            Tool(
                "get_method_il",
                "Get IL and optionally decompiled C# for a method.",
                Schema(
                    new Dictionary<string, JObject>
                    {
                        ["assembly"] = StringProperty("Assembly file name."),
                        ["type_name"] = StringProperty("Fully qualified type name."),
                        ["method_name"] = StringProperty("Method name."),
                        ["signature"] = StringProperty("Optional exact method signature."),
                        ["include_source"] = BoolProperty("Include decompiled C# source.")
                    },
                    "assembly", "type_name", "method_name"))
        };
    }

    private static JObject Tool(string name, string description, JObject schema)
    {
        return new JObject
        {
            ["name"] = name,
            ["description"] = description,
            ["inputSchema"] = schema
        };
    }

    private static JObject Schema(Dictionary<string, JObject> properties, params string[] required)
    {
        JObject schema = new()
        {
            ["type"] = "object",
            ["properties"] = new JObject(properties.Select(p => new JProperty(p.Key, p.Value)))
        };

        if (required.Length > 0)
        {
            schema["required"] = new JArray(required);
        }

        return schema;
    }

    private static JObject ListSchema()
    {
        return Schema(
            new Dictionary<string, JObject>
            {
                ["query"] = StringProperty("Optional name, type or assembly filter."),
                ["flagged_only"] = BoolProperty("Only return flagged items."),
                ["limit"] = IntProperty("Maximum results, 1-500.", 100),
                ["offset"] = IntProperty("Result offset.", 0)
            });
    }

    private static JObject StringProperty(string description)
    {
        return new JObject
        {
            ["type"] = "string",
            ["description"] = description
        };
    }

    private static JObject BoolProperty(string description)
    {
        return new JObject
        {
            ["type"] = "boolean",
            ["description"] = description
        };
    }

    private static JObject IntProperty(string description, int defaultValue)
    {
        return new JObject
        {
            ["type"] = "integer",
            ["description"] = description,
            ["default"] = defaultValue
        };
    }

    private static JObject EnumProperty(string description, params string[] values)
    {
        return new JObject
        {
            ["type"] = "string",
            ["description"] = description,
            ["enum"] = new JArray(values)
        };
    }
}
