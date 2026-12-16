using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;

namespace Toolbox.Extension.LogInspector.Core;

public sealed class WindowsEventLogResult
{
    public bool Success { get; init; }

    public string ChannelName { get; init; } = "Application";

    public IReadOnlyList<LogEntry> Entries { get; init; } = Array.Empty<LogEntry>();

    public string? Message { get; init; }

    public bool IsPermissionRestricted { get; init; }
}

/// <summary>
/// Reads recent entries from Windows Event Log channels (<c>Application</c>, <c>System</c>, etc.)
/// directly via the native Windows <c>wevtapi.dll</c> API with zero external NuGet dependencies
/// and graceful permission-error fallbacks.
/// </summary>
public sealed class WindowsEventLogReader
{
    public static readonly IReadOnlyList<string> SupportedChannels = ["Application", "System", "Setup", "Security"];

    private const uint EvtQueryChannelPath = 0x1;
    private const uint EvtQueryReverseDirection = 0x200;
    private const uint EvtRenderEventXml = 1;
    private const uint EvtFormatMessageEvent = 1;

    private const int ErrorAccessDenied = 5;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorNoMoreItems = 259;
    private const int ErrorPrivilegeNotHeld = 1314;
    private const int ErrorEvtChannelNotFound = 15007;

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr EvtQuery(
        IntPtr session,
        string path,
        string? query,
        uint flags);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtNext(
        IntPtr resultSet,
        uint eventArraySize,
        [Out] IntPtr[] eventArray,
        uint timeout,
        uint flags,
        out uint returned);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtRender(
        IntPtr context,
        IntPtr fragment,
        uint flags,
        uint bufferSize,
        byte[]? buffer,
        out uint bufferUsed,
        out uint propertyCount);

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr EvtOpenPublisherMetadata(
        IntPtr session,
        string publisherId,
        string? logFilePath,
        uint locale,
        uint flags);

    [DllImport("wevtapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtFormatMessage(
        IntPtr publisherMetadata,
        IntPtr eventHandle,
        uint messageId,
        uint valueCount,
        IntPtr values,
        uint flags,
        uint bufferSize,
        [Out] char[]? buffer,
        out uint bufferUsed);

    [DllImport("wevtapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EvtClose(IntPtr objectHandle);

    public WindowsEventLogResult ReadChannel(string channelName = "Application", int maxEntries = 150)
    {
        string channel = string.IsNullOrWhiteSpace(channelName) ? "Application" : channelName.Trim();
        int limit = Math.Clamp(maxEntries, 1, 1000);

        if (!OperatingSystem.IsWindows())
        {
            return new WindowsEventLogResult
            {
                Success = false,
                ChannelName = channel,
                Message = "Windows Event Log is only available on Windows.",
                IsPermissionRestricted = false
            };
        }

        IntPtr queryHandle = IntPtr.Zero;
        var publisherCache = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);

        try
        {
            queryHandle = EvtQuery(IntPtr.Zero, channel, "*", EvtQueryChannelPath | EvtQueryReverseDirection);
            if (queryHandle == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                return BuildErrorResult(channel, err);
            }

            var results = new List<LogEntry>(Math.Min(limit, 200));
            const int batchSize = 32;
            var handles = new IntPtr[batchSize];
            int lineNumber = 1;

            while (results.Count < limit)
            {
                uint toRequest = (uint)Math.Min(batchSize, limit - results.Count);
                bool ok = EvtNext(queryHandle, toRequest, handles, 2000, 0, out uint returned);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorNoMoreItems)
                    {
                        break;
                    }

                    if (results.Count == 0)
                    {
                        return BuildErrorResult(channel, err);
                    }
                    break;
                }

                if (returned == 0)
                {
                    break;
                }

                for (int i = 0; i < returned; i++)
                {
                    IntPtr hEvent = handles[i];
                    handles[i] = IntPtr.Zero;
                    if (hEvent == IntPtr.Zero)
                    {
                        continue;
                    }

                    try
                    {
                        string? xml = RenderEventXml(hEvent);
                        if (string.IsNullOrWhiteSpace(xml))
                        {
                            continue;
                        }

                        string? provider = ExtractProviderNameFast(xml);
                        string? formattedMsg = TryFormatEventMessage(hEvent, provider, publisherCache);
                        LogEntry? entry = ParseEventXml(xml, lineNumber++, formattedMsg);
                        if (entry is not null)
                        {
                            results.Add(entry);
                        }
                    }
                    finally
                    {
                        EvtClose(hEvent);
                    }
                }
            }

            // Reverse so timeline runs chronologically oldest -> newest (consistent with log files & histogram)
            results.Reverse();
            for (int i = 0; i < results.Count; i++)
            {
                results[i].LineNumber = i + 1;
            }

            return new WindowsEventLogResult
            {
                Success = true,
                ChannelName = channel,
                Entries = results,
                Message = $"Loaded {results.Count} recent events from Windows '{channel}' Event Log."
            };
        }
        catch (UnauthorizedAccessException)
        {
            return new WindowsEventLogResult
            {
                Success = false,
                ChannelName = channel,
                IsPermissionRestricted = true,
                Message = $"Access denied reading Windows '{channel}' Event Log. Try 'Application' or 'System', or run with elevated privileges."
            };
        }
        catch (Exception ex)
        {
            return new WindowsEventLogResult
            {
                Success = false,
                ChannelName = channel,
                Message = $"Unable to read Windows '{channel}' Event Log: {ex.Message}"
            };
        }
        finally
        {
            foreach (IntPtr hPub in publisherCache.Values)
            {
                if (hPub != IntPtr.Zero)
                {
                    EvtClose(hPub);
                }
            }

            if (queryHandle != IntPtr.Zero)
            {
                EvtClose(queryHandle);
            }
        }
    }

    /// <summary>
    /// Parses a Windows Event Log XML payload into a structured <see cref="LogEntry"/>.
    /// Pure C# and unit-testable without live OS Event Log access.
    /// </summary>
    public static LogEntry? ParseEventXml(string eventXml, int lineNumber = 1, string? formattedMessage = null)
    {
        if (string.IsNullOrWhiteSpace(eventXml))
        {
            return null;
        }

        try
        {
            XDocument doc = XDocument.Parse(eventXml);
            XElement? root = doc.Root;
            if (root is null)
            {
                return null;
            }

            XNamespace ns = root.Name.Namespace;
            XElement? system = root.Element(ns + "System");
            if (system is null)
            {
                return null;
            }

            string provider = system.Element(ns + "Provider")?.Attribute("Name")?.Value ?? "WindowsEvent";
            string eventId = system.Element(ns + "EventID")?.Value ?? "0";
            string levelRaw = system.Element(ns + "Level")?.Value ?? "4";
            string recordId = system.Element(ns + "EventRecordID")?.Value ?? string.Empty;
            string channel = system.Element(ns + "Channel")?.Value ?? "Application";
            string computer = system.Element(ns + "Computer")?.Value ?? string.Empty;
            string? timeRaw = system.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
            string? activityId = system.Element(ns + "Correlation")?.Attribute("ActivityID")?.Value;
            XElement? exec = system.Element(ns + "Execution");
            string? processId = exec?.Attribute("ProcessID")?.Value;
            string? threadId = exec?.Attribute("ThreadID")?.Value;

            DateTimeOffset? timestamp = LogParserService.TryParseFlexibleTimestamp(timeRaw);
            LogSeverity severity = MapWindowsLevel(levelRaw);

            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["win.channel"] = channel,
                ["win.provider"] = provider,
                ["win.eventId"] = eventId
            };

            if (!string.IsNullOrWhiteSpace(recordId)) fields["win.recordId"] = recordId;
            if (!string.IsNullOrWhiteSpace(computer)) fields["win.computer"] = computer;
            if (!string.IsNullOrWhiteSpace(processId)) fields["win.processId"] = processId;
            if (!string.IsNullOrWhiteSpace(threadId)) fields["win.threadId"] = threadId;

            var dataParts = new List<string>();
            XElement? eventData = root.Element(ns + "EventData");
            if (eventData is not null)
            {
                int idx = 0;
                foreach (XElement dataEl in eventData.Elements())
                {
                    string val = dataEl.Value.Trim();
                    if (string.IsNullOrEmpty(val))
                    {
                        continue;
                    }

                    string? nameAttr = dataEl.Attribute("Name")?.Value;
                    string key = !string.IsNullOrWhiteSpace(nameAttr) ? $"data.{nameAttr}" : $"data.{idx}";
                    fields[key] = val;
                    dataParts.Add(!string.IsNullOrWhiteSpace(nameAttr) ? $"{nameAttr}={val}" : val);
                    idx++;
                }
            }

            string message;
            if (!string.IsNullOrWhiteSpace(formattedMessage))
            {
                message = CollapseWhitespaceSingleLine(formattedMessage, 320);
            }
            else if (dataParts.Count > 0)
            {
                message = CollapseWhitespaceSingleLine($"[Event {eventId}] {string.Join(" · ", dataParts)}", 320);
            }
            else
            {
                message = $"[Event {eventId}] {provider} ({channel})";
            }

            string? exceptionText = null;
            if (!string.IsNullOrWhiteSpace(formattedMessage) && formattedMessage.Contains('\n'))
            {
                // Preserve full multi-line Windows Event message in details if it spans multiple lines
                fields["win.fullMessage"] = formattedMessage.Trim();
                if (severity.IsErrorOrFatal())
                {
                    exceptionText = formattedMessage.Trim();
                }
            }

            return new LogEntry
            {
                LineNumber = lineNumber,
                Timestamp = timestamp,
                Severity = severity,
                Service = ShortenProvider(provider),
                Message = message,
                CorrelationId = string.IsNullOrWhiteSpace(activityId) ? null : activityId.Trim('{', '}'),
                ExceptionText = exceptionText,
                StructuredFields = fields,
                RawLine = eventXml,
                IsJson = false
            };
        }
        catch
        {
            return null;
        }
    }

    private static LogSeverity MapWindowsLevel(string levelRaw) => levelRaw.Trim() switch
    {
        "1" => LogSeverity.Fatal,   // Critical
        "2" => LogSeverity.Error,   // Error
        "3" => LogSeverity.Warn,    // Warning
        "4" => LogSeverity.Info,    // Information
        "5" => LogSeverity.Debug,   // Verbose
        _ => LogSeverity.Info
    };

    private static string ShortenProvider(string provider)
    {
        string s = provider.Trim();
        if (s.StartsWith("Microsoft-Windows-", StringComparison.OrdinalIgnoreCase) && s.Length > 20)
        {
            s = s["Microsoft-Windows-".Length..];
        }
        int slash = s.IndexOf('/');
        if (slash > 0)
        {
            s = s[..slash];
        }
        return s;
    }

    private static string CollapseWhitespaceSingleLine(string input, int maxLength)
    {
        var sb = new StringBuilder(Math.Min(input.Length, maxLength + 4));
        bool prevSpace = false;
        foreach (char c in input)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }

            if (sb.Length >= maxLength)
            {
                sb.Append('…');
                break;
            }
        }
        return sb.ToString().Trim();
    }

    private static string? RenderEventXml(IntPtr hEvent)
    {
        byte[] buffer = new byte[4096];
        if (!EvtRender(IntPtr.Zero, hEvent, EvtRenderEventXml, (uint)buffer.Length, buffer, out uint used, out _))
        {
            int err = Marshal.GetLastWin32Error();
            if (err != ErrorInsufficientBuffer || used == 0 || used > 2 * 1024 * 1024)
            {
                return null;
            }

            buffer = new byte[used];
            if (!EvtRender(IntPtr.Zero, hEvent, EvtRenderEventXml, used, buffer, out used, out _))
            {
                return null;
            }
        }

        int byteCount = (int)Math.Min(used, (uint)buffer.Length);
        return Encoding.Unicode.GetString(buffer, 0, byteCount).TrimEnd('\0');
    }

    private static string? TryFormatEventMessage(
        IntPtr hEvent,
        string? providerName,
        Dictionary<string, IntPtr> publisherCache)
    {
        if (string.IsNullOrWhiteSpace(providerName))
        {
            return null;
        }

        if (!publisherCache.TryGetValue(providerName, out IntPtr hPub))
        {
            hPub = EvtOpenPublisherMetadata(IntPtr.Zero, providerName, null, 0, 0);
            publisherCache[providerName] = hPub; // Cache IntPtr.Zero too so failed lookups aren't repeated
        }

        if (hPub == IntPtr.Zero)
        {
            return null;
        }

        char[] chars = new char[1024];
        if (!EvtFormatMessage(hPub, hEvent, 0, 0, IntPtr.Zero, EvtFormatMessageEvent, (uint)chars.Length, chars, out uint used))
        {
            int err = Marshal.GetLastWin32Error();
            if (err != ErrorInsufficientBuffer || used == 0 || used > 256 * 1024)
            {
                return null;
            }

            chars = new char[used];
            if (!EvtFormatMessage(hPub, hEvent, 0, 0, IntPtr.Zero, EvtFormatMessageEvent, used, chars, out used))
            {
                return null;
            }
        }

        int len = (int)Math.Min(used, (uint)chars.Length);
        return new string(chars, 0, len).TrimEnd('\0').Trim();
    }

    private static string? ExtractProviderNameFast(string xml)
    {
        const string marker = "<Provider Name='";
        int idx = xml.IndexOf(marker, StringComparison.Ordinal);
        char quote = '\'';
        if (idx < 0)
        {
            const string markerDq = "<Provider Name=\"";
            idx = xml.IndexOf(markerDq, StringComparison.Ordinal);
            quote = '"';
            if (idx < 0) return null;
            idx += markerDq.Length;
        }
        else
        {
            idx += marker.Length;
        }

        int end = xml.IndexOf(quote, idx);
        return end > idx ? xml[idx..end] : null;
    }

    private static WindowsEventLogResult BuildErrorResult(string channel, int win32Error)
    {
        bool permission = win32Error is ErrorAccessDenied or ErrorPrivilegeNotHeld;
        string msg = win32Error switch
        {
            ErrorAccessDenied or ErrorPrivilegeNotHeld =>
                $"Permission restricted reading '{channel}' Windows Event Log (Win32 error {win32Error}). Switch to 'Application' or 'System', or run WinUI Toolbox as Administrator.",
            ErrorEvtChannelNotFound =>
                $"Windows Event Log channel '{channel}' was not found on this system.",
            _ =>
                $"Failed to open Windows Event Log channel '{channel}' (Win32 error {win32Error})."
        };

        return new WindowsEventLogResult
        {
            Success = false,
            ChannelName = channel,
            IsPermissionRestricted = permission,
            Message = msg
        };
    }
}
