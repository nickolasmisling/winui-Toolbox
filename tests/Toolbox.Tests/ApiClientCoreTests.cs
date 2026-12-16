using System.Net;
using System.Net.Http;
using System.Text;
using Toolbox.Extension.ApiClient.Core;
using Xunit;

namespace Toolbox.Tests;

public sealed class ApiClientCoreTests
{
    [Fact]
    public void VariableInterpolator_ResolvesCustomAndDynamicVariables_AndFindsUnresolved()
    {
        var env = new ApiEnvironment
        {
            Name = "Dev",
            Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["baseUrl"] = "https://api.example.com",
                ["token"] = "sec-123"
            }
        };

        var resolved = VariableInterpolator.Resolve("{{baseUrl}}/users?req={{$guid}}&ts={{$timestamp}}&missing={{nope}}", env);
        Assert.StartsWith("https://api.example.com/users?req=", resolved);
        Assert.Contains("&missing={{nope}}", resolved);
        Assert.DoesNotContain("{{$guid}}", resolved);
        Assert.DoesNotContain("{{$timestamp}}", resolved);

        var req = new HttpRequestDefinition
        {
            Url = "{{BASEURL}}/items",
            Headers = { new KeyValueEntry("X-Custom", "{{missingHeader}}", enabled: true), new KeyValueEntry("X-Off", "{{ignored}}", enabled: false) },
            BodyMode = HttpBodyMode.Json,
            BodyText = """{"id":"{{$guid}}","env":"{{missingBody}}"}""",
            AuthType = ApiAuthType.Bearer,
            AuthConfig = new AuthConfig { BearerToken = "{{token}}" }
        };

        var unresolved = VariableInterpolator.FindUnresolvedVariables(req, env);
        Assert.Equal(2, unresolved.Count);
        Assert.Contains("missingHeader", unresolved);
        Assert.Contains("missingBody", unresolved);
        Assert.DoesNotContain("ignored", unresolved);

        var interpolated = VariableInterpolator.InterpolateRequest(req, env);
        Assert.Equal("https://api.example.com/items", interpolated.Url);
        Assert.Equal("sec-123", interpolated.AuthConfig.BearerToken);
    }

    [Fact]
    public void QueryStringHelper_SyncsUrlAndParamsBidirectionally_PreservingPlaceholdersAndDisabledRows()
    {
        const string url = "https://api.example.com/items?page=1&filter={{q}}&flag#top";
        var parsed = QueryStringHelper.ParseQueryParams(url);
        Assert.Equal(3, parsed.Count);
        Assert.Equal("page", parsed[0].Key);
        Assert.Equal("1", parsed[0].Value);
        Assert.Equal("filter", parsed[1].Key);
        Assert.Equal("{{q}}", parsed[1].Value);
        Assert.Equal("flag", parsed[2].Key);
        Assert.Equal(string.Empty, parsed[2].Value);

        var existing = new List<KeyValueEntry>
        {
            new("debug", "true", enabled: false)
        };
        var synced = QueryStringHelper.SyncUrlToParams(url, existing);
        Assert.Equal(4, synced.Count);
        Assert.Contains(synced, p => p.Key == "debug" && !p.Enabled);

        var rebuilt = QueryStringHelper.SyncParamsToUrl(url, synced);
        Assert.Equal("https://api.example.com/items?page=1&filter={{q}}&flag=#top", rebuilt);
    }

    [Fact]
    public void CurlConverter_ParsesComplexCurlAndExportsBackCleanly()
    {
        const string curl = """
            curl -X POST 'https://api.example.com/v1/orders?dryRun=true' \
              -H 'Content-Type: application/json' \
              -H 'Authorization: Bearer my-jwt-token' \
              -H 'X-Trace: abc' \
              -A 'CustomAgent/2.0' \
              --data-raw '{"sku":"KB-1","qty":2}'
            """;

        Assert.True(CurlConverter.TryParse(curl, out var def, out var error), error);
        Assert.NotNull(def);
        Assert.Equal("POST", def!.Method);
        Assert.Equal("https://api.example.com/v1/orders?dryRun=true", def.Url);
        Assert.Single(def.QueryParams);
        Assert.Equal("dryRun", def.QueryParams[0].Key);
        Assert.Equal(ApiAuthType.Bearer, def.AuthType);
        Assert.Equal("my-jwt-token", def.AuthConfig.BearerToken);
        Assert.Equal(HttpBodyMode.Json, def.BodyMode);
        Assert.Contains("\"sku\"", def.BodyText);
        Assert.Contains(def.Headers, h => h.Key == "User-Agent" && h.Value == "CustomAgent/2.0");

        // Export back to cURL and re-parse round-trip
        var exported = CurlConverter.ToCurl(def, multiLine: true);
        Assert.Contains("curl -X POST", exported);
        Assert.Contains("Authorization: Bearer my-jwt-token", exported);

        var roundTripped = CurlConverter.Parse(exported);
        Assert.Equal("POST", roundTripped.Method);
        Assert.Equal(ApiAuthType.Bearer, roundTripped.AuthType);
        Assert.Equal("my-jwt-token", roundTripped.AuthConfig.BearerToken);
        Assert.Equal(HttpBodyMode.Json, roundTripped.BodyMode);

        // Basic auth via -u
        var basicReq = CurlConverter.Parse("curl -u alice:secret https://example.com/me");
        Assert.Equal(ApiAuthType.Basic, basicReq.AuthType);
        Assert.Equal("alice", basicReq.AuthConfig.BasicUsername);
        Assert.Equal("secret", basicReq.AuthConfig.BasicPassword);

        // Empty fails cleanly
        Assert.False(CurlConverter.TryParse("   ", out _, out _));
    }

    [Fact]
    public void HttpFileParser_ParsesVariablesMultipleRequestsAndBodies()
    {
        const string httpContent = """
            @host = https://api.local
            @token = tok-42

            ### List Users
            GET {{host}}/users?active=true
            Authorization: Bearer {{token}}

            ### Create User
            POST {{host}}/users
            Content-Type: application/json

            {"name": "Ada"}
            """;

        var parsed = HttpFileParser.Parse(httpContent);
        Assert.Equal("https://api.local", parsed.Variables["host"]);
        Assert.Equal(2, parsed.Requests.Count);
        Assert.Equal("List Users", parsed.Requests[0].Name);
        Assert.Equal("GET", parsed.Requests[0].Method);
        Assert.Equal("https://api.local/users?active=true", parsed.Requests[0].Url);

        Assert.Equal("Create User", parsed.Requests[1].Name);
        Assert.Equal("POST", parsed.Requests[1].Method);
        Assert.Equal(HttpBodyMode.Json, parsed.Requests[1].BodyMode);
        Assert.Contains("\"name\"", parsed.Requests[1].BodyText);
    }

    [Fact]
    public async Task ApiRequestExecutor_ExecutesWithAuthHeadersJsonPrettyPrintAndSafeErrors()
    {
        HttpRequestMessage? captured = null;
        string? capturedBody = null;

        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            captured = req;
            capturedBody = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : null;
            return new HttpResponseMessage(HttpStatusCode.Created)
            {
                Content = new StringContent("""{"id":7,"ok":true}""", Encoding.UTF8, "application/json")
            };
        });

        using var executor = new ApiRequestExecutor(handler);
        var env = new ApiEnvironment
        {
            Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["base"] = "https://mock.local",
                ["apiKey"] = "k-999"
            }
        };

        var reqDef = new HttpRequestDefinition
        {
            Method = "POST",
            Url = "{{base}}/widgets",
            QueryParams = { new KeyValueEntry("v", "2") },
            Headers = { new KeyValueEntry("X-Test", "yes") },
            BodyMode = HttpBodyMode.Json,
            BodyText = """{"name":"gear"}""",
            AuthType = ApiAuthType.ApiKey,
            AuthConfig = new AuthConfig { ApiKeyName = "X-API-Key", ApiKeyValue = "{{apiKey}}", ApiKeyLocation = ApiKeyLocation.Header }
        };

        var resp = await executor.SendAsync(reqDef, env);
        Assert.False(resp.HasError, resp.ErrorMessage);
        Assert.True(resp.IsSuccess);
        Assert.Equal(201, resp.StatusCode);
        Assert.True(resp.IsJson);
        Assert.Contains("\n", resp.FormattedBodyText);
        Assert.Equal("https://mock.local/widgets?v=2", captured?.RequestUri?.AbsoluteUri);
        Assert.Equal("k-999", captured?.Headers.GetValues("X-API-Key").Single());
        Assert.Equal("""{"name":"gear"}""", capturedBody);

        // Invalid URL returns safe error response instead of throwing
        var badUrlResp = await executor.SendAsync(new HttpRequestDefinition { Method = "GET", Url = "not-a-valid-url" });
        Assert.True(badUrlResp.HasError);
        Assert.False(badUrlResp.IsSuccess);
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) =>
            _responder = responder;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _responder(request, cancellationToken);
    }
}
