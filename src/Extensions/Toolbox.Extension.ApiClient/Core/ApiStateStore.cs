using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Toolbox.Extension.ApiClient.Core;

/// <summary>
/// Manages persistent environments, saved collections, and recent request history
/// using JSON string serialization (cleanly unit-testable and ALC hot-reload safe).
/// </summary>
public sealed class ApiStateStore
{
    private const int MaxHistoryEntries = 40;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true
    };

    private readonly Func<string, string?>? _loadSetting;
    private readonly Action<string, string>? _saveSetting;

    private List<ApiEnvironment> _environments = new();
    private string _activeEnvironmentId = string.Empty;
    private List<ApiCollection> _collections = new();
    private List<RequestHistoryEntry> _history = new();

    public event Action? StateChanged;

    public ApiStateStore(Func<string, string?>? loadSetting = null, Action<string, string>? saveSetting = null)
    {
        _loadSetting = loadSetting;
        _saveSetting = saveSetting;
        Load();
    }

    public IReadOnlyList<ApiEnvironment> Environments => _environments;

    public IReadOnlyList<ApiCollection> Collections => _collections;

    public IReadOnlyList<RequestHistoryEntry> History => _history;

    public ApiEnvironment ActiveEnvironment =>
        _environments.FirstOrDefault(e => string.Equals(e.Id, _activeEnvironmentId, StringComparison.OrdinalIgnoreCase))
        ?? _environments[0];

    public void SetActiveEnvironment(string environmentId)
    {
        ApiEnvironment? found = _environments.FirstOrDefault(e =>
            string.Equals(e.Id, environmentId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(e.Name, environmentId, StringComparison.OrdinalIgnoreCase));

        if (found is null || string.Equals(_activeEnvironmentId, found.Id, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activeEnvironmentId = found.Id;
        Persist("activeEnvironmentId", _activeEnvironmentId);
        NotifyChanged();
    }

    public void SaveEnvironments(List<ApiEnvironment> environments, string? activeEnvironmentId = null)
    {
        if (environments.Count == 0)
        {
            environments = ApiPresets.CreateDefaultEnvironments();
        }

        _environments = environments.Select(NormalizeEnvironment).ToList();

        if (!string.IsNullOrWhiteSpace(activeEnvironmentId) &&
            _environments.Any(e => string.Equals(e.Id, activeEnvironmentId, StringComparison.OrdinalIgnoreCase)))
        {
            _activeEnvironmentId = activeEnvironmentId;
        }
        else if (!_environments.Any(e => string.Equals(e.Id, _activeEnvironmentId, StringComparison.OrdinalIgnoreCase)))
        {
            _activeEnvironmentId = _environments[0].Id;
        }

        PersistJson("environments", _environments);
        Persist("activeEnvironmentId", _activeEnvironmentId);
        NotifyChanged();
    }

    public void SaveRequestToCollection(string collectionName, HttpRequestDefinition request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string trimmedName = string.IsNullOrWhiteSpace(collectionName) ? "My Collection" : collectionName.Trim();
        ApiCollection? collection = _collections.FirstOrDefault(c =>
            string.Equals(c.Name, trimmedName, StringComparison.OrdinalIgnoreCase));

        if (collection is null)
        {
            collection = new ApiCollection { Name = trimmedName };
            _collections.Add(collection);
        }

        HttpRequestDefinition snapshot = request.Clone(preserveId: true);
        if (string.IsNullOrWhiteSpace(snapshot.Id))
        {
            snapshot.Id = Guid.NewGuid().ToString("N");
        }

        int existingIndex = collection.Requests.FindIndex(r =>
            string.Equals(r.Id, snapshot.Id, StringComparison.OrdinalIgnoreCase));

        if (existingIndex >= 0)
        {
            collection.Requests[existingIndex] = snapshot;
        }
        else
        {
            collection.Requests.Insert(0, snapshot);
        }

        PersistJson("collections", _collections);
        NotifyChanged();
    }

    public void DeleteRequestFromCollection(string collectionId, string requestId)
    {
        ApiCollection? collection = _collections.FirstOrDefault(c =>
            string.Equals(c.Id, collectionId, StringComparison.OrdinalIgnoreCase));
        if (collection is null)
        {
            return;
        }

        int removed = collection.Requests.RemoveAll(r =>
            string.Equals(r.Id, requestId, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
        {
            return;
        }

        if (collection.Requests.Count == 0 && _collections.Count > 1)
        {
            _collections.Remove(collection);
        }

        PersistJson("collections", _collections);
        NotifyChanged();
    }

    public void DeleteCollection(string collectionId)
    {
        int removed = _collections.RemoveAll(c =>
            string.Equals(c.Id, collectionId, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            PersistJson("collections", _collections);
            NotifyChanged();
        }
    }

    public void RecordHistory(HttpRequestDefinition request, ApiResponseModel response)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);

        var entry = new RequestHistoryEntry
        {
            Timestamp = response.Timestamp,
            Method = string.IsNullOrWhiteSpace(response.Method) ? request.Method : response.Method,
            Url = request.Url,
            ResolvedUrl = string.IsNullOrWhiteSpace(response.ResolvedUrl) ? request.Url : response.ResolvedUrl,
            StatusCode = response.StatusCode,
            ReasonPhrase = response.ReasonPhrase,
            ElapsedMs = response.ElapsedMs,
            SizeBytes = response.SizeBytes,
            ErrorMessage = response.ErrorMessage,
            RequestSnapshot = request.Clone(preserveId: false)
        };

        _history.Insert(0, entry);
        if (_history.Count > MaxHistoryEntries)
        {
            _history.RemoveRange(MaxHistoryEntries, _history.Count - MaxHistoryEntries);
        }

        PersistJson("history", _history);
        NotifyChanged();
    }

    public void ClearHistory()
    {
        if (_history.Count == 0)
        {
            return;
        }

        _history.Clear();
        PersistJson("history", _history);
        NotifyChanged();
    }

    private void Load()
    {
        List<ApiEnvironment>? loadedEnvs = LoadJson<List<ApiEnvironment>>("environments");
        _environments = loadedEnvs is { Count: > 0 }
            ? loadedEnvs.Select(NormalizeEnvironment).ToList()
            : ApiPresets.CreateDefaultEnvironments();

        string? savedActiveId = _loadSetting?.Invoke("activeEnvironmentId");
        _activeEnvironmentId = !string.IsNullOrWhiteSpace(savedActiveId) &&
                               _environments.Any(e => string.Equals(e.Id, savedActiveId, StringComparison.OrdinalIgnoreCase))
            ? savedActiveId
            : _environments[0].Id;

        List<ApiCollection>? loadedCollections = LoadJson<List<ApiCollection>>("collections");
        _collections = loadedCollections is not null
            ? loadedCollections
            : new List<ApiCollection>
            {
                new()
                {
                    Id = "col-default",
                    Name = "Saved Requests",
                    Requests = new List<HttpRequestDefinition>()
                }
            };

        List<RequestHistoryEntry>? loadedHistory = LoadJson<List<RequestHistoryEntry>>("history");
        _history = loadedHistory ?? new List<RequestHistoryEntry>();
    }

    private static ApiEnvironment NormalizeEnvironment(ApiEnvironment env)
    {
        var normalized = new ApiEnvironment
        {
            Id = string.IsNullOrWhiteSpace(env.Id) ? Guid.NewGuid().ToString("N") : env.Id,
            Name = string.IsNullOrWhiteSpace(env.Name) ? "Environment" : env.Name.Trim(),
            Variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        };

        if (env.Variables is not null)
        {
            foreach (KeyValuePair<string, string> kv in env.Variables)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key))
                {
                    normalized.Variables[kv.Key.Trim()] = kv.Value ?? string.Empty;
                }
            }
        }

        return normalized;
    }

    private T? LoadJson<T>(string key)
    {
        string? raw = _loadSetting?.Invoke(key);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(raw, JsonOptions);
        }
        catch
        {
            return default;
        }
    }

    private void PersistJson<T>(string key, T value)
    {
        if (_saveSetting is null)
        {
            return;
        }

        try
        {
            string json = JsonSerializer.Serialize(value, JsonOptions);
            _saveSetting(key, json);
        }
        catch
        {
            // Ignore persistence errors.
        }
    }

    private void Persist(string key, string value)
    {
        try
        {
            _saveSetting?.Invoke(key, value);
        }
        catch
        {
            // Ignore persistence errors.
        }
    }

    private void NotifyChanged() => StateChanged?.Invoke();
}
