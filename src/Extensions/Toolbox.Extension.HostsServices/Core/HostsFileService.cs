using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.HostsServices.Core;

/// <summary>
/// Pure-.NET Windows hosts file parser, validator, renderer, backup &amp; safe writer,
/// built-in profile provider, and DNS flush helper.
/// </summary>
public static partial class HostsFileService
{
    public const string DefaultHostsPath = @"C:\Windows\System32\drivers\etc\hosts";

    [GeneratedRegex(@"^[A-Za-z0-9]([A-Za-z0-9\-_*\.]{0,251}[A-Za-z0-9])?$", RegexOptions.Compiled)]
    private static partial Regex HostnameRegex();

    public static IReadOnlyList<HostsProfile> BuiltInProfiles { get; } =
    [
        new HostsProfile
        {
            Id = "local-dev-loopback",
            Name = "Local Dev Loopback",
            Description = "Standard localhost + local dev domains (api.local, app.local, admin.local).",
            IsBuiltIn = true,
            Content = string.Join(Environment.NewLine,
                "# Local Dev Loopback Profile",
                "127.0.0.1       localhost",
                "::1             localhost",
                "127.0.0.1       app.local",
                "127.0.0.1       api.local",
                "127.0.0.1       admin.local")
        },
        new HostsProfile
        {
            Id = "block-telemetry-demo",
            Name = "Block Telemetry Demo",
            Description = "Example null-route (0.0.0.0) entries for blocking telemetry/ad endpoints.",
            IsBuiltIn = true,
            Content = string.Join(Environment.NewLine,
                "# Block Telemetry Demo Profile",
                "127.0.0.1       localhost",
                "::1             localhost",
                "0.0.0.0         telemetry.example.invalid   # Demo telemetry block",
                "0.0.0.0         metrics.example.invalid     # Demo metrics block",
                "0.0.0.0         ads.example.invalid         # Demo ads block")
        },
        new HostsProfile
        {
            Id = "windows-default",
            Name = "Reset to Windows Default",
            Description = "Clean Microsoft Windows default hosts file template.",
            IsBuiltIn = true,
            Content = string.Join(Environment.NewLine,
                "# Copyright (c) 1993-2009 Microsoft Corp.",
                "#",
                "# This is a sample HOSTS file used by Microsoft TCP/IP for Windows.",
                "#",
                "# localhost name resolution is handled within DNS itself.",
                "#\t127.0.0.1       localhost",
                "#\t::1             localhost")
        }
    ];

    public static HostsParseResult LoadFromFile(string? path = null)
    {
        string targetPath = string.IsNullOrWhiteSpace(path) ? DefaultHostsPath : path;
        if (!File.Exists(targetPath))
        {
            return new HostsParseResult
            {
                Issues =
                [
                    new HostsValidationIssue
                    {
                        LineNumber = 0,
                        Severity = "Warning",
                        Message = $"Hosts file not found at '{targetPath}'."
                    }
                ]
            };
        }

        string content = File.ReadAllText(targetPath, Encoding.UTF8);
        return Parse(content);
    }

    public static HostsParseResult Parse(string content)
    {
        var entries = new List<HostsEntry>();
        string normalized = (content ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        string[] lines = normalized.Split('\n');

        // Trim trailing empty element produced by a final newline so round-trip doesn't grow
        int count = lines.Length;
        if (count > 0 && lines[count - 1].Length == 0 && normalized.EndsWith('\n'))
        {
            count--;
        }

        int activeCount = 0;
        int disabledCount = 0;

        for (int i = 0; i < count; i++)
        {
            string raw = lines[i];
            HostsEntry entry = ParseLine(raw, i + 1);
            entries.Add(entry);
            if (!entry.IsBlankOrCommentOnly)
            {
                if (entry.IsEnabled)
                {
                    activeCount++;
                }
                else
                {
                    disabledCount++;
                }
            }
        }

        List<HostsValidationIssue> issues = Validate(entries);
        return new HostsParseResult
        {
            Entries = entries,
            Issues = issues,
            ActiveRuleCount = activeCount,
            DisabledRuleCount = disabledCount,
            RawText = Render(entries)
        };
    }

    private static HostsEntry ParseLine(string rawLine, int lineNumber)
    {
        string trimmed = rawLine.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return new HostsEntry
            {
                LineNumber = lineNumber,
                IsBlankOrCommentOnly = true,
                RawLine = rawLine
            };
        }

        bool isCommented = trimmed.StartsWith('#');
        string candidate = isCommented ? trimmed.TrimStart('#').TrimStart() : trimmed;

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return new HostsEntry
            {
                LineNumber = lineNumber,
                IsBlankOrCommentOnly = true,
                RawLine = rawLine
            };
        }

        // Split inline comment if present
        string mainPart = candidate;
        string inlineComment = string.Empty;
        int hashIdx = candidate.IndexOf('#');
        if (hashIdx >= 0)
        {
            mainPart = candidate[..hashIdx].Trim();
            inlineComment = candidate[(hashIdx + 1)..].Trim();
        }

        string[] tokens = mainPart.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length >= 2 && IsValidIpAddress(tokens[0]))
        {
            var hostnames = tokens.Skip(1).ToList();
            return new HostsEntry
            {
                LineNumber = lineNumber,
                IsBlankOrCommentOnly = false,
                IsEnabled = !isCommented,
                IpAddress = tokens[0],
                Hostnames = hostnames,
                Comment = inlineComment,
                RawLine = rawLine
            };
        }

        // If it's an uncommented line with tokens that looks like a broken entry (not starting with #),
        // keep it as an active entry so validation flags the invalid IP!
        if (!isCommented && tokens.Length >= 1)
        {
            return new HostsEntry
            {
                LineNumber = lineNumber,
                IsBlankOrCommentOnly = false,
                IsEnabled = true,
                IpAddress = tokens[0],
                Hostnames = tokens.Skip(1).ToList(),
                Comment = inlineComment,
                RawLine = rawLine
            };
        }

        return new HostsEntry
        {
            LineNumber = lineNumber,
            IsBlankOrCommentOnly = true,
            RawLine = rawLine
        };
    }

    public static bool IsValidIpAddress(string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
        {
            return false;
        }

        // Strip optional IPv6 zone index (e.g. fe80::1%12) if present
        int zoneIdx = ip.IndexOf('%');
        string cleanIp = zoneIdx > 0 ? ip[..zoneIdx] : ip;
        return IPAddress.TryParse(cleanIp, out _);
    }

    public static bool IsValidHostname(string? hostname)
    {
        if (string.IsNullOrWhiteSpace(hostname) || hostname.Length > 253)
        {
            return false;
        }

        return HostnameRegex().IsMatch(hostname);
    }

    public static List<HostsValidationIssue> Validate(IReadOnlyList<HostsEntry> entries)
    {
        var issues = new List<HostsValidationIssue>();
        var activeHostToIp = new Dictionary<string, (string Ip, int Line)>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < entries.Count; i++)
        {
            HostsEntry entry = entries[i];
            if (entry.IsBlankOrCommentOnly)
            {
                continue;
            }

            int lineNo = entry.LineNumber > 0 ? entry.LineNumber : i + 1;

            if (!IsValidIpAddress(entry.IpAddress))
            {
                issues.Add(new HostsValidationIssue
                {
                    LineNumber = lineNo,
                    Severity = "Error",
                    Message = $"Line {lineNo}: Invalid IP address '{entry.IpAddress}'."
                });
            }

            if (entry.Hostnames.Count == 0)
            {
                issues.Add(new HostsValidationIssue
                {
                    LineNumber = lineNo,
                    Severity = "Error",
                    Message = $"Line {lineNo}: Missing hostname(s) for IP '{entry.IpAddress}'."
                });
                continue;
            }

            foreach (string host in entry.Hostnames)
            {
                if (!IsValidHostname(host))
                {
                    issues.Add(new HostsValidationIssue
                    {
                        LineNumber = lineNo,
                        Severity = "Warning",
                        Message = $"Line {lineNo}: Hostname '{host}' contains unusual or invalid characters."
                    });
                }

                if (entry.IsEnabled)
                {
                    if (activeHostToIp.TryGetValue(host, out var existing))
                    {
                        if (!string.Equals(existing.Ip, entry.IpAddress, StringComparison.OrdinalIgnoreCase))
                        {
                            issues.Add(new HostsValidationIssue
                            {
                                LineNumber = lineNo,
                                Severity = "Warning",
                                Message = $"Line {lineNo}: Duplicate active hostname '{host}' points to '{entry.IpAddress}' (already mapped to '{existing.Ip}' on line {existing.Line})."
                            });
                        }
                        else
                        {
                            issues.Add(new HostsValidationIssue
                            {
                                LineNumber = lineNo,
                                Severity = "Warning",
                                Message = $"Line {lineNo}: Duplicate active hostname '{host}' (already defined on line {existing.Line})."
                            });
                        }
                    }
                    else
                    {
                        activeHostToIp[host] = (entry.IpAddress, lineNo);
                    }
                }
            }
        }

        return issues;
    }

    public static string Render(IReadOnlyList<HostsEntry> entries)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < entries.Count; i++)
        {
            HostsEntry entry = entries[i];
            if (entry.IsBlankOrCommentOnly)
            {
                sb.AppendLine(entry.RawLine);
                continue;
            }

            if (!entry.IsModified && !string.IsNullOrEmpty(entry.RawLine))
            {
                sb.AppendLine(entry.RawLine);
                continue;
            }

            string prefix = entry.IsEnabled ? string.Empty : "# ";
            string hostsPart = string.Join(" ", entry.Hostnames);
            string line = $"{prefix}{entry.IpAddress,-16}{hostsPart}";
            if (!string.IsNullOrWhiteSpace(entry.Comment))
            {
                line = $"{line}    # {entry.Comment.Trim()}";
            }

            sb.AppendLine(line);
        }

        return sb.ToString();
    }

    public static HostsSaveResult SaveToFile(string path, IReadOnlyList<HostsEntry> entries, bool createBackup = true)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new HostsSaveResult
            {
                Status = HostsSaveStatus.ValidationError,
                Message = "Target hosts file path cannot be empty."
            };
        }

        List<HostsValidationIssue> errors = Validate(entries)
            .Where(i => string.Equals(i.Severity, "Error", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (errors.Count > 0)
        {
            return new HostsSaveResult
            {
                Status = HostsSaveStatus.ValidationError,
                Message = errors[0].Message
            };
        }

        string rendered = Render(entries);
        string? backupPath = null;

        try
        {
            if (createBackup && File.Exists(path))
            {
                string backupDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "WinUIToolbox",
                    "HostsBackups");
                Directory.CreateDirectory(backupDir);
                backupPath = Path.Combine(backupDir, $"hosts.{DateTime.Now:yyyyMMdd-HHmmss}.bak");
                File.Copy(path, backupPath, overwrite: true);
            }

            string? parentDir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            File.WriteAllText(path, rendered, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            return new HostsSaveResult
            {
                Status = HostsSaveStatus.Success,
                Message = $"Saved {entries.Count(e => !e.IsBlankOrCommentOnly)} hosts rules to '{path}'.",
                BackupPath = backupPath
            };
        }
        catch (UnauthorizedAccessException)
        {
            return new HostsSaveResult
            {
                Status = HostsSaveStatus.AccessDeniedRequiresAdmin,
                Message = $"Administrator privileges are required to write to '{path}'. Use 'Save Copy / Export' or 'Launch Elevated Helper'.",
                BackupPath = backupPath
            };
        }
        catch (Exception ex)
        {
            return new HostsSaveResult
            {
                Status = HostsSaveStatus.IoError,
                Message = $"Failed to save hosts file: {ex.Message}",
                BackupPath = backupPath
            };
        }
    }

    public static async Task<DnsFlushResult> FlushDnsAsync(CancellationToken ct = default)
    {
        try
        {
            var psi = new ProcessStartInfo("ipconfig.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("/flushdns");

            using var process = Process.Start(psi);
            if (process is null)
            {
                return new DnsFlushResult { Success = false, Output = "Failed to start ipconfig.exe." };
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);

            string stdout = (await stdoutTask).Trim();
            string stderr = (await stderrTask).Trim();
            string combined = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}{Environment.NewLine}{stderr}".Trim();

            return new DnsFlushResult
            {
                Success = process.ExitCode == 0,
                Output = string.IsNullOrWhiteSpace(combined)
                    ? (process.ExitCode == 0 ? "Successfully flushed the DNS Resolver Cache." : $"ipconfig exited with code {process.ExitCode}.")
                    : combined
            };
        }
        catch (Exception ex)
        {
            return new DnsFlushResult
            {
                Success = false,
                Output = $"DNS flush failed: {ex.Message}"
            };
        }
    }

    public static async Task<(bool Success, string Message)> LaunchElevatedSaveAsync(IReadOnlyList<HostsEntry> entries, string targetPath)
    {
        string tempFile = Path.Combine(Path.GetTempPath(), $"winuitoolbox-hosts-{Guid.NewGuid():N}.tmp");
        try
        {
            string rendered = Render(entries);
            await File.WriteAllTextAsync(tempFile, rendered, new UTF8Encoding(false));

            var psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                Arguments = $"/c copy /y \"{tempFile}\" \"{targetPath}\""
            };

            using var process = Process.Start(psi);
            if (process is null)
            {
                return (false, "Could not launch elevated helper.");
            }

            await process.WaitForExitAsync();
            return process.ExitCode == 0
                ? (true, $"Saved hosts file via elevated helper to '{targetPath}'.")
                : (false, $"Elevated helper exited with code {process.ExitCode}.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return (false, "Elevation prompt (UAC) was cancelled by the user.");
        }
        catch (Exception ex)
        {
            return (false, $"Elevated save failed: {ex.Message}");
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch
            {
                // Ignore temp cleanup failure.
            }
        }
    }
}
