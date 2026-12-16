using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.AiMcpStudio.Core;

/// <summary>
/// Compact MCP server over Streamable HTTP / JSON-RPC 2.0 exposing exactly 6 grouped tools.
/// </summary>
public sealed class McpServer
{
    private readonly IActionHost _actionHost;
    private readonly SecurityPolicy _policy;
    private readonly AuditLogService _auditLog;
    private readonly Func<long> _uptimeProvider;

    public McpServer(
        IActionHost actionHost,
        SecurityPolicy policy,
        AuditLogService auditLog,
        Func<long>? uptimeProvider = null)
    {
        _actionHost = actionHost ?? throw new ArgumentNullException(nameof(actionHost));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
        _uptimeProvider = uptimeProvider ?? (() => 0L);
    }

    public static JsonArray BuildToolDefinitions()
    {
        return new JsonArray
        {
            new JsonObject
            {
                ["name"] = "toolbox_info",
                ["description"] = "Get WinUI Toolbox AI & Automation Studio server info, permission mode, and counts.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject(),
                    ["additionalProperties"] = false
                }
            },
            new JsonObject
            {
                ["name"] = "toolbox_list_actions",
                ["description"] = "List registered WinUI Toolbox commands/actions with optional filter and paging.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["filter"] = new JsonObject { ["type"] = "string", ["description"] = "Case-insensitive substring filter on id, title, or category." },
                        ["page"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["default"] = 1 },
                        ["size"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 100, ["default"] = 25 }
                    },
                    ["additionalProperties"] = false
                }
            },
            new JsonObject
            {
                ["name"] = "toolbox_describe_action",
                ["description"] = "Describe a single registered command/action by its commandId and check deny-list status.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["commandId"] = new JsonObject { ["type"] = "string", ["description"] = "Exact command ID to inspect." }
                    },
                    ["required"] = new JsonArray { "commandId" },
                    ["additionalProperties"] = false
                }
            },
            new JsonObject
            {
                ["name"] = "toolbox_invoke_action",
                ["description"] = "Invoke a registered command/action by commandId with optional JSON argument. Respects Read-only mode and deny-list.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["commandId"] = new JsonObject { ["type"] = "string", ["description"] = "Command ID to invoke." },
                        ["arg"] = new JsonObject { ["description"] = "Optional JSON argument passed to the command." }
                    },
                    ["required"] = new JsonArray { "commandId" },
                    ["additionalProperties"] = false
                }
            },
            new JsonObject
            {
                ["name"] = "toolbox_history",
                ["description"] = "Read paged remote/local invocation audit history.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["page"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["default"] = 1 },
                        ["size"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 100, ["default"] = 25 }
                    },
                    ["additionalProperties"] = false
                }
            },
            new JsonObject
            {
                ["name"] = "toolbox_workspace",
                ["description"] = "Get current WinUI Toolbox workspace snapshot: open tabs, active extension, theme, and loaded extensions.",
                ["inputSchema"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject(),
                    ["additionalProperties"] = false
                }
            }
        };
    }

    public int MeasureToolsListBytes()
    {
        var response = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["result"] = new JsonObject
            {
                ["tools"] = BuildToolDefinitions()
            }
        };
        return Encoding.UTF8.GetByteCount(response.ToJsonString());
    }

    public static string BuildClientConfigSnippet(int port, string token)
    {
        var snippet = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["winui-toolbox"] = new JsonObject
                {
                    ["transport"] = "streamable-http",
                    ["url"] = $"http://127.0.0.1:{port}/mcp",
                    ["headers"] = new JsonObject
                    {
                        ["Authorization"] = $"Bearer {token}"
                    }
                }
            }
        };
        return snippet.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public async Task<(int StatusCode, string? ResponseJson)> HandleJsonRpcAsync(string requestBody, CancellationToken ct)
    {
        JsonNode? rootNode;
        try
        {
            rootNode = JsonNode.Parse(requestBody);
        }
        catch (JsonException ex)
        {
            return (400, MakeErrorResponse(null, -32700, $"Parse error: {ex.Message}"));
        }

        if (rootNode is not JsonObject req)
        {
            return (400, MakeErrorResponse(null, -32600, "Invalid Request: expected JSON object."));
        }

        JsonNode? idNode = req["id"]?.DeepClone();
        string? method = req["method"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(method))
        {
            return (400, MakeErrorResponse(idNode, -32600, "Invalid Request: missing 'method'."));
        }

        JsonObject? paramsObj = req["params"] as JsonObject;

        // Notifications have no id
        if (method == "notifications/initialized")
        {
            if (idNode is null)
            {
                return (202, null);
            }
            return (200, MakeResultResponse(idNode, new JsonObject()));
        }

        switch (method)
        {
            case "initialize":
            {
                var result = new JsonObject
                {
                    ["protocolVersion"] = "2025-03-26",
                    ["capabilities"] = new JsonObject
                    {
                        ["tools"] = new JsonObject()
                    },
                    ["serverInfo"] = new JsonObject
                    {
                        ["name"] = "toolbox.ai-mcp-studio",
                        ["version"] = "1.0.0"
                    }
                };
                return (200, MakeResultResponse(idNode, result));
            }

            case "ping":
                return (200, MakeResultResponse(idNode, new JsonObject()));

            case "tools/list":
            {
                var result = new JsonObject
                {
                    ["tools"] = BuildToolDefinitions()
                };
                return (200, MakeResultResponse(idNode, result));
            }

            case "tools/call":
            {
                if (paramsObj is null)
                {
                    return (200, MakeErrorResponse(idNode, -32602, "Invalid params: expected object."));
                }

                string? toolName = paramsObj["name"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(toolName))
                {
                    return (200, MakeErrorResponse(idNode, -32602, "Invalid params: missing tool 'name'."));
                }

                JsonObject args = paramsObj["arguments"] as JsonObject ?? new JsonObject();
                (string text, bool isError) = await ExecuteToolAsync(toolName, args, ct).ConfigureAwait(false);
                var result = new JsonObject
                {
                    ["content"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = text
                        }
                    },
                    ["isError"] = isError
                };
                return (200, MakeResultResponse(idNode, result));
            }

            default:
                return (200, MakeErrorResponse(idNode, -32601, $"Method not found: {method}"));
        }
    }

    private async Task<(string Text, bool IsError)> ExecuteToolAsync(string toolName, JsonObject args, CancellationToken ct)
    {
        switch (toolName)
        {
            case "toolbox_info":
            {
                var info = new JsonObject
                {
                    ["service"] = "toolbox.ai-mcp-studio",
                    ["version"] = "1.0.0",
                    ["mode"] = _policy.Mode == InvokePermissionMode.ReadOnly ? "read-only" : "allow-invoke",
                    ["actionCount"] = _actionHost.ListActions().Count,
                    ["auditCount"] = _auditLog.TotalCount,
                    ["uptimeMs"] = _uptimeProvider()
                };
                return (info.ToJsonString(), false);
            }

            case "toolbox_list_actions":
            {
                string? filter = args["filter"]?.GetValue<string>();
                int page = Math.Max(1, args["page"]?.GetValue<int>() ?? 1);
                int size = Math.Clamp(args["size"]?.GetValue<int>() ?? 25, 1, 100);

                IEnumerable<ActionDescriptor> query = _actionHost.ListActions();
                if (!string.IsNullOrWhiteSpace(filter))
                {
                    query = query.Where(a =>
                        a.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        a.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                        a.Category.Contains(filter, StringComparison.OrdinalIgnoreCase));
                }

                ActionDescriptor[] all = query.ToArray();
                ActionDescriptor[] items = all.Skip((page - 1) * size).Take(size).ToArray();
                var arr = new JsonArray();
                foreach (ActionDescriptor a in items)
                {
                    arr.Add(new JsonObject
                    {
                        ["id"] = a.Id,
                        ["title"] = a.Title,
                        ["category"] = a.Category,
                        ["extensionId"] = a.ExtensionId
                    });
                }

                var res = new JsonObject
                {
                    ["items"] = arr,
                    ["page"] = page,
                    ["size"] = size,
                    ["total"] = all.Length
                };
                return (res.ToJsonString(), false);
            }

            case "toolbox_describe_action":
            {
                string? commandId = args["commandId"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(commandId))
                {
                    return (MakeToolError("invalid_argument", "commandId is required."), true);
                }

                ActionDescriptor? desc = _actionHost.DescribeAction(commandId);
                if (desc is null)
                {
                    return (MakeToolError("action_not_found", $"Action '{commandId}' was not found."), true);
                }

                bool denied = _policy.IsDenied(commandId, out string? rule);
                var obj = new JsonObject
                {
                    ["id"] = desc.Id,
                    ["title"] = desc.Title,
                    ["category"] = desc.Category,
                    ["extensionId"] = desc.ExtensionId,
                    ["shortcutHint"] = desc.ShortcutHint,
                    ["deniedByPolicy"] = denied,
                    ["matchedDenyRule"] = rule
                };
                return (obj.ToJsonString(), false);
            }

            case "toolbox_invoke_action":
            {
                string? commandId = args["commandId"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(commandId))
                {
                    return (MakeToolError("invalid_argument", "commandId is required."), true);
                }

                string? argJson = args["arg"]?.ToJsonString();
                if (!_policy.CanInvoke(commandId, isRemoteCaller: true, out string? denyReason, out string? errorCode))
                {
                    _auditLog.Record("MCP", commandId, argJson, "Blocked", 0, denyReason);
                    return (MakeToolError(errorCode!, denyReason!), true);
                }

                if (_actionHost.DescribeAction(commandId) is null)
                {
                    _auditLog.Record("MCP", commandId, argJson, "NotFound", 0, $"Action '{commandId}' was not found.");
                    return (MakeToolError("action_not_found", $"Action '{commandId}' was not found."), true);
                }

                var sw = Stopwatch.StartNew();
                ActionInvokeResult result = await _actionHost.InvokeAsync(commandId, argJson, ct).ConfigureAwait(false);
                sw.Stop();
                long elapsed = result.DurationMs > 0 ? result.DurationMs : sw.ElapsedMilliseconds;

                _auditLog.Record("MCP", commandId, argJson, result.Status, elapsed, result.ErrorMessage);
                var payload = new JsonObject
                {
                    ["commandId"] = commandId,
                    ["succeeded"] = result.Succeeded,
                    ["status"] = result.Status,
                    ["durationMs"] = elapsed,
                    ["result"] = result.ResultJson is not null ? JsonNode.Parse(result.ResultJson) : null,
                    ["errorCode"] = result.ErrorCode,
                    ["errorMessage"] = result.ErrorMessage
                };
                return (payload.ToJsonString(), !result.Succeeded);
            }

            case "toolbox_history":
            {
                int page = Math.Max(1, args["page"]?.GetValue<int>() ?? 1);
                int size = Math.Clamp(args["size"]?.GetValue<int>() ?? 25, 1, 100);
                (IReadOnlyList<AuditLogEntry> items, int total) = _auditLog.GetPage(page, size);

                var arr = new JsonArray();
                foreach (AuditLogEntry e in items)
                {
                    arr.Add(new JsonObject
                    {
                        ["id"] = e.Id,
                        ["timestampUtc"] = e.TimestampUtc.ToString("O"),
                        ["caller"] = e.Caller,
                        ["commandId"] = e.CommandId,
                        ["argPreview"] = e.ArgPreview,
                        ["status"] = e.Status,
                        ["durationMs"] = e.DurationMs,
                        ["errorMessage"] = e.ErrorMessage
                    });
                }

                var res = new JsonObject
                {
                    ["items"] = arr,
                    ["page"] = page,
                    ["size"] = size,
                    ["total"] = total
                };
                return (res.ToJsonString(), false);
            }

            case "toolbox_workspace":
            {
                WorkspaceSnapshot ws = _actionHost.GetWorkspaceSnapshot();
                var res = new JsonObject
                {
                    ["activeTheme"] = ws.ActiveTheme,
                    ["activeExtensionId"] = ws.ActiveExtensionId,
                    ["openTabIds"] = new JsonArray(ws.OpenTabIds.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
                    ["loadedExtensions"] = new JsonArray(ws.LoadedExtensions.Select(e => (JsonNode)JsonValue.Create(e)!).ToArray())
                };
                return (res.ToJsonString(), false);
            }

            default:
                return (MakeToolError("unknown_tool", $"Unknown tool '{toolName}'."), true);
        }
    }

    private static string MakeToolError(string code, string message)
    {
        return new JsonObject
        {
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        }.ToJsonString();
    }

    private static string MakeResultResponse(JsonNode? id, JsonNode result)
    {
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id ?? JsonValue.Create((string?)null),
            ["result"] = result
        }.ToJsonString();
    }

    private static string MakeErrorResponse(JsonNode? id, int code, string message)
    {
        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id ?? JsonValue.Create((string?)null),
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        }.ToJsonString();
    }
}
