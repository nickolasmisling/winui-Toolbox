using System;
using System.Collections.Generic;

namespace Toolbox.Extension.NetworkStudio.Core;

/// <summary>
/// Declarative route configuration for <see cref="LocalMockServerService"/>.
/// Supports exact paths, parameterized segments (<c>:id</c>), and trailing wildcards (<c>*</c>).
/// </summary>
public sealed class MockRouteDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = string.Empty;

    public string Method { get; set; } = "GET";

    public string Path { get; set; } = "/api/health";

    public int StatusCode { get; set; } = 200;

    public string ContentType { get; set; } = "application/json; charset=utf-8";

    public int LatencyMs { get; set; }

    public string ResponseBody { get; set; } = "{}";

    public bool Enabled { get; set; } = true;

    public Dictionary<string, string> CustomHeaders { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string DisplayName =>
        string.IsNullOrWhiteSpace(Name) ? $"{Method.ToUpperInvariant()} {Path}" : Name;

    public MockRouteDefinition Clone()
    {
        var copy = new MockRouteDefinition
        {
            Id = Id,
            Name = Name,
            Method = Method,
            Path = Path,
            StatusCode = StatusCode,
            ContentType = ContentType,
            LatencyMs = LatencyMs,
            ResponseBody = ResponseBody,
            Enabled = Enabled,
            CustomHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        };

        if (CustomHeaders is not null)
        {
            foreach (KeyValuePair<string, string> kv in CustomHeaders)
            {
                copy.CustomHeaders[kv.Key] = kv.Value;
            }
        }

        return copy;
    }
}

/// <summary>
/// Immutable capture of a single HTTP request/response handled by <see cref="LocalMockServerService"/>.
/// </summary>
public sealed class MockTrafficEntry
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];

    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;

    public string Method { get; init; } = "GET";

    public string Path { get; init; } = "/";

    public string Query { get; init; } = string.Empty;

    public IReadOnlyDictionary<string, string> RequestHeaders { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public string RequestBody { get; init; } = string.Empty;

    public string MatchedRouteName { get; init; } = "(Unmatched)";

    public bool Matched { get; init; }

    public int StatusCode { get; init; } = 200;

    public string ResponseContentType { get; init; } = "application/json; charset=utf-8";

    public string ResponseBody { get; init; } = string.Empty;

    public long ElapsedMs { get; init; }

    public string RemoteEndpoint { get; init; } = "127.0.0.1";
}

public enum PortProbeStatus
{
    Open = 0,
    Closed = 1,
    Timeout = 2,
    Error = 3
}

/// <summary>
/// Result of probing a single TCP endpoint.
/// </summary>
public sealed class PortProbeResult
{
    public string Host { get; init; } = string.Empty;

    public int Port { get; init; }

    public string ServiceHint { get; init; } = string.Empty;

    public bool IsOpen { get; init; }

    public PortProbeStatus Status { get; init; }

    public long ElapsedMs { get; init; }

    public string? Error { get; init; }
}

/// <summary>
/// Result of running an ICMP echo (Ping) probe sequence.
/// </summary>
public sealed class PingProbeResult
{
    public string Host { get; init; } = string.Empty;

    public string? ResolvedAddress { get; init; }

    public bool Success { get; init; }

    public string Status { get; init; } = string.Empty;

    public long RoundtripMs { get; init; }

    public int? Ttl { get; init; }

    public int SentCount { get; init; }

    public int ReceivedCount { get; init; }

    public long MinMs { get; init; }

    public long AvgMs { get; init; }

    public long MaxMs { get; init; }

    public IReadOnlyList<long> SamplesMs { get; init; } = Array.Empty<long>();

    public string? Error { get; init; }
}

/// <summary>
/// Result of resolving DNS records (A, AAAA, aliases) for a host.
/// </summary>
public sealed class DnsLookupResult
{
    public string Host { get; init; } = string.Empty;

    public string? CanonicalHostName { get; init; }

    public IReadOnlyList<string> IPv4Addresses { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> IPv6Addresses { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> Aliases { get; init; } = Array.Empty<string>();

    public long ElapsedMs { get; init; }

    public bool Success { get; init; }

    public string? Error { get; init; }
}

/// <summary>
/// Result of inspecting a remote server's TLS handshake and X.509 certificate.
/// </summary>
public sealed class TlsCertInspectionResult
{
    public string Host { get; init; } = string.Empty;

    public int Port { get; init; } = 443;

    public bool Success { get; init; }

    public string Protocol { get; init; } = string.Empty;

    public string CipherSuite { get; init; } = string.Empty;

    public string Subject { get; init; } = string.Empty;

    public string Issuer { get; init; } = string.Empty;

    public DateTimeOffset NotBefore { get; init; }

    public DateTimeOffset NotAfter { get; init; }

    public int DaysRemaining { get; init; }

    public bool IsExpired { get; init; }

    public bool IsNotYetValid { get; init; }

    public bool IsExpiringSoon => !IsExpired && !IsNotYetValid && DaysRemaining <= 30;

    public string ThumbprintSha256 { get; init; } = string.Empty;

    public string ThumbprintSha1 { get; init; } = string.Empty;

    public string SerialNumber { get; init; } = string.Empty;

    public IReadOnlyList<string> SanDnsNames { get; init; } = Array.Empty<string>();

    public string PublicKeyAlgorithm { get; init; } = string.Empty;

    public int PublicKeyBits { get; init; }

    public string PolicyErrors { get; init; } = "None";

    public IReadOnlyList<string> ChainSubjects { get; init; } = Array.Empty<string>();

    public long ElapsedMs { get; init; }

    public string? Error { get; init; }
}

/// <summary>
/// Exact IPv4/CIDR subnet calculation output for prefixes /0 through /32.
/// </summary>
public sealed class SubnetCalculationResult
{
    public string InputCidr { get; init; } = string.Empty;

    public string IpAddress { get; init; } = string.Empty;

    public int PrefixLength { get; init; }

    public string NetworkAddress { get; init; } = string.Empty;

    public string BroadcastAddress { get; init; } = string.Empty;

    public string FirstUsableHost { get; init; } = string.Empty;

    public string LastUsableHost { get; init; } = string.Empty;

    public string SubnetMask { get; init; } = string.Empty;

    public string WildcardMask { get; init; } = string.Empty;

    public ulong TotalAddresses { get; init; }

    public ulong UsableHosts { get; init; }

    public string IpClass { get; init; } = string.Empty;

    public bool IsPrivateRfc1918 { get; init; }

    public string AddressScope { get; init; } = string.Empty;

    public string BinaryIp { get; init; } = string.Empty;

    public string BinaryMask { get; init; } = string.Empty;

    public string BinaryNetwork { get; init; } = string.Empty;

    public string BinaryBroadcast { get; init; } = string.Empty;

    public string? SpecialNote { get; init; }
}
