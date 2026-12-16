using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Toolbox.Extension.DiagramStudio.Core;

/// <summary>
/// Persists user-saved Mermaid diagrams via JSON string key/value callbacks (wired to <c>ISettingsStore</c>
/// by the extension host). Pure C# with zero WinUI or Contracts dependencies for easy unit testing.
/// </summary>
public sealed class DiagramStore
{
    private const string SavedDiagramsKey = "savedDiagrams";
    private const int MaxSavedDiagrams = 50;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly Func<string, string?>? _loadSetting;
    private readonly Action<string, string>? _saveSetting;
    private List<SavedDiagramItem> _diagrams = new();

    public event Action? StateChanged;

    public DiagramStore(Func<string, string?>? loadSetting = null, Action<string, string>? saveSetting = null)
    {
        _loadSetting = loadSetting;
        _saveSetting = saveSetting;
        Load();
    }

    public IReadOnlyList<SavedDiagramItem> SavedDiagrams =>
        _diagrams.OrderByDescending(d => d.UpdatedUtc).Select(d => d.Clone()).ToArray();

    public SavedDiagramItem? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _diagrams
            .FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
            ?.Clone();
    }

    public SavedDiagramItem SaveDiagram(string? existingId, string name, string code, DiagramKind kind)
    {
        string cleanName = string.IsNullOrWhiteSpace(name) ? "Untitled Diagram" : name.Trim();
        string safeCode = code ?? string.Empty;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        SavedDiagramItem? existing = !string.IsNullOrWhiteSpace(existingId)
            ? _diagrams.FirstOrDefault(d => string.Equals(d.Id, existingId, StringComparison.OrdinalIgnoreCase))
            : null;

        if (existing is not null)
        {
            existing.Name = cleanName;
            existing.Code = safeCode;
            existing.Kind = kind;
            existing.UpdatedUtc = now;
        }
        else
        {
            existing = new SavedDiagramItem
            {
                Id = $"diag-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6]}",
                Name = cleanName,
                Code = safeCode,
                Kind = kind,
                UpdatedUtc = now
            };
            _diagrams.Insert(0, existing);
            if (_diagrams.Count > MaxSavedDiagrams)
            {
                _diagrams.RemoveRange(MaxSavedDiagrams, _diagrams.Count - MaxSavedDiagrams);
            }
        }

        Persist();
        StateChanged?.Invoke();
        return existing.Clone();
    }

    public bool DeleteDiagram(string id)
    {
        int removed = _diagrams.RemoveAll(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return false;
        }

        Persist();
        StateChanged?.Invoke();
        return true;
    }

    private void Load()
    {
        string? raw = _loadSetting?.Invoke(SavedDiagramsKey);
        if (string.IsNullOrWhiteSpace(raw))
        {
            _diagrams = new List<SavedDiagramItem>();
            return;
        }

        try
        {
            List<SavedDiagramItem>? loaded = JsonSerializer.Deserialize<List<SavedDiagramItem>>(raw, JsonOptions);
            _diagrams = loaded?
                .Where(d => !string.IsNullOrWhiteSpace(d.Id))
                .ToList() ?? new List<SavedDiagramItem>();
        }
        catch
        {
            _diagrams = new List<SavedDiagramItem>();
        }
    }

    private void Persist()
    {
        if (_saveSetting is null)
        {
            return;
        }

        try
        {
            string json = JsonSerializer.Serialize(_diagrams, JsonOptions);
            _saveSetting(SavedDiagramsKey, json);
        }
        catch
        {
            // Ignore persistence write errors.
        }
    }
}
