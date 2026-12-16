using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Toolbox.Extension.NetworkStudio.Core;

/// <summary>
/// Pure .NET 8 BCL network diagnostics engine:
/// concurrent TCP port prober with service hints, ICMP Ping runner,
/// DNS resolver (A/AAAA/Aliases), and live <see cref="SslStream"/> TLS certificate inspector.
/// </summary>
public sealed class NetworkProbeService
{
    public const int MaxPortsPerScan = 128;

    private static readonly IReadOnlyDictionary<int, string> ServiceHints = new Dictionary<int, string>
    {
        [20] = "FTP Data",
        [21] = "FTP",
        [22] = "SSH",
        [23] = "Telnet",
        [25] = "SMTP",
        [53] = "DNS",
        [80] = "HTTP",
        [110] = "POP3",
        [123] = "NTP",
        [143] = "IMAP",
        [389] = "LDAP",
        [443] = "HTTPS",
        [445] = "SMB",
        [465] = "SMTPS",
        [587] = "SMTP Submission",
        [636] = "LDAPS",
        [993] = "IMAPS",
        [995] = "POP3S",
        [1433] = "SQL Server",
        [1521] = "Oracle DB",
        [2181] = "ZooKeeper",
        [2375] = "Docker",
        [2376] = "Docker TLS",
        [3000] = "Dev Server",
        [3306] = "MySQL",
        [3389] = "RDP",
        [4200] = "Angular Dev",
        [5000] = "API / ASP.NET",
        [5001] = "HTTPS API",
        [5099] = "Toolbox Mock",
        [5173] = "Vite Dev",
        [5432] = "PostgreSQL",
        [5672] = "RabbitMQ",
        [6379] = "Redis",
        [7001] = "App Server",
        [8000] = "HTTP Dev",
        [8080] = "Alt-HTTP",
        [8081] = "Alt-HTTP",
        [8443] = "Alt-HTTPS",
        [8888] = "Proxy / Jupyter",
        [9000] = "MinIO / Sonar",
        [9090] = "Prometheus",
        [9200] = "Elasticsearch",
        [11211] = "Memcached",
        [27017] = "MongoDB"
    };

    public static string GetServiceHint(int port)
    {
        return ServiceHints.TryGetValue(port, out string? hint) ? hint : "Custom / Unknown";
    }

    /// <summary>
    /// Parses a comma/space/semicolon-separated port list (also supporting ranges like <c>8000-8005</c>).
    /// Deduplicates while preserving order and enforces <see cref="MaxPortsPerScan"/>.
    /// </summary>
    public static IReadOnlyList<int> ParsePorts(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return Array.Empty<int>();
        }

        var result = new List<int>();
        var seen = new HashSet<int>();
        string[] tokens = input.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        foreach (string rawToken in tokens)
        {
            if (result.Count >= MaxPortsPerScan)
            {
                break;
            }

            string token = rawToken.Trim();
            int dashIdx = token.IndexOf('-');
            if (dashIdx > 0 && dashIdx < token.Length - 1)
            {
                if (int.TryParse(token[..dashIdx], out int start) &&
                    int.TryParse(token[(dashIdx + 1)..], out int end))
                {
                    if (start > end)
                    {
                        (start, end) = (end, start);
                    }

                    start = Math.Clamp(start, 1, 65535);
                    end = Math.Clamp(end, 1, 65535);

                    for (int p = start; p <= end && result.Count < MaxPortsPerScan; p++)
                    {
                        if (seen.Add(p))
                        {
                            result.Add(p);
                        }
                    }
                }
            }
            else if (int.TryParse(token, out int singlePort) && singlePort is >= 1 and <= 65535)
            {
                if (seen.Add(singlePort))
                {
                    result.Add(singlePort);
                }
            }
        }

        return result;
    }

    public async Task<PortProbeResult> ProbePortAsync(
        string host,
        int port,
        int timeoutMs = 2500,
        CancellationToken ct = default)
    {
        string cleanHost = CleanHostName(host);
        if (string.IsNullOrWhiteSpace(cleanHost))
        {
            return new PortProbeResult
            {
                Host = string.Empty,
                Port = port,
                ServiceHint = GetServiceHint(port),
                IsOpen = false,
                Status = PortProbeStatus.Error,
                ElapsedMs = 0,
                Error = "Host is required."
            };
        }

        if (port is < 1 or > 65535)
        {
            return new PortProbeResult
            {
                Host = cleanHost,
                Port = port,
                ServiceHint = GetServiceHint(port),
                IsOpen = false,
                Status = PortProbeStatus.Error,
                ElapsedMs = 0,
                Error = "Port must be between 1 and 65535."
            };
        }

        int clampedTimeout = Math.Clamp(timeoutMs, 100, 15000);
        var sw = Stopwatch.StartNew();

        using var timeoutCts = new CancellationTokenSource(clampedTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var tcpClient = new TcpClient();

        try
        {
            await tcpClient.ConnectAsync(cleanHost, port, linkedCts.Token).ConfigureAwait(false);
            sw.Stop();
            return new PortProbeResult
            {
                Host = cleanHost,
                Port = port,
                ServiceHint = GetServiceHint(port),
                IsOpen = true,
                Status = PortProbeStatus.Open,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new PortProbeResult
            {
                Host = cleanHost,
                Port = port,
                ServiceHint = GetServiceHint(port),
                IsOpen = false,
                Status = PortProbeStatus.Timeout,
                ElapsedMs = sw.ElapsedMilliseconds,
                Error = $"Timed out after {clampedTimeout} ms"
            };
        }
        catch (SocketException sex)
        {
            sw.Stop();
            bool isRefused = sex.SocketErrorCode == SocketError.ConnectionRefused ||
                             sex.SocketErrorCode == SocketError.ConnectionReset;
            bool isTimedOut = sex.SocketErrorCode == SocketError.TimedOut;

            return new PortProbeResult
            {
                Host = cleanHost,
                Port = port,
                ServiceHint = GetServiceHint(port),
                IsOpen = false,
                Status = isTimedOut
                    ? PortProbeStatus.Timeout
                    : isRefused
                        ? PortProbeStatus.Closed
                        : PortProbeStatus.Error,
                ElapsedMs = sw.ElapsedMilliseconds,
                Error = isRefused ? "Connection refused" : sex.Message
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new PortProbeResult
            {
                Host = cleanHost,
                Port = port,
                ServiceHint = GetServiceHint(port),
                IsOpen = false,
                Status = PortProbeStatus.Error,
                ElapsedMs = sw.ElapsedMilliseconds,
                Error = ex.Message
            };
        }
    }

    public async Task<IReadOnlyList<PortProbeResult>> ProbePortsAsync(
        string host,
        IEnumerable<int> ports,
        int timeoutMs = 2500,
        int maxConcurrency = 16,
        IProgress<PortProbeResult>? progress = null,
        CancellationToken ct = default)
    {
        List<int> portList = ports.Where(p => p is >= 1 and <= 65535).Distinct().Take(MaxPortsPerScan).ToList();
        if (portList.Count == 0)
        {
            return Array.Empty<PortProbeResult>();
        }

        var results = new PortProbeResult[portList.Count];
        using var gate = new SemaphoreSlim(Math.Clamp(maxConcurrency, 1, 32));

        Task[] tasks = portList.Select(async (port, index) =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                PortProbeResult result = await ProbePortAsync(host, port, timeoutMs, ct).ConfigureAwait(false);
                results[index] = result;
                progress?.Report(result);
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    public async Task<PingProbeResult> PingAsync(
        string host,
        int count = 4,
        int timeoutMs = 2000,
        CancellationToken ct = default)
    {
        string cleanHost = CleanHostName(host);
        if (string.IsNullOrWhiteSpace(cleanHost))
        {
            return new PingProbeResult
            {
                Host = string.Empty,
                Success = false,
                Status = "InvalidHost",
                Error = "Host is required."
            };
        }

        int pingCount = Math.Clamp(count, 1, 8);
        int clampedTimeout = Math.Clamp(timeoutMs, 250, 10000);
        var samples = new List<long>();
        string? resolvedAddress = null;
        int? ttl = null;
        string lastStatus = "Unknown";
        string? lastError = null;

        using var ping = new Ping();
        for (int i = 0; i < pingCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                PingReply reply = await ping.SendPingAsync(cleanHost, clampedTimeout).ConfigureAwait(false);
                lastStatus = reply.Status.ToString();

                if (reply.Address is not null && !IPAddress.Any.Equals(reply.Address))
                {
                    resolvedAddress ??= reply.Address.ToString();
                }

                if (reply.Status == IPStatus.Success)
                {
                    samples.Add(reply.RoundtripTime);
                    if (reply.Options is not null)
                    {
                        ttl = reply.Options.Ttl;
                    }
                }
            }
            catch (PingException pex)
            {
                lastStatus = "PingException";
                lastError = pex.InnerException?.Message ?? pex.Message;
                break;
            }
            catch (Exception ex)
            {
                lastStatus = "Error";
                lastError = ex.Message;
                break;
            }

            if (i + 1 < pingCount)
            {
                await Task.Delay(120, ct).ConfigureAwait(false);
            }
        }

        bool anySuccess = samples.Count > 0;
        long minMs = anySuccess ? samples.Min() : 0;
        long maxMs = anySuccess ? samples.Max() : 0;
        long avgMs = anySuccess ? (long)Math.Round(samples.Average()) : 0;

        return new PingProbeResult
        {
            Host = cleanHost,
            ResolvedAddress = resolvedAddress,
            Success = anySuccess,
            Status = anySuccess ? "Success" : lastStatus,
            RoundtripMs = avgMs,
            Ttl = ttl,
            SentCount = pingCount,
            ReceivedCount = samples.Count,
            MinMs = minMs,
            AvgMs = avgMs,
            MaxMs = maxMs,
            SamplesMs = samples,
            Error = anySuccess ? null : (lastError ?? $"ICMP status: {lastStatus}")
        };
    }

    public async Task<DnsLookupResult> ResolveDnsAsync(string host, CancellationToken ct = default)
    {
        string cleanHost = CleanHostName(host);
        if (string.IsNullOrWhiteSpace(cleanHost))
        {
            return new DnsLookupResult
            {
                Host = string.Empty,
                Success = false,
                Error = "Host is required."
            };
        }

        var sw = Stopwatch.StartNew();
        try
        {
            IPHostEntry entry = await Dns.GetHostEntryAsync(cleanHost, ct).ConfigureAwait(false);
            sw.Stop();

            List<string> ipv4 = entry.AddressList
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            List<string> ipv6 = entry.AddressList
                .Where(a => a.AddressFamily == AddressFamily.InterNetworkV6)
                .Select(a => a.ToString())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            List<string> aliases = entry.Aliases
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            return new DnsLookupResult
            {
                Host = cleanHost,
                CanonicalHostName = entry.HostName,
                IPv4Addresses = ipv4,
                IPv6Addresses = ipv6,
                Aliases = aliases,
                ElapsedMs = sw.ElapsedMilliseconds,
                Success = true
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DnsLookupResult
            {
                Host = cleanHost,
                ElapsedMs = sw.ElapsedMilliseconds,
                Success = false,
                Error = ex.Message
            };
        }
    }

    public async Task<TlsCertInspectionResult> InspectTlsCertificateAsync(
        string host,
        int port = 443,
        int timeoutMs = 5000,
        CancellationToken ct = default)
    {
        string cleanHost = CleanHostName(host);
        if (string.IsNullOrWhiteSpace(cleanHost))
        {
            return new TlsCertInspectionResult
            {
                Host = string.Empty,
                Port = port,
                Success = false,
                Error = "Host is required."
            };
        }

        if (port is < 1 or > 65535)
        {
            return new TlsCertInspectionResult
            {
                Host = cleanHost,
                Port = port,
                Success = false,
                Error = "Port must be between 1 and 65535."
            };
        }

        int clampedTimeout = Math.Clamp(timeoutMs, 500, 15000);
        var sw = Stopwatch.StartNew();

        X509Certificate2? capturedCert = null;
        var chainSubjects = new List<string>();
        SslPolicyErrors capturedPolicyErrors = SslPolicyErrors.None;

        using var timeoutCts = new CancellationTokenSource(clampedTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        try
        {
            using var tcpClient = new TcpClient();
            await tcpClient.ConnectAsync(cleanHost, port, linkedCts.Token).ConfigureAwait(false);

            using var sslStream = new SslStream(
                tcpClient.GetStream(),
                leaveInnerStreamOpen: false,
                userCertificateValidationCallback: (_, certificate, chain, policyErrors) =>
                {
                    capturedPolicyErrors = policyErrors;
                    if (certificate is not null)
                    {
                        capturedCert = new X509Certificate2(certificate);
                    }

                    if (chain is not null)
                    {
                        foreach (X509ChainElement element in chain.ChainElements)
                        {
                            if (!string.IsNullOrWhiteSpace(element.Certificate.Subject))
                            {
                                chainSubjects.Add(element.Certificate.Subject);
                            }
                        }
                    }

                    // Always allow handshake completion so expired or self-signed certs can still be inspected.
                    return true;
                });

            var authOptions = new SslClientAuthenticationOptions
            {
                TargetHost = cleanHost,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };

            await sslStream.AuthenticateAsClientAsync(authOptions, linkedCts.Token).ConfigureAwait(false);
            sw.Stop();

            if (capturedCert is null && sslStream.RemoteCertificate is not null)
            {
                capturedCert = new X509Certificate2(sslStream.RemoteCertificate);
            }

            if (capturedCert is null)
            {
                return new TlsCertInspectionResult
                {
                    Host = cleanHost,
                    Port = port,
                    Success = false,
                    ElapsedMs = sw.ElapsedMilliseconds,
                    Error = "TLS handshake completed, but no server certificate was presented."
                };
            }

            DateTimeOffset notBefore = new DateTimeOffset(capturedCert.NotBefore.ToUniversalTime(), TimeSpan.Zero);
            DateTimeOffset notAfter = new DateTimeOffset(capturedCert.NotAfter.ToUniversalTime(), TimeSpan.Zero);
            DateTimeOffset now = DateTimeOffset.UtcNow;

            int daysRemaining = (int)Math.Floor((notAfter - now).TotalDays);
            bool isExpired = now > notAfter;
            bool isNotYetValid = now < notBefore;

            string sha256 = FormatThumbprint(capturedCert.GetCertHashString(HashAlgorithmName.SHA256));
            string sha1 = FormatThumbprint(capturedCert.Thumbprint);
            (string keyAlgo, int keyBits) = ExtractPublicKeyInfo(capturedCert);
            IReadOnlyList<string> sans = ExtractSubjectAlternativeNames(capturedCert);

            string cipherSuite;
            try
            {
                cipherSuite = sslStream.NegotiatedCipherSuite.ToString();
            }
            catch
            {
                cipherSuite = "Negotiated";
            }

            return new TlsCertInspectionResult
            {
                Host = cleanHost,
                Port = port,
                Success = true,
                Protocol = sslStream.SslProtocol.ToString(),
                CipherSuite = cipherSuite,
                Subject = capturedCert.Subject,
                Issuer = capturedCert.Issuer,
                NotBefore = notBefore,
                NotAfter = notAfter,
                DaysRemaining = daysRemaining,
                IsExpired = isExpired,
                IsNotYetValid = isNotYetValid,
                ThumbprintSha256 = sha256,
                ThumbprintSha1 = sha1,
                SerialNumber = capturedCert.SerialNumber,
                SanDnsNames = sans,
                PublicKeyAlgorithm = keyAlgo,
                PublicKeyBits = keyBits,
                PolicyErrors = capturedPolicyErrors.ToString(),
                ChainSubjects = chainSubjects,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new TlsCertInspectionResult
            {
                Host = cleanHost,
                Port = port,
                Success = false,
                ElapsedMs = sw.ElapsedMilliseconds,
                Error = $"TLS handshake timed out after {clampedTimeout} ms."
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new TlsCertInspectionResult
            {
                Host = cleanHost,
                Port = port,
                Success = false,
                ElapsedMs = sw.ElapsedMilliseconds,
                Error = ex.InnerException?.Message ?? ex.Message
            };
        }
        finally
        {
            capturedCert?.Dispose();
        }
    }

    public static string CleanHostName(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        string trimmed = input.Trim();
        if (trimmed.Contains("://", StringComparison.Ordinal))
        {
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? parsed) && !string.IsNullOrWhiteSpace(parsed.Host))
            {
                return parsed.Host;
            }
        }

        int slashIdx = trimmed.IndexOf('/');
        if (slashIdx >= 0)
        {
            trimmed = trimmed[..slashIdx];
        }

        // Strip trailing :port for IPv4 / hostname (leave bracketed or bare IPv6 intact).
        if (!trimmed.StartsWith('[') && trimmed.Count(c => c == ':') == 1)
        {
            int colonIdx = trimmed.IndexOf(':');
            if (int.TryParse(trimmed[(colonIdx + 1)..], out _))
            {
                trimmed = trimmed[..colonIdx];
            }
        }

        return trimmed.Trim();
    }

    private static (string Algorithm, int KeyBits) ExtractPublicKeyInfo(X509Certificate2 cert)
    {
        try
        {
            using RSA? rsa = cert.GetRSAPublicKey();
            if (rsa is not null)
            {
                return ($"RSA ({rsa.KeySize}-bit)", rsa.KeySize);
            }

            using ECDsa? ecdsa = cert.GetECDsaPublicKey();
            if (ecdsa is not null)
            {
                return ($"ECDSA ({ecdsa.KeySize}-bit)", ecdsa.KeySize);
            }

            using DSA? dsa = cert.GetDSAPublicKey();
            if (dsa is not null)
            {
                return ($"DSA ({dsa.KeySize}-bit)", dsa.KeySize);
            }
        }
        catch
        {
            // Fallback to OID name below.
        }

        string friendly = cert.PublicKey?.Oid?.FriendlyName ?? cert.PublicKey?.Oid?.Value ?? "Unknown";
        return (friendly, 0);
    }

    private static IReadOnlyList<string> ExtractSubjectAlternativeNames(X509Certificate2 cert)
    {
        var names = new List<string>();
        foreach (X509Extension ext in cert.Extensions)
        {
            if (!string.Equals(ext.Oid?.Value, "2.5.29.17", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var sanExt = new X509SubjectAlternativeNameExtension(ext.RawData, ext.Critical);
                foreach (string dns in sanExt.EnumerateDnsNames())
                {
                    if (!string.IsNullOrWhiteSpace(dns))
                    {
                        names.Add(dns);
                    }
                }

                foreach (IPAddress ip in sanExt.EnumerateIPAddresses())
                {
                    names.Add($"IP:{ip}");
                }
            }
            catch
            {
                // Fallback to parsing formatted extension text.
                string formatted = ext.Format(multiLine: true);
                foreach (string line in formatted.Split(new[] { '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = line.Trim();
                    int eqIdx = trimmed.IndexOf('=');
                    if (eqIdx > 0 && eqIdx < trimmed.Length - 1)
                    {
                        names.Add(trimmed[(eqIdx + 1)..].Trim());
                    }
                    else if (!string.IsNullOrWhiteSpace(trimmed))
                    {
                        names.Add(trimmed);
                    }
                }
            }
        }

        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string FormatThumbprint(string? rawHex)
    {
        if (string.IsNullOrWhiteSpace(rawHex))
        {
            return string.Empty;
        }

        string clean = rawHex.Replace(":", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant();
        if (clean.Length < 4 || clean.Length % 2 != 0)
        {
            return clean;
        }

        var sb = new StringBuilder(clean.Length + (clean.Length / 2));
        for (int i = 0; i < clean.Length; i += 2)
        {
            if (i > 0)
            {
                sb.Append(':');
            }

            sb.Append(clean, i, 2);
        }

        return sb.ToString();
    }
}
