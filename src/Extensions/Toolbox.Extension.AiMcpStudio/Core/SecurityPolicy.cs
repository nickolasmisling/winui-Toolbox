using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Toolbox.Extension.AiMcpStudio.Core;

public enum InvokePermissionMode
{
    ReadOnly = 0,
    AllowInvoke = 1
}

public sealed class SecurityPolicy
{
    public static readonly string[] DefaultDenyPatterns =
    {
        "terminal.*",
        "codeWorkbench.run*",
        "windowsSystem.*registry*",
        "windowsSystem.*write*",
        "windowsSystem.set*",
        "snippetVault.*run*",
        "*.delete*",
        "*.uninstall*"
    };

    private readonly object _gate = new();
    private InvokePermissionMode _mode = InvokePermissionMode.ReadOnly;
    private List<string> _denyPatterns = new(DefaultDenyPatterns);

    public InvokePermissionMode Mode
    {
        get { lock (_gate) return _mode; }
        set { lock (_gate) _mode = value; }
    }

    public IReadOnlyList<string> GetDenyPatterns()
    {
        lock (_gate) return _denyPatterns.ToArray();
    }

    public void SetDenyPatterns(IEnumerable<string> patterns)
    {
        var cleaned = patterns
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        lock (_gate)
        {
            _denyPatterns = cleaned;
        }
    }

    public bool IsDenied(string commandId, out string? matchedPattern)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            matchedPattern = "<empty>";
            return true;
        }

        string[] snapshot;
        lock (_gate)
        {
            snapshot = _denyPatterns.ToArray();
        }

        foreach (string pattern in snapshot)
        {
            if (MatchesWildcard(commandId, pattern))
            {
                matchedPattern = pattern;
                return true;
            }
        }

        matchedPattern = null;
        return false;
    }

    public bool CanInvoke(string commandId, bool isRemoteCaller, out string? denyReason, out string? errorCode)
    {
        if (isRemoteCaller && Mode == InvokePermissionMode.ReadOnly)
        {
            errorCode = "read_only_mode";
            denyReason = "Server is in Read-only mode. Switch to Allow-invoke mode to execute actions.";
            return false;
        }

        if (IsDenied(commandId, out string? pattern))
        {
            errorCode = "command_denied";
            denyReason = $"Command '{commandId}' is blocked by deny-list rule '{pattern}'.";
            return false;
        }

        errorCode = null;
        denyReason = null;
        return true;
    }

    public static bool MatchesWildcard(string input, string pattern)
    {
        string regexPattern = "^" + Regex.Escape(pattern)
            .Replace("\\*", ".*")
            .Replace("\\?", ".") + "$";
        return Regex.IsMatch(input, regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static string RedactArgPreview(string? argJson, string? secretToRedact = null, int maxLength = 160)
    {
        if (string.IsNullOrWhiteSpace(argJson))
        {
            return "(none)";
        }

        string text = argJson.Trim();
        text = RedactSensitiveText(text, secretToRedact);

        if (text.Length > maxLength)
        {
            return text[..(maxLength - 3)] + "...";
        }

        return text;
    }

    public static string RedactSensitiveText(string text, string? secretToRedact = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        string result = text;
        if (!string.IsNullOrEmpty(secretToRedact))
        {
            result = result.Replace(secretToRedact, "[REDACTED]", StringComparison.Ordinal);
        }

        result = Regex.Replace(
            result,
            @"(?i)(authorization|x-studio-token|x-api-key|api-key|bearer)\s*[:=]\s*([^\r\n,""}]+)",
            "$1: [REDACTED]");

        return result;
    }
}

public sealed record AuditLogEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Caller,
    string CommandId,
    string ArgPreview,
    string Status,
    long DurationMs,
    string? ErrorMessage = null);

public sealed class AuditLogService
{
    private readonly object _gate = new();
    private readonly List<AuditLogEntry> _entries = new();
    private readonly int _capacity;
    private long _nextId = 1;

    public event Action<AuditLogEntry>? EntryAdded;

    public AuditLogService(int capacity = 500)
    {
        _capacity = Math.Max(10, capacity);
    }

    public int TotalCount
    {
        get { lock (_gate) return _entries.Count; }
    }

    public AuditLogEntry Record(
        string caller,
        string commandId,
        string? argJson,
        string status,
        long durationMs,
        string? errorMessage = null,
        string? secretToRedact = null)
    {
        var entry = new AuditLogEntry(
            Id: _nextId++,
            TimestampUtc: DateTimeOffset.UtcNow,
            Caller: caller,
            CommandId: commandId,
            ArgPreview: SecurityPolicy.RedactArgPreview(argJson, secretToRedact),
            Status: status,
            DurationMs: durationMs,
            ErrorMessage: errorMessage is null ? null : SecurityPolicy.RedactSensitiveText(errorMessage, secretToRedact));

        lock (_gate)
        {
            _entries.Insert(0, entry);
            if (_entries.Count > _capacity)
            {
                _entries.RemoveAt(_entries.Count - 1);
            }
        }

        EntryAdded?.Invoke(entry);
        return entry;
    }

    public (IReadOnlyList<AuditLogEntry> Items, int Total) GetPage(int page, int size)
    {
        page = Math.Max(1, page);
        size = Math.Clamp(size, 1, 100);

        lock (_gate)
        {
            int total = _entries.Count;
            var items = _entries
                .Skip((page - 1) * size)
                .Take(size)
                .ToArray();
            return (items, total);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}
