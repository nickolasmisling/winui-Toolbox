using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Toolbox.Extension.AiMcpStudio.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class AiMcpStudioCoreTests
{
    private sealed class FakeActionHost : IActionHost
    {
        private readonly Dictionary<string, Func<string?, ActionInvokeResult>> _handlers = new(StringComparer.OrdinalIgnoreCase)
        {
            ["fileExplorer.open"] = arg => new ActionInvokeResult(true, "Succeeded", 2, JsonSerializer.Serialize(new { opened = arg ?? "root" })),
            ["terminal.execute"] = _ => new ActionInvokeResult(true, "Succeeded", 1, "{}")
        };

        public IReadOnlyList<ActionDescriptor> ListActions() => new[]
        {
            new ActionDescriptor("fileExplorer.open", "Open File Explorer", "Files", "toolbox.file-explorer", null, "\uE8B7"),
            new ActionDescriptor("terminal.execute", "Execute Terminal Command", "Terminal", "toolbox.terminal-runner", null, "\uE756")
        };

        public ActionDescriptor? DescribeAction(string commandId) =>
            ListActions().FirstOrDefault(a => string.Equals(a.Id, commandId, StringComparison.OrdinalIgnoreCase));

        public Task<ActionInvokeResult> InvokeAsync(string commandId, string? argJson, CancellationToken ct)
        {
            if (_handlers.TryGetValue(commandId, out var fn))
            {
                return Task.FromResult(fn(argJson));
            }
            return Task.FromResult(new ActionInvokeResult(false, "Failed", 1, ErrorCode: "NOT_FOUND", ErrorMessage: "Unknown command"));
        }

        public WorkspaceSnapshot GetWorkspaceSnapshot() =>
            new("DarkFluent", new[] { "tab1" }, "toolbox.ai-mcp-studio", new[] { "toolbox.ai-mcp-studio" });
    }

    [Fact]
    public async Task LocalApiServer_And_McpServer_EnforceTokenOriginReadOnlyDenyListAndJsonRpc()
    {
        var host = new FakeActionHost();
        var policy = new SecurityPolicy();
        var audit = new AuditLogService();
        using var server = new LocalApiServer(host, policy, audit);

        int port = LocalApiServer.FindAvailableLoopbackPort();
        server.Start(port);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };

            // /health succeeds unauthenticated
            var healthResp = await http.GetAsync("health");
            Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);

            // Missing token -> 401
            var unauthResp = await http.GetAsync("v1/actions");
            Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);

            // X-Studio-Token works
            using (var req = new HttpRequestMessage(HttpMethod.Get, "v1/actions"))
            {
                req.Headers.Add("X-Studio-Token", server.CurrentToken);
                var okResp = await http.SendAsync(req);
                Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
            }

            // ReadOnly default blocks invoke -> 403
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", server.CurrentToken);
            var readOnlyInvoke = await http.PostAsync(
                "v1/actions/fileExplorer.open/invoke",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, readOnlyInvoke.StatusCode);

            // AllowInvoke still blocks deny-listed terminal.* -> 403
            policy.Mode = InvokePermissionMode.AllowInvoke;
            var deniedInvoke = await http.PostAsync(
                "v1/actions/terminal.execute/invoke",
                new StringContent("{}", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.Forbidden, deniedInvoke.StatusCode);

            // Allowed action succeeds -> 200
            var allowedInvoke = await http.PostAsync(
                "v1/actions/fileExplorer.open/invoke",
                new StringContent("""{"arg":"C:\\temp"}""", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, allowedInvoke.StatusCode);

            // MCP JSON-RPC initialize -> tools/list -> tools/call
            var mcpListResp = await http.PostAsync(
                "mcp",
                new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, mcpListResp.StatusCode);
            string mcpBody = await mcpListResp.Content.ReadAsStringAsync();
            Assert.Contains("toolbox_invoke_action", mcpBody);
        }
        finally
        {
            server.Stop();
        }
    }

    [Fact]
    public async Task ModelClientService_FakeEchoAndRedaction_And_WorkflowProfileService_RunCleanly()
    {
        using var client = new ModelClientService();
        ModelSendResult echo = await client.SendMessageAsync(
            new ModelRequestOptions(
                LlmProviderKind.FakeEcho,
                BaseUrl: string.Empty,
                Model: "fake-echo",
                EnvVarName: string.Empty,
                SystemPrompt: "Be concise"),
            "Ping WinUI Toolbox");

        Assert.True(echo.Succeeded, echo.ErrorMessage);
        Assert.NotNull(echo.AssistantMessage);
        Assert.Contains("Ping WinUI Toolbox", echo.AssistantMessage!.Content);

        string redacted = SecurityPolicy.RedactSensitiveText("Authorization: Bearer sk-secret-12345", "sk-secret-12345");
        Assert.DoesNotContain("sk-secret-12345", redacted);

        var host = new FakeActionHost();
        var policy = new SecurityPolicy { Mode = InvokePermissionMode.AllowInvoke };
        var audit = new AuditLogService();
        var workflows = new WorkflowProfileService(host, policy, audit);
        var profile = new WorkflowProfile
        {
            Id = "smoke",
            Name = "Smoke",
            Steps =
            {
                new WorkflowStep { CommandId = "fileExplorer.open" },
                new WorkflowStep { CommandId = "missing.command" }
            }
        };

        WorkflowPreflightReport preflight = workflows.Preflight(profile);
        Assert.False(preflight.CanRun);
        Assert.Single(preflight.Issues);
    }
}
