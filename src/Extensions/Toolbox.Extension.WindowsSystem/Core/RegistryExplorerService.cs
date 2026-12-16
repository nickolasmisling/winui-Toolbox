using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Toolbox.Extension.WindowsSystem.Core;

/// <summary>
/// Safe, pure-.NET Windows Registry browser, bounded recursive searcher, .reg exporter,
/// and guarded HKCU-only mutation helper. Never writes to HKLM, HKCR, HKU, or HKCC.
/// </summary>
public sealed class RegistryExplorerService
{
    public static readonly IReadOnlyList<RegistryBookmark> DefaultBookmarks =
    [
        new RegistryBookmark(
            "User Environment",
            RegistryHiveKind.HKCU,
            "Environment",
            "Per-user environment variables (PATH, TEMP, custom keys)"),
        new RegistryBookmark(
            "User Software",
            RegistryHiveKind.HKCU,
            "Software",
            "Per-user application settings and preferences"),
        new RegistryBookmark(
            "Windows CurrentVersion",
            RegistryHiveKind.HKLM,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion",
            "System paths, Run startup entries, and Windows configuration"),
        new RegistryBookmark(
            "Installed Apps (Uninstall)",
            RegistryHiveKind.HKLM,
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            "Machine-wide 64-bit installed application registry entries"),
        new RegistryBookmark(
            "Hardware Device Enum",
            RegistryHiveKind.HKLM,
            @"SYSTEM\CurrentControlSet\Enum",
            "Plug-and-Play device tree enumerated by Windows")
    ];

    public static RegistryHive ToWin32Hive(RegistryHiveKind hive) => hive switch
    {
        RegistryHiveKind.HKCU => RegistryHive.CurrentUser,
        RegistryHiveKind.HKLM => RegistryHive.LocalMachine,
        RegistryHiveKind.HKCR => RegistryHive.ClassesRoot,
        RegistryHiveKind.HKU => RegistryHive.Users,
        RegistryHiveKind.HKCC => RegistryHive.CurrentConfig,
        _ => RegistryHive.CurrentUser
    };

    public static string NormalizeSubKeyPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        string cleaned = path.Trim().Replace('/', '\\');
        while (cleaned.Contains(@"\\", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace(@"\\", @"\", StringComparison.Ordinal);
        }

        return cleaned.Trim('\\');
    }

    public static bool TryParseFullPath(string? input, out RegistryHiveKind hive, out string subKeyPath)
    {
        hive = RegistryHiveKind.HKCU;
        subKeyPath = string.Empty;

        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string cleaned = input.Trim().Replace('/', '\\').Trim('\\');
        // Handle "Computer\HKEY_..." prefix copied from regedit.exe
        if (cleaned.StartsWith(@"Computer\", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[@"Computer\".Length..];
        }

        int slashIdx = cleaned.IndexOf('\\');
        string head = slashIdx < 0 ? cleaned : cleaned[..slashIdx];
        if (!RegistryHiveKindExtensions.TryParse(head, out hive))
        {
            return false;
        }

        subKeyPath = slashIdx < 0 ? string.Empty : NormalizeSubKeyPath(cleaned[(slashIdx + 1)..]);
        return true;
    }

    public static string GetParentPath(string? subKeyPath)
    {
        string normalized = NormalizeSubKeyPath(subKeyPath);
        if (string.IsNullOrEmpty(normalized))
        {
            return string.Empty;
        }

        int lastSlash = normalized.LastIndexOf('\\');
        return lastSlash < 0 ? string.Empty : normalized[..lastSlash];
    }

    public static string BuildFullPath(RegistryHiveKind hive, string? subKeyPath)
    {
        string normalized = NormalizeSubKeyPath(subKeyPath);
        return string.IsNullOrEmpty(normalized)
            ? hive.ToShortName()
            : $"{hive.ToShortName()}\\{normalized}";
    }

    public static string BuildFullLongPath(RegistryHiveKind hive, string? subKeyPath)
    {
        string normalized = NormalizeSubKeyPath(subKeyPath);
        return string.IsNullOrEmpty(normalized)
            ? hive.ToFullName()
            : $"{hive.ToFullName()}\\{normalized}";
    }

    public RegistryBrowseResult BrowseKey(RegistryHiveKind hive, string? subKeyPath)
    {
        string normalized = NormalizeSubKeyPath(subKeyPath);
        string fullPath = BuildFullPath(hive, normalized);

        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(ToWin32Hive(hive), RegistryView.Default);
            if (string.IsNullOrEmpty(normalized))
            {
                return ReadOpenKey(hive, normalized, baseKey);
            }

            using RegistryKey? targetKey = baseKey.OpenSubKey(normalized, writable: false);
            if (targetKey is null)
            {
                return new RegistryBrowseResult(
                    hive,
                    normalized,
                    fullPath,
                    Array.Empty<RegistryNodeInfo>(),
                    Array.Empty<RegistryValueItem>(),
                    AccessDenied: false,
                    ErrorMessage: $"Key not found: {fullPath}",
                    IsWritable: hive.IsSafeWritable());
            }

            return ReadOpenKey(hive, normalized, targetKey);
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            return new RegistryBrowseResult(
                hive,
                normalized,
                fullPath,
                Array.Empty<RegistryNodeInfo>(),
                Array.Empty<RegistryValueItem>(),
                AccessDenied: true,
                ErrorMessage: $"Access denied: {ex.Message}",
                IsWritable: hive.IsSafeWritable());
        }
        catch (Exception ex)
        {
            return new RegistryBrowseResult(
                hive,
                normalized,
                fullPath,
                Array.Empty<RegistryNodeInfo>(),
                Array.Empty<RegistryValueItem>(),
                AccessDenied: false,
                ErrorMessage: ex.Message,
                IsWritable: hive.IsSafeWritable());
        }
    }

    private static RegistryBrowseResult ReadOpenKey(RegistryHiveKind hive, string normalizedPath, RegistryKey key)
    {
        string fullPath = BuildFullPath(hive, normalizedPath);
        var subKeys = new List<RegistryNodeInfo>();
        var values = new List<RegistryValueItem>();

        string[] subKeyNames;
        try
        {
            subKeyNames = key.GetSubKeyNames();
            Array.Sort(subKeyNames, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            return new RegistryBrowseResult(
                hive,
                normalizedPath,
                fullPath,
                Array.Empty<RegistryNodeInfo>(),
                Array.Empty<RegistryValueItem>(),
                AccessDenied: true,
                ErrorMessage: $"Access denied reading subkeys: {ex.Message}",
                IsWritable: hive.IsSafeWritable());
        }

        // Only probe child subkey/value counts when child count is moderate so huge roots like HKCR stay instant.
        bool probeChildCounts = subKeyNames.Length <= 250;

        foreach (string childName in subKeyNames)
        {
            string childPath = string.IsNullOrEmpty(normalizedPath)
                ? childName
                : $"{normalizedPath}\\{childName}";
            string childFullPath = BuildFullPath(hive, childPath);

            int childSubCount = -1;
            int childValCount = -1;
            bool childDenied = false;
            string? childError = null;

            if (probeChildCounts)
            {
                try
                {
                    using RegistryKey? childKey = key.OpenSubKey(childName, writable: false);
                    if (childKey is not null)
                    {
                        childSubCount = childKey.SubKeyCount;
                        childValCount = childKey.ValueCount;
                    }
                }
                catch (Exception ex) when (IsAccessError(ex))
                {
                    childDenied = true;
                    childError = "Access denied";
                }
                catch
                {
                    // Ignore transient unreadable child metadata.
                }
            }

            subKeys.Add(new RegistryNodeInfo(
                hive,
                childPath,
                childName,
                childFullPath,
                childSubCount,
                childValCount,
                childDenied,
                childError));
        }

        try
        {
            string[] valueNames = key.GetValueNames();
            Array.Sort(valueNames, (a, b) =>
            {
                if (string.IsNullOrEmpty(a)) return string.IsNullOrEmpty(b) ? 0 : -1;
                if (string.IsNullOrEmpty(b)) return 1;
                return StringComparer.OrdinalIgnoreCase.Compare(a, b);
            });

            foreach (string valueName in valueNames)
            {
                try
                {
                    RegistryValueKind kind = key.GetValueKind(valueName);
                    object? raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    values.Add(new RegistryValueItem(
                        valueName,
                        FormatKindName(kind),
                        FormatValueData(kind, raw),
                        raw));
                }
                catch (Exception ex) when (IsAccessError(ex))
                {
                    values.Add(new RegistryValueItem(valueName, "REG_UNKNOWN", $"<Access denied: {ex.Message}>"));
                }
                catch (Exception ex)
                {
                    values.Add(new RegistryValueItem(valueName, "REG_UNKNOWN", $"<Error: {ex.Message}>"));
                }
            }
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            return new RegistryBrowseResult(
                hive,
                normalizedPath,
                fullPath,
                subKeys,
                values,
                AccessDenied: true,
                ErrorMessage: $"Access denied reading values: {ex.Message}",
                IsWritable: hive.IsSafeWritable());
        }

        return new RegistryBrowseResult(
            hive,
            normalizedPath,
            fullPath,
            subKeys,
            values,
            AccessDenied: false,
            ErrorMessage: null,
            IsWritable: hive.IsSafeWritable());
    }

    public IReadOnlyList<RegistrySearchHit> Search(
        RegistryHiveKind hive,
        string? startSubKeyPath,
        string query,
        int maxResults = 150,
        int maxNodesVisited = 4000,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<RegistrySearchHit>();
        }

        string needle = query.Trim();
        string normalizedStart = NormalizeSubKeyPath(startSubKeyPath);
        maxResults = Math.Clamp(maxResults, 1, 1000);
        maxNodesVisited = Math.Clamp(maxNodesVisited, 10, 25000);

        var results = new List<RegistrySearchHit>();
        var queue = new Queue<string>();
        queue.Enqueue(normalizedStart);
        int visited = 0;

        try
        {
            using RegistryKey baseKey = RegistryKey.OpenBaseKey(ToWin32Hive(hive), RegistryView.Default);

            while (queue.Count > 0 && results.Count < maxResults && visited < maxNodesVisited)
            {
                ct.ThrowIfCancellationRequested();

                string currentPath = queue.Dequeue();
                visited++;

                RegistryKey? opened = null;
                bool disposeOpened = false;
                try
                {
                    if (string.IsNullOrEmpty(currentPath))
                    {
                        opened = baseKey;
                    }
                    else
                    {
                        opened = baseKey.OpenSubKey(currentPath, writable: false);
                        disposeOpened = true;
                    }

                    if (opened is null)
                    {
                        continue;
                    }

                    string fullPath = BuildFullPath(hive, currentPath);
                    string leafName = string.IsNullOrEmpty(currentPath)
                        ? hive.ToShortName()
                        : currentPath[(currentPath.LastIndexOf('\\') + 1)..];

                    // Match key name (skip root node itself unless it matches)
                    if (!string.IsNullOrEmpty(currentPath) &&
                        leafName.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add(new RegistrySearchHit(
                            hive,
                            currentPath,
                            fullPath,
                            ValueName: null,
                            ValueKind: null,
                            MatchSummary: $"Key: {leafName}",
                            IsKeyMatch: true));

                        if (results.Count >= maxResults)
                        {
                            break;
                        }
                    }

                    // Match value names & formatted data
                    string[] valueNames;
                    try
                    {
                        valueNames = opened.GetValueNames();
                    }
                    catch
                    {
                        valueNames = Array.Empty<string>();
                    }

                    foreach (string valueName in valueNames)
                    {
                        if (ct.IsCancellationRequested || results.Count >= maxResults)
                        {
                            break;
                        }

                        try
                        {
                            RegistryValueKind kind = opened.GetValueKind(valueName);
                            object? raw = opened.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                            string formatted = FormatValueData(kind, raw);
                            string displayName = string.IsNullOrEmpty(valueName) ? "(Default)" : valueName;

                            if (displayName.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
                                formatted.Contains(needle, StringComparison.OrdinalIgnoreCase))
                            {
                                string preview = formatted.Length > 120 ? formatted[..120] + "…" : formatted;
                                results.Add(new RegistrySearchHit(
                                    hive,
                                    currentPath,
                                    fullPath,
                                    displayName,
                                    FormatKindName(kind),
                                    $"{displayName} = {preview}",
                                    IsKeyMatch: false));
                            }
                        }
                        catch
                        {
                            // Ignore unreadable value.
                        }
                    }

                    if (results.Count >= maxResults)
                    {
                        break;
                    }

                    // Enqueue subkeys for bounded BFS
                    string[] children;
                    try
                    {
                        children = opened.GetSubKeyNames();
                    }
                    catch
                    {
                        children = Array.Empty<string>();
                    }

                    foreach (string child in children)
                    {
                        if (visited + queue.Count >= maxNodesVisited)
                        {
                            break;
                        }

                        string childPath = string.IsNullOrEmpty(currentPath)
                            ? child
                            : $"{currentPath}\\{child}";
                        queue.Enqueue(childPath);
                    }
                }
                catch (Exception ex) when (IsAccessError(ex))
                {
                    // Skip protected subkey gracefully.
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // Skip unreadable subkey.
                }
                finally
                {
                    if (disposeOpened)
                    {
                        opened?.Dispose();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Return partial results gathered prior to cancellation.
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            // Ignore top-level access error.
        }

        return results;
    }

    public string ExportKeyToRegFormat(
        RegistryHiveKind hive,
        string? subKeyPath,
        bool includeSubKeys = false,
        int maxSubKeys = 100)
    {
        string normalized = NormalizeSubKeyPath(subKeyPath);
        var sb = new StringBuilder();
        sb.AppendLine("Windows Registry Editor Version 5.00");
        sb.AppendLine();

        using RegistryKey baseKey = RegistryKey.OpenBaseKey(ToWin32Hive(hive), RegistryView.Default);
        if (string.IsNullOrEmpty(normalized))
        {
            AppendKeySection(sb, hive, normalized, baseKey, includeSubKeys, ref maxSubKeys);
        }
        else
        {
            using RegistryKey? targetKey = baseKey.OpenSubKey(normalized, writable: false);
            if (targetKey is null)
            {
                sb.AppendLine($"; Key not found: {BuildFullLongPath(hive, normalized)}");
                return sb.ToString();
            }

            AppendKeySection(sb, hive, normalized, targetKey, includeSubKeys, ref maxSubKeys);
        }

        return sb.ToString();
    }

    private static void AppendKeySection(
        StringBuilder sb,
        RegistryHiveKind hive,
        string subKeyPath,
        RegistryKey key,
        bool includeSubKeys,
        ref int remainingSubKeys)
    {
        string fullLongPath = BuildFullLongPath(hive, subKeyPath);
        var values = new List<RegistryValueItem>();

        try
        {
            string[] valueNames = key.GetValueNames();
            Array.Sort(valueNames, (a, b) =>
            {
                if (string.IsNullOrEmpty(a)) return string.IsNullOrEmpty(b) ? 0 : -1;
                if (string.IsNullOrEmpty(b)) return 1;
                return StringComparer.OrdinalIgnoreCase.Compare(a, b);
            });

            foreach (string valueName in valueNames)
            {
                try
                {
                    RegistryValueKind kind = key.GetValueKind(valueName);
                    object? raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    values.Add(new RegistryValueItem(valueName, FormatKindName(kind), FormatValueData(kind, raw), raw));
                }
                catch
                {
                    // Skip unreadable value in export.
                }
            }
        }
        catch
        {
            sb.AppendLine($"; Access denied reading {fullLongPath}");
            sb.AppendLine();
            return;
        }

        sb.Append(FormatKeySectionToRegText(fullLongPath, values));

        if (!includeSubKeys || remainingSubKeys <= 0)
        {
            return;
        }

        string[] children;
        try
        {
            children = key.GetSubKeyNames();
            Array.Sort(children, StringComparer.OrdinalIgnoreCase);
        }
        catch
        {
            return;
        }

        foreach (string child in children)
        {
            if (remainingSubKeys <= 0)
            {
                sb.AppendLine("; Export truncated at maximum subkey limit.");
                break;
            }

            remainingSubKeys--;
            string childPath = string.IsNullOrEmpty(subKeyPath) ? child : $"{subKeyPath}\\{child}";
            try
            {
                using RegistryKey? childKey = key.OpenSubKey(child, writable: false);
                if (childKey is not null)
                {
                    AppendKeySection(sb, hive, childPath, childKey, includeSubKeys, ref remainingSubKeys);
                }
            }
            catch
            {
                sb.AppendLine($"; Skipped protected subkey: {BuildFullLongPath(hive, childPath)}");
                sb.AppendLine();
            }
        }
    }

    /// <summary>
    /// Formats a full .reg document for a single key and its values (pure, unit-testable).
    /// </summary>
    public static string FormatKeyToRegText(string fullHiveKeyPath, IReadOnlyList<RegistryValueItem> values)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Windows Registry Editor Version 5.00");
        sb.AppendLine();
        sb.Append(FormatKeySectionToRegText(fullHiveKeyPath, values));
        return sb.ToString();
    }

    private static string FormatKeySectionToRegText(string fullHiveKeyPath, IReadOnlyList<RegistryValueItem> values)
    {
        var sb = new StringBuilder();
        sb.Append('[').Append(fullHiveKeyPath).AppendLine("]");

        foreach (RegistryValueItem item in values)
        {
            string lhs = string.IsNullOrEmpty(item.Name)
                ? "@"
                : $"\"{EscapeRegString(item.Name)}\"";

            string rhs = FormatRegValueRhs(item);
            sb.Append(lhs).Append('=').AppendLine(rhs);
        }

        sb.AppendLine();
        return sb.ToString();
    }

    private static string FormatRegValueRhs(RegistryValueItem item)
    {
        switch (item.Kind)
        {
            case "REG_SZ":
                return $"\"{EscapeRegString(item.RawValue?.ToString() ?? item.DisplayData)}\"";

            case "REG_DWORD":
            {
                uint dwordVal = item.RawValue switch
                {
                    int i => unchecked((uint)i),
                    uint u => u,
                    long l => unchecked((uint)l),
                    _ => 0u
                };
                return $"dword:{dwordVal:x8}";
            }

            case "REG_QWORD":
            {
                ulong qwordVal = item.RawValue switch
                {
                    long l => unchecked((ulong)l),
                    ulong ul => ul,
                    int i => unchecked((ulong)i),
                    _ => 0UL
                };
                byte[] bytes = BitConverter.GetBytes(qwordVal);
                return FormatRegHex("hex(b):", bytes);
            }

            case "REG_BINARY":
            {
                byte[] bytes = item.RawValue as byte[] ?? Array.Empty<byte>();
                return FormatRegHex("hex:", bytes);
            }

            case "REG_EXPAND_SZ":
            {
                string text = item.RawValue?.ToString() ?? item.DisplayData;
                byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
                return FormatRegHex("hex(2):", bytes);
            }

            case "REG_MULTI_SZ":
            {
                string[] lines = item.RawValue as string[] ?? Array.Empty<string>();
                string joined = lines.Length == 0 ? "\0" : string.Join('\0', lines) + "\0\0";
                byte[] bytes = Encoding.Unicode.GetBytes(joined);
                return FormatRegHex("hex(7):", bytes);
            }

            default:
                return $"\"{EscapeRegString(item.DisplayData)}\"";
        }
    }

    private static string FormatRegHex(string prefix, byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return prefix;
        }

        var sb = new StringBuilder(prefix.Length + bytes.Length * 3);
        sb.Append(prefix);
        int lineLen = prefix.Length;

        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
                lineLen++;
                if (lineLen >= 75)
                {
                    sb.AppendLine("\\");
                    sb.Append("  ");
                    lineLen = 2;
                }
            }

            sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
            lineLen += 2;
        }

        return sb.ToString();
    }

    private static string EscapeRegString(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
    }

    /// <summary>
    /// Guarded HKCU-only value writer. Explicitly refuses writes to HKLM, HKCR, HKU, and HKCC.
    /// </summary>
    public RegistryWriteResult SetHkcuValue(
        RegistryHiveKind hive,
        string subKeyPath,
        string valueName,
        string valueKind,
        string rawInput,
        bool createKeyIfMissing = false)
    {
        if (!hive.IsSafeWritable())
        {
            return new RegistryWriteResult(
                false,
                $"Write blocked for safety: {hive.ToShortName()} is read-only. Only HKCU (HKEY_CURRENT_USER) writes are permitted.");
        }

        string normalized = NormalizeSubKeyPath(subKeyPath);
        if (string.IsNullOrEmpty(normalized))
        {
            return new RegistryWriteResult(false, "Cannot write directly to the HKCU hive root. Select a subkey first.");
        }

        if (!TryParseEditableValue(valueKind, rawInput, out RegistryValueKind win32Kind, out object parsedValue, out string? parseError))
        {
            return new RegistryWriteResult(false, parseError ?? "Invalid value format.");
        }

        try
        {
            using RegistryKey? key = createKeyIfMissing
                ? Registry.CurrentUser.CreateSubKey(normalized, writable: true)
                : Registry.CurrentUser.OpenSubKey(normalized, writable: true);

            if (key is null)
            {
                return new RegistryWriteResult(false, $"HKCU subkey not found: HKCU\\{normalized}");
            }

            key.SetValue(valueName ?? string.Empty, parsedValue, win32Kind);
            string displayName = string.IsNullOrEmpty(valueName) ? "(Default)" : valueName;
            return new RegistryWriteResult(true, $"Saved {displayName} ({FormatKindName(win32Kind)}) in HKCU\\{normalized}.");
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            return new RegistryWriteResult(false, $"Access denied writing HKCU\\{normalized}: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new RegistryWriteResult(false, $"Failed to save registry value: {ex.Message}");
        }
    }

    /// <summary>
    /// Guarded HKCU-only value deletion. Explicitly refuses non-HKCU hives.
    /// </summary>
    public RegistryWriteResult DeleteHkcuValue(RegistryHiveKind hive, string subKeyPath, string valueName)
    {
        if (!hive.IsSafeWritable())
        {
            return new RegistryWriteResult(
                false,
                $"Delete blocked for safety: {hive.ToShortName()} is read-only. Only HKCU writes are permitted.");
        }

        string normalized = NormalizeSubKeyPath(subKeyPath);
        if (string.IsNullOrEmpty(normalized))
        {
            return new RegistryWriteResult(false, "Cannot delete values directly from the HKCU hive root.");
        }

        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(normalized, writable: true);
            if (key is null)
            {
                return new RegistryWriteResult(false, $"HKCU subkey not found: HKCU\\{normalized}");
            }

            key.DeleteValue(valueName ?? string.Empty, throwOnMissingValue: false);
            string displayName = string.IsNullOrEmpty(valueName) ? "(Default)" : valueName;
            return new RegistryWriteResult(true, $"Deleted value '{displayName}' from HKCU\\{normalized}.");
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            return new RegistryWriteResult(false, $"Access denied deleting value: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new RegistryWriteResult(false, $"Failed to delete registry value: {ex.Message}");
        }
    }

    /// <summary>
    /// Guarded HKCU-only subkey creation. Explicitly refuses non-HKCU hives.
    /// </summary>
    public RegistryWriteResult CreateHkcuSubKey(RegistryHiveKind hive, string parentSubKeyPath, string newSubKeyName)
    {
        if (!hive.IsSafeWritable())
        {
            return new RegistryWriteResult(
                false,
                $"Create blocked for safety: {hive.ToShortName()} is read-only. Only HKCU writes are permitted.");
        }

        string cleanChild = NormalizeSubKeyPath(newSubKeyName);
        if (string.IsNullOrWhiteSpace(cleanChild))
        {
            return new RegistryWriteResult(false, "Subkey name cannot be empty.");
        }

        string normalizedParent = NormalizeSubKeyPath(parentSubKeyPath);
        string fullSubPath = string.IsNullOrEmpty(normalizedParent)
            ? cleanChild
            : $"{normalizedParent}\\{cleanChild}";

        try
        {
            using RegistryKey? created = Registry.CurrentUser.CreateSubKey(fullSubPath, writable: true);
            if (created is null)
            {
                return new RegistryWriteResult(false, $"Could not create HKCU\\{fullSubPath}.");
            }

            return new RegistryWriteResult(true, $"Created HKCU\\{fullSubPath}.");
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            return new RegistryWriteResult(false, $"Access denied creating key: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new RegistryWriteResult(false, $"Failed to create subkey: {ex.Message}");
        }
    }

    /// <summary>
    /// Guarded HKCU-only subkey deletion (never allows deleting root or top-level OS keys like Environment/Software).
    /// </summary>
    public RegistryWriteResult DeleteHkcuSubKey(RegistryHiveKind hive, string subKeyPath)
    {
        if (!hive.IsSafeWritable())
        {
            return new RegistryWriteResult(
                false,
                $"Delete blocked for safety: {hive.ToShortName()} is read-only. Only HKCU writes are permitted.");
        }

        string normalized = NormalizeSubKeyPath(subKeyPath);
        if (string.IsNullOrEmpty(normalized) || !normalized.Contains('\\', StringComparison.Ordinal))
        {
            return new RegistryWriteResult(
                false,
                "Delete blocked for safety: refusing to delete hive root or top-level HKCU container key.");
        }

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(normalized, throwOnMissingSubKey: false);
            return new RegistryWriteResult(true, $"Deleted HKCU\\{normalized}.");
        }
        catch (Exception ex) when (IsAccessError(ex))
        {
            return new RegistryWriteResult(false, $"Access denied deleting subkey: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new RegistryWriteResult(false, $"Failed to delete subkey: {ex.Message}");
        }
    }

    public static bool TryParseEditableValue(
        string valueKind,
        string rawInput,
        out RegistryValueKind kind,
        out object parsedValue,
        out string? error)
    {
        error = null;
        string normalizedKind = (valueKind ?? "REG_SZ").Trim().ToUpperInvariant();
        string text = rawInput ?? string.Empty;

        switch (normalizedKind)
        {
            case "REG_SZ":
                kind = RegistryValueKind.String;
                parsedValue = text;
                return true;

            case "REG_EXPAND_SZ":
                kind = RegistryValueKind.ExpandString;
                parsedValue = text;
                return true;

            case "REG_MULTI_SZ":
                kind = RegistryValueKind.MultiString;
                parsedValue = text
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries);
                return true;

            case "REG_DWORD":
            {
                kind = RegistryValueKind.DWord;
                parsedValue = 0;
                string trimmed = text.Trim();
                bool ok = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? uint.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hexVal)
                        && SetOut(unchecked((int)hexVal), out parsedValue)
                    : uint.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint decVal)
                        && SetOut(unchecked((int)decVal), out parsedValue);

                if (!ok)
                {
                    if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int signedVal))
                    {
                        parsedValue = signedVal;
                        return true;
                    }

                    error = "REG_DWORD must be a 32-bit integer (e.g. 42 or 0x0000002A).";
                    return false;
                }

                return true;
            }

            case "REG_QWORD":
            {
                kind = RegistryValueKind.QWord;
                parsedValue = 0L;
                string trimmed = text.Trim();
                bool ok = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? ulong.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hexVal)
                        && SetOut(unchecked((long)hexVal), out parsedValue)
                    : ulong.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong decVal)
                        && SetOut(unchecked((long)decVal), out parsedValue);

                if (!ok)
                {
                    if (long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long signedVal))
                    {
                        parsedValue = signedVal;
                        return true;
                    }

                    error = "REG_QWORD must be a 64-bit integer (e.g. 1024 or 0x400).";
                    return false;
                }

                return true;
            }

            case "REG_BINARY":
            {
                kind = RegistryValueKind.Binary;
                string[] tokens = text.Split([' ', ',', '-', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries);
                var bytes = new List<byte>(tokens.Length);
                foreach (string token in tokens)
                {
                    string clean = token.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? token[2..] : token;
                    if (!byte.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                    {
                        parsedValue = Array.Empty<byte>();
                        error = $"Invalid hex byte '{token}' for REG_BINARY (expected e.g. '01 A4 FF').";
                        return false;
                    }
                    bytes.Add(b);
                }

                parsedValue = bytes.ToArray();
                return true;
            }

            default:
                kind = RegistryValueKind.String;
                parsedValue = text;
                error = $"Unsupported value type '{valueKind}'.";
                return false;
        }
    }

    private static bool SetOut(object val, out object target)
    {
        target = val;
        return true;
    }

    public static string FormatKindName(RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.String => "REG_SZ",
        RegistryValueKind.ExpandString => "REG_EXPAND_SZ",
        RegistryValueKind.Binary => "REG_BINARY",
        RegistryValueKind.DWord => "REG_DWORD",
        RegistryValueKind.MultiString => "REG_MULTI_SZ",
        RegistryValueKind.QWord => "REG_QWORD",
        RegistryValueKind.None => "REG_NONE",
        _ => "REG_UNKNOWN"
    };

    public static string FormatValueData(RegistryValueKind kind, object? raw)
    {
        if (raw is null)
        {
            return "(value not set)";
        }

        switch (kind)
        {
            case RegistryValueKind.String:
            case RegistryValueKind.ExpandString:
                return raw.ToString() ?? string.Empty;

            case RegistryValueKind.DWord:
            {
                uint u = raw switch
                {
                    int i => unchecked((uint)i),
                    uint ui => ui,
                    _ => Convert.ToUInt32(raw, CultureInfo.InvariantCulture)
                };
                return $"0x{u:x8} ({u})";
            }

            case RegistryValueKind.QWord:
            {
                ulong ul = raw switch
                {
                    long l => unchecked((ulong)l),
                    ulong u => u,
                    _ => Convert.ToUInt64(raw, CultureInfo.InvariantCulture)
                };
                return $"0x{ul:x16} ({ul})";
            }

            case RegistryValueKind.Binary:
            {
                if (raw is not byte[] bytes)
                {
                    return raw.ToString() ?? string.Empty;
                }

                if (bytes.Length == 0)
                {
                    return "(zero-length binary value)";
                }

                int previewCount = Math.Min(bytes.Length, 48);
                var sb = new StringBuilder(previewCount * 3 + 24);
                for (int i = 0; i < previewCount; i++)
                {
                    if (i > 0) sb.Append(' ');
                    sb.Append(bytes[i].ToString("X2", CultureInfo.InvariantCulture));
                }

                if (bytes.Length > previewCount)
                {
                    sb.Append($" … ({bytes.Length} bytes)");
                }

                return sb.ToString();
            }

            case RegistryValueKind.MultiString:
            {
                if (raw is string[] arr)
                {
                    return arr.Length == 0 ? "(empty multi-string)" : string.Join(" | ", arr);
                }

                return raw.ToString() ?? string.Empty;
            }

            default:
                return raw.ToString() ?? string.Empty;
        }
    }

    public static string FormatEditableRawInput(RegistryValueItem item)
    {
        return item.Kind switch
        {
            "REG_SZ" or "REG_EXPAND_SZ" => item.RawValue?.ToString() ?? item.DisplayData,
            "REG_DWORD" => item.RawValue is int i ? unchecked((uint)i).ToString(CultureInfo.InvariantCulture) : "0",
            "REG_QWORD" => item.RawValue is long l ? unchecked((ulong)l).ToString(CultureInfo.InvariantCulture) : "0",
            "REG_MULTI_SZ" => item.RawValue is string[] lines ? string.Join(Environment.NewLine, lines) : item.DisplayData,
            "REG_BINARY" => item.RawValue is byte[] bytes
                ? string.Join(' ', bytes.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)))
                : string.Empty,
            _ => item.DisplayData
        };
    }

    private static bool IsAccessError(Exception ex) =>
        ex is SecurityException or UnauthorizedAccessException;
}
