using System;
using System.Collections.Generic;
using System.Linq;

namespace Toolbox.Extension.CodeWorkbench.Core;

public static class CodeStarterTemplates
{
    public static IReadOnlyList<CodeStarterTemplate> All { get; } = new[]
    {
        new CodeStarterTemplate(
            Id: "starter-powershell",
            Title: "System & SDK Check.ps1",
            Language: CodeLanguage.PowerShell,
            Description: "Runnable PowerShell script inspecting host OS, PowerShell version, and .NET SDKs.",
            Content:
"""
# PowerShell Workspace & Runtime Probe
# TODO: Add custom environment checks for your project

$info = [ordered]@{
    HostName   = $env:COMPUTERNAME
    User       = $env:USERNAME
    PowerShell = $PSVersionTable.PSVersion.ToString()
    Timestamp  = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")
}

Write-Output "=== Code Workbench Runtime Summary ==="
$info.GetEnumerator() | ForEach-Object {
    Write-Output ("{0,-12}: {1}" -f $_.Key, $_.Value)
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($dotnet) {
    $version = & dotnet --version
    Write-Output ("{0,-12}: {1}" -f ".NET SDK", $version)
}
"""),

        new CodeStarterTemplate(
            Id: "starter-python",
            Title: "Metrics Analyzer.py",
            Language: CodeLanguage.Python,
            Description: "Runnable Python script computing latency percentiles and JSON summary output.",
            Content:
"""
import json
import statistics

# TODO: Replace sample timings with telemetry exported from your service
latencies_ms = [18.4, 21.0, 19.7, 45.2, 22.8, 17.9, 31.4, 20.5, 64.1, 23.3]


def summarize(values: list[float]) -> dict[str, float]:
    ordered = sorted(values)
    p95_index = min(len(ordered) - 1, int(round(0.95 * (len(ordered) - 1))))
    return {
        "count": len(ordered),
        "min_ms": ordered[0],
        "median_ms": round(statistics.median(ordered), 2),
        "mean_ms": round(statistics.mean(ordered), 2),
        "p95_ms": ordered[p95_index],
        "max_ms": ordered[-1],
    }


if __name__ == "__main__":
    report = summarize(latencies_ms)
    print(json.dumps(report, indent=2))
"""),

        new CodeStarterTemplate(
            Id: "starter-node",
            Title: "Hash Pipeline.js",
            Language: CodeLanguage.JavaScript,
            Description: "Runnable Node.js script hashing payloads with built-in crypto and formatting JSON.",
            Content:
"""
const crypto = require("crypto");

// TODO: Pipe payloads from an API fixture or local file
const payloads = [
  { id: "evt-001", service: "auth", status: 200 },
  { id: "evt-002", service: "billing", status: 201 },
  { id: "evt-003", service: "search", status: 200 }
];

const signed = payloads.map((item) => {
  const canonical = JSON.stringify(item);
  const sha256 = crypto.createHash("sha256").update(canonical).digest("hex").slice(0, 16);
  return { ...item, digest: sha256 };
});

console.log(`Node ${process.version} signed ${signed.length} events:`);
console.log(JSON.stringify(signed, null, 2));
"""),

        new CodeStarterTemplate(
            Id: "starter-json",
            Title: "Service Manifest.json",
            Language: CodeLanguage.Json,
            Description: "Structured JSON configuration for instant strict-parser diagnostics testing.",
            Content:
"""
{
  "service": "code-workbench-api",
  "version": "1.0.0",
  "runtime": {
    "platform": "net8.0-windows",
    "maxConcurrency": 8,
    "timeoutSeconds": 30
  },
  "features": [
    "autocomplete",
    "static-diagnostics",
    "guarded-patch-review",
    "test-explorer",
    "library-explorer"
  ],
  "logging": {
    "level": "Information",
    "structured": true
  }
}
"""),

        new CodeStarterTemplate(
            Id: "starter-csharp",
            Title: "OrderAggregator.cs",
            Language: CodeLanguage.CSharp,
            Description: "C# source sample demonstrating completion keywords, identifiers, and static notes.",
            Content:
"""
using System;
using System.Collections.Generic;
using System.Linq;

namespace Demo.Analytics;

public sealed record OrderLine(string Region, string Category, decimal Total);

public static class OrderAggregator
{
    // TODO: Add currency normalization before grouping totals
    public static IReadOnlyDictionary<string, decimal> SumByRegion(IEnumerable<OrderLine> orders)
    {
        ArgumentNullException.ThrowIfNull(orders);

        return orders
            .GroupBy(o => o.Region, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.Sum(item => item.Total),
                StringComparer.OrdinalIgnoreCase);
    }
}
""")
    };

    public static CodeStarterTemplate FindById(string id) =>
        All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}
