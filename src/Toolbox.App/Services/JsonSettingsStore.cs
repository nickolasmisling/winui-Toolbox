using System.Text.Json;
using Toolbox.Contracts;

namespace Toolbox.App.Services;

/// <summary>
/// Thread-safe JSON-backed settings store persisted at <c>%LocalAppData%\WinUIToolbox\settings.json</c>.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly string _settingsFilePath;
    private Dictionary<string, Dictionary<string, JsonElement>> _data = new(StringComparer.OrdinalIgnoreCase);

    public JsonSettingsStore(string? settingsFilePath = null)
    {
        _settingsFilePath = settingsFilePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinUIToolbox",
            "settings.json");

        Load();
    }

    public event Action<string, string>? SettingsChanged;

    public string SettingsFilePath => _settingsFilePath;

    public T? Get<T>(string extensionId, string key, T? defaultValue = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extensionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        lock (_sync)
        {
            if (!_data.TryGetValue(extensionId, out var section) ||
                !section.TryGetValue(key, out var element))
            {
                return defaultValue;
            }

            try
            {
                return element.Deserialize<T>(JsonOptions);
            }
            catch
            {
                return defaultValue;
            }
        }
    }

    public void Set<T>(string extensionId, string key, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extensionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        lock (_sync)
        {
            if (!_data.TryGetValue(extensionId, out var section))
            {
                section = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                _data[extensionId] = section;
            }

            section[key] = JsonSerializer.SerializeToElement(value, JsonOptions);
            SaveLocked();
        }

        SettingsChanged?.Invoke(extensionId, key);
    }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> GetAllSettingsSnapshot()
    {
        lock (_sync)
        {
            var result = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (extId, section) in _data.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                var copy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (key, value) in section.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
                {
                    copy[key] = value.ValueKind == JsonValueKind.String
                        ? value.GetString() ?? string.Empty
                        : value.GetRawText();
                }
                result[extId] = copy;
            }
            return result;
        }
    }

    private void Load()
    {
        lock (_sync)
        {
            if (!File.Exists(_settingsFilePath))
            {
                return;
            }

            try
            {
                var json = File.ReadAllText(_settingsFilePath);
                var loaded = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, JsonElement>>>(json, JsonOptions);
                if (loaded is not null)
                {
                    _data = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (extId, entries) in loaded)
                    {
                        _data[extId] = new Dictionary<string, JsonElement>(entries, StringComparer.OrdinalIgnoreCase);
                    }
                }
            }
            catch
            {
                _data = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    private void SaveLocked()
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(_data, JsonOptions);
            var tempPath = _settingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _settingsFilePath, overwrite: true);
        }
        catch
        {
            // Ignore IO errors when writing settings (e.g. read-only profile).
        }
    }
}
