using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.ApiClient.Core;

/// <summary>
/// Built-in environments and ready-to-run sample API requests so users can test
/// HTTP calls, authentication, variable interpolation, and JSON Schema generation immediately.
/// </summary>
public static class ApiPresets
{
    public static List<ApiEnvironment> CreateDefaultEnvironments() => new()
    {
        new ApiEnvironment
        {
            Id = "env-default",
            Name = "Default",
            Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["baseUrl"] = "https://jsonplaceholder.typicode.com",
                ["httpbinUrl"] = "https://httpbin.org",
                ["githubUrl"] = "https://api.github.com",
                ["apiToken"] = "demo-bearer-token-12345"
            }
        },
        new ApiEnvironment
        {
            Id = "env-local",
            Name = "Local Dev",
            Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["baseUrl"] = "http://localhost:5000",
                ["httpbinUrl"] = "http://localhost:8080",
                ["githubUrl"] = "https://api.github.com",
                ["apiToken"] = "local-dev-token",
                ["apiKey"] = "dev-local-api-key"
            }
        },
        new ApiEnvironment
        {
            Id = "env-staging",
            Name = "Staging",
            Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["baseUrl"] = "https://staging-api.example.com",
                ["httpbinUrl"] = "https://httpbin.org",
                ["githubUrl"] = "https://api.github.com",
                ["apiToken"] = "staging-bearer-token",
                ["apiKey"] = "staging-api-key"
            }
        }
    };

    public static IReadOnlyList<HttpRequestDefinition> GetBuiltInPresets() => new List<HttpRequestDefinition>
    {
        new()
        {
            Id = "preset-jsonplaceholder-posts",
            Name = "JSONPlaceholder — Get Posts",
            Description = "Fetch sample blog posts JSON array (great for Generate JSON Schema!).",
            Method = "GET",
            Url = "{{baseUrl}}/posts?_limit=5",
            QueryParams = new List<KeyValueEntry>
            {
                new("_limit", "5")
            },
            Headers = new List<KeyValueEntry>
            {
                new("Accept", "application/json")
            }
        },
        new()
        {
            Id = "preset-jsonplaceholder-create",
            Name = "JSONPlaceholder — Create Post",
            Description = "POST a JSON payload to create a simulated resource.",
            Method = "POST",
            Url = "{{baseUrl}}/posts",
            Headers = new List<KeyValueEntry>
            {
                new("Accept", "application/json")
            },
            BodyMode = HttpBodyMode.Json,
            BodyText = """
            {
              "title": "WinUI Toolbox API Studio",
              "body": "Testing native WinUI 3 REST client extension.",
              "userId": 1,
              "tags": ["winui3", "dotnet", "rest"]
            }
            """
        },
        new()
        {
            Id = "preset-github-repo",
            Name = "GitHub API — WindowsAppSDK Repo",
            Description = "Inspect public repository metadata via the GitHub REST API.",
            Method = "GET",
            Url = "{{githubUrl}}/repos/microsoft/WindowsAppSDK",
            Headers = new List<KeyValueEntry>
            {
                new("Accept", "application/vnd.github+json"),
                new("User-Agent", "WinUIToolbox-ApiStudio/1.0")
            }
        },
        new()
        {
            Id = "preset-httpbin-get",
            Name = "HTTPBin — GET Echo & Params",
            Description = "Echoes back query parameters, headers, and client origin.",
            Method = "GET",
            Url = "{{httpbinUrl}}/get?client=winui-toolbox&version=1.0",
            QueryParams = new List<KeyValueEntry>
            {
                new("client", "winui-toolbox"),
                new("version", "1.0")
            },
            Headers = new List<KeyValueEntry>
            {
                new("X-Request-Source", "WinUIToolbox")
            }
        },
        new()
        {
            Id = "preset-httpbin-post",
            Name = "HTTPBin — POST JSON Payload",
            Description = "Echoes a nested JSON payload with headers and timing.",
            Method = "POST",
            Url = "{{httpbinUrl}}/post",
            Headers = new List<KeyValueEntry>
            {
                new("Accept", "application/json")
            },
            BodyMode = HttpBodyMode.Json,
            BodyText = """
            {
              "orderId": "ORD-2026-0042",
              "customer": {
                "name": "Ada Lovelace",
                "email": "ada@example.com",
                "tier": "enterprise"
              },
              "items": [
                { "sku": "WINUI-PRO", "qty": 2, "unitPrice": 49.99 }
              ],
              "expedited": true
            }
            """
        },
        new()
        {
            Id = "preset-httpbin-bearer",
            Name = "HTTPBin — Bearer Auth Check",
            Description = "Verifies Bearer token authentication using {{apiToken}}.",
            Method = "GET",
            Url = "{{httpbinUrl}}/bearer",
            AuthType = ApiAuthType.Bearer,
            AuthConfig = new AuthConfig
            {
                BearerToken = "{{apiToken}}"
            }
        },
        new()
        {
            Id = "preset-localhost-health",
            Name = "Localhost — Health Check",
            Description = "Probe a local backend service on port 5000.",
            Method = "GET",
            Url = "http://localhost:5000/health",
            Headers = new List<KeyValueEntry>
            {
                new("Accept", "application/json")
            },
            TimeoutSeconds = 10
        }
    };

    public static HttpRequestDefinition? FindPresetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return GetBuiltInPresets()
            .FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
            ?.Clone(preserveId: false);
    }
}
