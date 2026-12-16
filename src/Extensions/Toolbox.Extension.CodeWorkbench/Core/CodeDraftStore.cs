using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Toolbox.Extension.CodeWorkbench.Core;

/// <summary>
/// Persists named and unsaved code drafts along with their saved baselines under
/// <c>%LocalAppData%\WinUIToolbox\code-drafts\</c> with full UTF-8 Unicode and CRLF/LF fidelity.
/// </summary>
public sealed class CodeDraftStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string StoreDirectory { get; }

    public CodeDraftStore(string? storeDirectory = null)
    {
        StoreDirectory = string.IsNullOrWhiteSpace(storeDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WinUIToolbox",
                "code-drafts")
            : storeDirectory;
    }

    public CodeDraft CreateNew(
        string title,
        CodeLanguage language,
        string initialContent = "",
        string? filePath = null,
        string? savedBaseline = null)
    {
        string content = initialContent ?? string.Empty;
        var draft = new CodeDraft
        {
            Id = "draft-" + Guid.NewGuid().ToString("N")[..12],
            Title = string.IsNullOrWhiteSpace(title) ? $"Untitled{language.GetDefaultExtension()}" : title.Trim(),
            FilePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath,
            Language = language,
            SavedBaseline = savedBaseline ?? content,
            CurrentContent = content,
            UpdatedUtc = DateTimeOffset.UtcNow
        };

        Save(draft);
        return draft;
    }

    public void Save(CodeDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (string.IsNullOrWhiteSpace(draft.Id))
        {
            draft.Id = "draft-" + Guid.NewGuid().ToString("N")[..12];
        }

        draft.UpdatedUtc = DateTimeOffset.UtcNow;
        Directory.CreateDirectory(StoreDirectory);

        string targetPath = GetDraftPath(draft.Id);
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";

        string json = JsonSerializer.Serialize(draft, JsonOptions);
        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, targetPath, overwrite: true);
    }

    public CodeDraft? Load(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        string path = GetDraftPath(id);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonSerializer.Deserialize<CodeDraft>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public IReadOnlyList<CodeDraft> LoadAll()
    {
        if (!Directory.Exists(StoreDirectory))
        {
            return Array.Empty<CodeDraft>();
        }

        var drafts = new List<CodeDraft>();
        foreach (string file in Directory.EnumerateFiles(StoreDirectory, "*.draft.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                string json = File.ReadAllText(file, Encoding.UTF8);
                CodeDraft? draft = JsonSerializer.Deserialize<CodeDraft>(json, JsonOptions);
                if (draft is not null && !string.IsNullOrWhiteSpace(draft.Id))
                {
                    drafts.Add(draft);
                }
            }
            catch
            {
                // Skip unreadable/corrupted draft files gracefully.
            }
        }

        return drafts
            .OrderByDescending(d => d.UpdatedUtc)
            .ToList();
    }

    public bool Delete(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        string path = GetDraftPath(id);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    public CodeDraft RevertToBaseline(CodeDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        draft.CurrentContent = draft.SavedBaseline;
        Save(draft);
        return draft;
    }

    private string GetDraftPath(string id)
    {
        var sb = new StringBuilder(id.Length);
        foreach (char c in id)
        {
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        string safeId = sb.Length > 0 ? sb.ToString() : "draft";
        return Path.Combine(StoreDirectory, safeId + ".draft.json");
    }
}
