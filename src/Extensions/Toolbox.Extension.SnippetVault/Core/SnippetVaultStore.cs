using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Toolbox.Extension.SnippetVault.Core;

/// <summary>
/// Result of importing a JSON snippet/recipe export file.
/// </summary>
public sealed record SnippetImportResult(int SnippetsImported, int RecipesImported, string? ErrorMessage)
{
    public bool IsSuccess => string.IsNullOrEmpty(ErrorMessage);
}

/// <summary>
/// Pure-C# persistent store for developer snippets and composable pipeline recipes.
/// Ships with 10 built-in developer snippets and 5 built-in pipeline recipes, persists changes
/// through injected settings delegates, and supports JSON export/import.
/// </summary>
public sealed class SnippetVaultStore
{
    public const string SettingKeySnippets = "snippets";
    public const string SettingKeyCustomRecipes = "customRecipes";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Func<string, string?>? _loadSetting;
    private readonly Action<string, string>? _saveSetting;
    private readonly List<SnippetItem> _snippets = new();
    private readonly List<PipelineRecipe> _recipes = new();

    public SnippetVaultStore(
        Func<string, string?>? loadSetting = null,
        Action<string, string>? saveSetting = null)
    {
        _loadSetting = loadSetting;
        _saveSetting = saveSetting;
        LoadInitialState();
    }

    public event Action? StateChanged;

    public IReadOnlyList<SnippetItem> Snippets => _snippets;

    public IReadOnlyList<PipelineRecipe> Recipes => _recipes;

    public SnippetItem? FindSnippetById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _snippets.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public PipelineRecipe? FindRecipeById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return _recipes.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public IReadOnlyList<SnippetItem> SearchSnippets(
        string? query = null,
        string? languageFilter = null,
        bool favoritesOnly = false)
    {
        IEnumerable<SnippetItem> seq = _snippets;

        if (favoritesOnly)
        {
            seq = seq.Where(s => s.IsFavorite);
        }

        if (!string.IsNullOrWhiteSpace(languageFilter) &&
            !string.Equals(languageFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            string lang = languageFilter.Trim();
            seq = seq.Where(s => string.Equals(s.Language, lang, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            string q = query.Trim();
            seq = seq.Where(s =>
                s.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Description.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Language.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Code.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                s.Tags.Any(t => t.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        return seq
            .OrderByDescending(s => s.IsFavorite)
            .ThenByDescending(s => s.UpdatedUtc)
            .ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public SnippetItem AddOrUpdateSnippet(SnippetItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        SnippetItem normalized = item.Clone();
        if (string.IsNullOrWhiteSpace(normalized.Id))
        {
            normalized.Id = Guid.NewGuid().ToString("N")[..12];
        }

        normalized.Title = string.IsNullOrWhiteSpace(normalized.Title) ? "Untitled Snippet" : normalized.Title.Trim();
        normalized.Language = string.IsNullOrWhiteSpace(normalized.Language) ? "C#" : normalized.Language.Trim();
        normalized.Category = string.IsNullOrWhiteSpace(normalized.Category) ? "General" : normalized.Category.Trim();
        normalized.Tags = normalized.Tags
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        normalized.UpdatedUtc = DateTimeOffset.UtcNow;

        int existingIndex = _snippets.FindIndex(s => string.Equals(s.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            _snippets[existingIndex] = normalized;
        }
        else
        {
            _snippets.Insert(0, normalized);
        }

        PersistSnippets();
        StateChanged?.Invoke();
        return normalized;
    }

    public bool DeleteSnippet(string id)
    {
        int removed = _snippets.RemoveAll(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            PersistSnippets();
            StateChanged?.Invoke();
            return true;
        }
        return false;
    }

    public bool ToggleFavorite(string id)
    {
        SnippetItem? existing = FindSnippetById(id);
        if (existing is null)
        {
            return false;
        }

        existing.IsFavorite = !existing.IsFavorite;
        existing.UpdatedUtc = DateTimeOffset.UtcNow;
        PersistSnippets();
        StateChanged?.Invoke();
        return existing.IsFavorite;
    }

    public PipelineRecipe AddOrUpdateRecipe(PipelineRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);

        PipelineRecipe normalized = recipe.Clone();
        if (string.IsNullOrWhiteSpace(normalized.Id))
        {
            normalized.Id = "custom-" + Guid.NewGuid().ToString("N")[..10];
        }

        normalized.Name = string.IsNullOrWhiteSpace(normalized.Name) ? "Custom Pipeline Recipe" : normalized.Name.Trim();
        normalized.IsBuiltIn = false;

        int existingIndex = _recipes.FindIndex(r => string.Equals(r.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));
        if (existingIndex >= 0)
        {
            _recipes[existingIndex] = normalized;
        }
        else
        {
            _recipes.Add(normalized);
        }

        PersistCustomRecipes();
        StateChanged?.Invoke();
        return normalized;
    }

    public bool DeleteRecipe(string id)
    {
        PipelineRecipe? target = FindRecipeById(id);
        if (target is null || target.IsBuiltIn)
        {
            return false;
        }

        _recipes.Remove(target);
        PersistCustomRecipes();
        StateChanged?.Invoke();
        return true;
    }

    public string ExportToJson()
    {
        var bundle = new SnippetVaultExportBundle
        {
            Version = 1,
            ExportedUtc = DateTimeOffset.UtcNow,
            Snippets = _snippets.Select(s => s.Clone()).ToList(),
            Recipes = _recipes.Where(r => !r.IsBuiltIn).Select(r => r.Clone()).ToList()
        };

        return JsonSerializer.Serialize(bundle, JsonOptions);
    }

    public SnippetImportResult ImportFromJson(string json, bool replaceExisting = false)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new SnippetImportResult(0, 0, "JSON content is empty.");
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            List<SnippetItem> incomingSnippets = new();
            List<PipelineRecipe> incomingRecipes = new();

            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                List<SnippetItem>? arraySnippets = JsonSerializer.Deserialize<List<SnippetItem>>(json, JsonOptions);
                if (arraySnippets is not null)
                {
                    incomingSnippets.AddRange(arraySnippets);
                }
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                SnippetVaultExportBundle? bundle = JsonSerializer.Deserialize<SnippetVaultExportBundle>(json, JsonOptions);
                if (bundle is null)
                {
                    return new SnippetImportResult(0, 0, "Could not deserialize snippet export bundle.");
                }

                if (bundle.Snippets is not null)
                {
                    incomingSnippets.AddRange(bundle.Snippets);
                }
                if (bundle.Recipes is not null)
                {
                    incomingRecipes.AddRange(bundle.Recipes);
                }
            }
            else
            {
                return new SnippetImportResult(0, 0, "Expected a JSON object bundle or JSON array of snippets.");
            }

            if (replaceExisting)
            {
                _snippets.Clear();
                _recipes.RemoveAll(r => !r.IsBuiltIn);
            }

            int snippetsAdded = 0;
            foreach (SnippetItem s in incomingSnippets)
            {
                if (s is null || string.IsNullOrWhiteSpace(s.Title))
                {
                    continue;
                }

                SnippetItem clone = s.Clone();
                if (string.IsNullOrWhiteSpace(clone.Id))
                {
                    clone.Id = Guid.NewGuid().ToString("N")[..12];
                }

                int idx = _snippets.FindIndex(existing => string.Equals(existing.Id, clone.Id, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    _snippets[idx] = clone;
                }
                else
                {
                    _snippets.Add(clone);
                }
                snippetsAdded++;
            }

            int recipesAdded = 0;
            foreach (PipelineRecipe r in incomingRecipes)
            {
                if (r is null || string.IsNullOrWhiteSpace(r.Name))
                {
                    continue;
                }

                PipelineRecipe clone = r.Clone();
                clone.IsBuiltIn = false;
                if (string.IsNullOrWhiteSpace(clone.Id))
                {
                    clone.Id = "custom-" + Guid.NewGuid().ToString("N")[..10];
                }

                int idx = _recipes.FindIndex(existing => string.Equals(existing.Id, clone.Id, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    if (!_recipes[idx].IsBuiltIn)
                    {
                        _recipes[idx] = clone;
                        recipesAdded++;
                    }
                }
                else
                {
                    _recipes.Add(clone);
                    recipesAdded++;
                }
            }

            PersistSnippets();
            PersistCustomRecipes();
            StateChanged?.Invoke();

            return new SnippetImportResult(snippetsAdded, recipesAdded, null);
        }
        catch (Exception ex)
        {
            return new SnippetImportResult(0, 0, $"Import failed: {ex.Message}");
        }
    }

    public static IReadOnlyList<SnippetItem> CreateBuiltInSnippets()
    {
        DateTimeOffset seedTime = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

        return
        [
            new SnippetItem
            {
                Id = "builtin-csharp-httpclient-retry",
                Title = "C# HttpClient Retry with Exponential Backoff",
                Language = "C#",
                Category = "Networking",
                Tags = ["http", "retry", "resilience", "async"],
                Description = "Resilient HttpClient GET helper with jittered exponential backoff and CancellationToken support.",
                IsFavorite = true,
                UpdatedUtc = seedTime.AddMinutes(10),
                Code = """
                    public static async Task<string> GetWithRetryAsync(
                        HttpClient {{clientName:httpClient}},
                        string url = "{{endpoint:https://api.example.com/v1/orders}}",
                        int maxRetries = {{maxRetries:3}},
                        CancellationToken ct = default)
                    {
                        for (int attempt = 1; ; attempt++)
                        {
                            try
                            {
                                using HttpResponseMessage response = await {{clientName:httpClient}}.GetAsync(url, ct);
                                response.EnsureSuccessStatusCode();
                                return await response.Content.ReadAsStringAsync(ct);
                            }
                            catch (HttpRequestException) when (attempt <= maxRetries)
                            {
                                TimeSpan delay = TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt - 1));
                                await Task.Delay(delay, ct);
                            }
                        }
                    }
                    """
            },
            new SnippetItem
            {
                Id = "builtin-sql-cte-pagination",
                Title = "SQL CTE Window Pagination",
                Language = "SQL",
                Category = "Queries",
                Tags = ["sql", "cte", "pagination", "window"],
                Description = "Deterministic keyset-friendly page query with total_count window function.",
                IsFavorite = true,
                UpdatedUtc = seedTime.AddMinutes(9),
                Code = """
                    WITH RankedRows AS (
                        SELECT
                            *,
                            ROW_NUMBER() OVER (ORDER BY {{orderColumn:created_at}} DESC) AS row_num,
                            COUNT(*) OVER () AS total_count
                        FROM {{table:orders}}
                        WHERE status = '{{status:completed}}'
                    )
                    SELECT *
                    FROM RankedRows
                    WHERE row_num BETWEEN (({{pageNumber:1}} - 1) * {{pageSize:25}} + 1)
                                      AND ({{pageNumber:1}} * {{pageSize:25}})
                    ORDER BY row_num;
                    """
            },
            new SnippetItem
            {
                Id = "builtin-ps-kill-port",
                Title = "PowerShell Kill Process by Port",
                Language = "PowerShell",
                Category = "System",
                Tags = ["powershell", "port", "process", "network"],
                Description = "Find the PID listening on a local TCP port and stop the process cleanly.",
                IsFavorite = true,
                UpdatedUtc = seedTime.AddMinutes(8),
                Code = """
                    $port = {{port:5000}}
                    $conn = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue
                    if ($conn) {
                        $proc = Get-Process -Id $conn.OwningProcess -ErrorAction SilentlyContinue
                        Write-Host "Stopping $($proc.ProcessName) (PID $($conn.OwningProcess)) on port $port"
                        Stop-Process -Id $conn.OwningProcess -Force
                    } else {
                        Write-Host "No process is listening on TCP port $port."
                    }
                    """
            },
            new SnippetItem
            {
                Id = "builtin-json-api-envelope",
                Title = "JSON API Envelope Response",
                Language = "JSON",
                Category = "API",
                Tags = ["json", "api", "envelope", "schema"],
                Description = "Standardized REST response envelope ready for schema inference or mock responses.",
                IsFavorite = false,
                UpdatedUtc = seedTime.AddMinutes(7),
                Code = """
                    {
                      "requestId": "{{requestId:req_01J9XYZ88}}",
                      "service": "{{service:orders-api}}",
                      "environment": "{{environment:production}}",
                      "status": "{{status:ok}}",
                      "timestampUtc": "2026-11-29T12:00:00Z",
                      "data": {
                        "id": "{{entityId:ord_4091}}",
                        "amountCents": {{amountCents:12900}},
                        "currency": "{{currency:USD}}",
                        "verified": true
                      },
                      "meta": {
                        "page": 1,
                        "pageSize": 25,
                        "totalCount": 142
                      }
                    }
                    """
            },
            new SnippetItem
            {
                Id = "builtin-git-rebase-squash",
                Title = "Git Interactive Rebase & Squash",
                Language = "Git",
                Category = "Source Control",
                Tags = ["git", "rebase", "squash", "history"],
                Description = "Fetch latest base branch, interactively squash the last N commits, and verify graph.",
                IsFavorite = true,
                UpdatedUtc = seedTime.AddMinutes(6),
                Code = """
                    git fetch origin {{baseBranch:main}}
                    git rebase -i HEAD~{{commitCount:3}}
                    git log --oneline --graph -n 10
                    """
            },
            new SnippetItem
            {
                Id = "builtin-docker-dotnet8-multistage",
                Title = "Docker Multi-Stage .NET 8 Build",
                Language = "Docker",
                Category = "Containers",
                Tags = ["docker", "dotnet", "multistage", "aspnet"],
                Description = "Lean non-root ASP.NET Core / .NET 8 multi-stage Dockerfile with cached layer restore.",
                IsFavorite = false,
                UpdatedUtc = seedTime.AddMinutes(5),
                Code = """
                    # Build stage
                    FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
                    WORKDIR /src
                    COPY ["{{projectName:MyService}}/{{projectName:MyService}}.csproj", "{{projectName:MyService}}/"]
                    RUN dotnet restore "{{projectName:MyService}}/{{projectName:MyService}}.csproj"
                    COPY . .
                    RUN dotnet publish "{{projectName:MyService}}/{{projectName:MyService}}.csproj" -c Release -o /app/publish /p:UseAppHost=false

                    # Runtime stage
                    FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
                    WORKDIR /app
                    USER $APP_UID
                    EXPOSE {{port:8080}}
                    ENV ASPNETCORE_URLS=http://+:{{port:8080}}
                    COPY --from=build /app/publish .
                    ENTRYPOINT ["dotnet", "{{projectName:MyService}}.dll"]
                    """
            },
            new SnippetItem
            {
                Id = "builtin-regex-iso8601-email",
                Title = "Regex ISO-8601 Timestamp & Domain Email",
                Language = "Regex",
                Category = "Validation",
                Tags = ["regex", "iso8601", "email", "validation"],
                Description = "Battle-tested ReDoS-safe patterns for ISO-8601 UTC timestamps and scoped email matching.",
                IsFavorite = false,
                UpdatedUtc = seedTime.AddMinutes(4),
                Code = """
                    # ISO-8601 Timestamp (UTC or +/-HH:MM offset)
                    ^(?<year>\d{4})-(?<month>0[1-9]|1[0-2])-(?<day>0[1-9]|[12]\d|3[01])T(?<hour>[01]\d|2[0-3]):(?<min>[0-5]\d):(?<sec>[0-5]\d)(?:\.\d{1,7})?(?:Z|[+-][01]\d:[0-5]\d)$

                    # Email scoped to corporate domain ({{domain:example.com}})
                    ^[A-Za-z0-9._%+\-]+@(?:[A-Za-z0-9\-]+\.)*{{domain:example.com}}$
                    """
            },
            new SnippetItem
            {
                Id = "builtin-http-bearer-request",
                Title = "HTTP Bearer Authenticated POST (.http)",
                Language = "HTTP",
                Category = "API",
                Tags = ["http", "rest", "bearer", "post"],
                Description = "Reusable .http request template with Bearer authorization and JSON payload.",
                IsFavorite = false,
                UpdatedUtc = seedTime.AddMinutes(3),
                Code = """
                    POST {{baseUrl:https://api.example.com}}/v1/{{resource:webhooks}} HTTP/1.1
                    Authorization: Bearer {{token:eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9}}
                    Content-Type: application/json
                    X-Correlation-Id: {{correlationId:corr-2026-001}}

                    {
                      "event": "{{eventName:order.created}}",
                      "targetUrl": "{{callbackUrl:https://hooks.example.com/ingest}}",
                      "active": true
                    }
                    """
            },
            new SnippetItem
            {
                Id = "builtin-csharp-parallel-foreach",
                Title = "C# Parallel.ForEachAsync Throttled Pipeline",
                Language = "C#",
                Category = "Concurrency",
                Tags = ["csharp", "async", "parallel", "throttling"],
                Description = "Bounded-concurrency async processor with cancellation and error aggregation.",
                IsFavorite = false,
                UpdatedUtc = seedTime.AddMinutes(2),
                Code = """
                    var options = new ParallelOptions
                    {
                        MaxDegreeOfParallelism = {{maxConcurrency:8}},
                        CancellationToken = ct
                    };

                    await Parallel.ForEachAsync(items, options, async ({{itemVar:item}}, token) =>
                    {
                        await Process{{itemType:OrderEvent}}Async({{itemVar:item}}, token);
                    });
                    """
            },
            new SnippetItem
            {
                Id = "builtin-sql-upsert-postgres",
                Title = "SQL Upsert (INSERT ... ON CONFLICT DO UPDATE)",
                Language = "SQL",
                Category = "Mutations",
                Tags = ["sql", "upsert", "postgres", "sqlite"],
                Description = "Idempotent upsert pattern compatible with PostgreSQL and SQLite 3.24+.",
                IsFavorite = false,
                UpdatedUtc = seedTime.AddMinutes(1),
                Code = """
                    INSERT INTO {{table:inventory}} ({{keyColumn:sku}}, {{valueColumn:quantity}}, updated_utc)
                    VALUES ('{{skuValue:TBX-2026}}', {{qtyValue:42}}, CURRENT_TIMESTAMP)
                    ON CONFLICT ({{keyColumn:sku}})
                    DO UPDATE SET
                        {{valueColumn:quantity}} = EXCLUDED.{{valueColumn:quantity}},
                        updated_utc = CURRENT_TIMESTAMP;
                    """
            }
        ];
    }

    public static IReadOnlyList<PipelineRecipe> CreateBuiltInRecipes()
    {
        return
        [
            new PipelineRecipe
            {
                Id = "recipe-sql-in-list",
                Name = "Clean & Deduplicate SQL IN List",
                Description = "Trims whitespace, removes empty lines, deduplicates, sorts A→Z, and wraps values for SQL IN (...).",
                IsBuiltIn = true,
                SampleInput = "  ORD-1042  \n\nORD-1009\n  ORD-1042\nORD-1021  \n\nORD-1003\nORD-1009",
                Steps =
                [
                    new PipelineStep { Id = "r1-s1", Kind = PipelineStepKind.TrimLines, IsEnabled = true },
                    new PipelineStep { Id = "r1-s2", Kind = PipelineStepKind.RemoveEmptyLines, IsEnabled = true },
                    new PipelineStep { Id = "r1-s3", Kind = PipelineStepKind.DeduplicateLines, IsEnabled = true, Param1 = "ignoreCase" },
                    new PipelineStep { Id = "r1-s4", Kind = PipelineStepKind.SortLinesAsc, IsEnabled = true, Param1 = "ignoreCase" },
                    new PipelineStep { Id = "r1-s5", Kind = PipelineStepKind.WrapQuoteJoin, IsEnabled = true, Param1 = "'", Param2 = ", " }
                ]
            },
            new PipelineRecipe
            {
                Id = "recipe-extract-urls",
                Name = "Extract Unique URLs",
                Description = "Pulls every HTTP/HTTPS URL out of unstructured text, deduplicates them, and sorts A→Z.",
                IsBuiltIn = true,
                SampleInput = "Deploy notes: check https://api.example.com/v2/health and https://docs.microsoft.com/windows/apps/winui/.\nMirror: https://api.example.com/v2/health (cached), metrics at https://status.example.com/metrics?env=prod!",
                Steps =
                [
                    new PipelineStep { Id = "r2-s1", Kind = PipelineStepKind.ExtractPattern, IsEnabled = true, Param1 = "URLs", Param2 = "all" },
                    new PipelineStep { Id = "r2-s2", Kind = PipelineStepKind.DeduplicateLines, IsEnabled = true, Param1 = "ignoreCase" },
                    new PipelineStep { Id = "r2-s3", Kind = PipelineStepKind.SortLinesAsc, IsEnabled = true, Param1 = "ignoreCase" }
                ]
            },
            new PipelineRecipe
            {
                Id = "recipe-b64-pretty-json",
                Name = "Base64 -> Pretty JSON",
                Description = "Trims whitespace, decodes Base64/Base64Url payload, and pretty-prints the resulting JSON.",
                IsBuiltIn = true,
                SampleInput = "  eyJzZXJ2aWNlIjoiYmlsbGluZy1hcGkiLCJzdGF0dXMiOiJoZWFsdGh5IiwibGF0ZW5jeU1zIjoxOCwicmVnaW9ucyI6WyJ1cy13ZXN0IiwiZXUtY2VudHJhbCJdfQ==  ",
                Steps =
                [
                    new PipelineStep { Id = "r3-s1", Kind = PipelineStepKind.TrimLines, IsEnabled = true },
                    new PipelineStep { Id = "r3-s2", Kind = PipelineStepKind.Base64Decode, IsEnabled = true },
                    new PipelineStep { Id = "r3-s3", Kind = PipelineStepKind.JsonPrettify, IsEnabled = true }
                ]
            },
            new PipelineRecipe
            {
                Id = "recipe-keys-snake-case",
                Name = "Convert Keys to snake_case",
                Description = "Cleans field names and converts camelCase / PascalCase / kebab-case keys to unique snake_case.",
                IsBuiltIn = true,
                SampleInput = "  userFirstName\nHTTPStatusCode\norder-item-id\n  accountBalanceCents\nuserFirstName\n",
                Steps =
                [
                    new PipelineStep { Id = "r4-s1", Kind = PipelineStepKind.TrimLines, IsEnabled = true },
                    new PipelineStep { Id = "r4-s2", Kind = PipelineStepKind.RemoveEmptyLines, IsEnabled = true },
                    new PipelineStep { Id = "r4-s3", Kind = PipelineStepKind.CaseConvert, IsEnabled = true, Param1 = "snake_case" },
                    new PipelineStep { Id = "r4-s4", Kind = PipelineStepKind.DeduplicateLines, IsEnabled = true, Param1 = "exact" }
                ]
            },
            new PipelineRecipe
            {
                Id = "recipe-numbered-trim-sort",
                Name = "Numbered Trim & Sort",
                Description = "Trims lines, removes blanks, sorts alphabetically, and adds 1-based line numbers.",
                IsBuiltIn = true,
                SampleInput = "  Verify unit tests  \n\nBuild x64 extension\n  Check Light & Dark themes\nDeploy artifacts\n",
                Steps =
                [
                    new PipelineStep { Id = "r5-s1", Kind = PipelineStepKind.TrimLines, IsEnabled = true },
                    new PipelineStep { Id = "r5-s2", Kind = PipelineStepKind.RemoveEmptyLines, IsEnabled = true },
                    new PipelineStep { Id = "r5-s3", Kind = PipelineStepKind.SortLinesAsc, IsEnabled = true, Param1 = "ignoreCase" },
                    new PipelineStep { Id = "r5-s4", Kind = PipelineStepKind.NumberLines, IsEnabled = true, Param1 = "1", Param2 = ". " }
                ]
            }
        ];
    }

    private void LoadInitialState()
    {
        _snippets.Clear();
        _recipes.Clear();

        // Always start with built-in recipes, then append saved custom recipes.
        foreach (PipelineRecipe builtIn in CreateBuiltInRecipes())
        {
            _recipes.Add(builtIn);
        }

        string? storedSnippetsJson = _loadSetting?.Invoke(SettingKeySnippets);
        if (!string.IsNullOrWhiteSpace(storedSnippetsJson))
        {
            try
            {
                List<SnippetItem>? loaded = JsonSerializer.Deserialize<List<SnippetItem>>(storedSnippetsJson, JsonOptions);
                if (loaded is not null && loaded.Count > 0)
                {
                    foreach (SnippetItem s in loaded)
                    {
                        if (s is not null && !string.IsNullOrWhiteSpace(s.Title))
                        {
                            _snippets.Add(s);
                        }
                    }
                }
            }
            catch
            {
                // Fall back to built-in seed below.
            }
        }

        if (_snippets.Count == 0)
        {
            _snippets.AddRange(CreateBuiltInSnippets());
        }

        string? storedRecipesJson = _loadSetting?.Invoke(SettingKeyCustomRecipes);
        if (!string.IsNullOrWhiteSpace(storedRecipesJson))
        {
            try
            {
                List<PipelineRecipe>? loadedRecipes = JsonSerializer.Deserialize<List<PipelineRecipe>>(storedRecipesJson, JsonOptions);
                if (loadedRecipes is not null)
                {
                    foreach (PipelineRecipe r in loadedRecipes)
                    {
                        if (r is not null && !string.IsNullOrWhiteSpace(r.Name))
                        {
                            r.IsBuiltIn = false;
                            if (_recipes.All(existing => !string.Equals(existing.Id, r.Id, StringComparison.OrdinalIgnoreCase)))
                            {
                                _recipes.Add(r);
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignore corrupt custom recipes setting.
            }
        }
    }

    private void PersistSnippets()
    {
        if (_saveSetting is null) return;
        try
        {
            string json = JsonSerializer.Serialize(_snippets, JsonOptions);
            _saveSetting(SettingKeySnippets, json);
        }
        catch
        {
            // Ignore persistence write errors.
        }
    }

    private void PersistCustomRecipes()
    {
        if (_saveSetting is null) return;
        try
        {
            List<PipelineRecipe> custom = _recipes.Where(r => !r.IsBuiltIn).ToList();
            string json = JsonSerializer.Serialize(custom, JsonOptions);
            _saveSetting(SettingKeyCustomRecipes, json);
        }
        catch
        {
            // Ignore persistence write errors.
        }
    }
}
