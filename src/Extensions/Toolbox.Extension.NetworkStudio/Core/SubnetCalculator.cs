using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Toolbox.Extension.NetworkStudio.Core;

/// <summary>
/// Pure, exact IPv4/CIDR subnet calculator supporting prefixes <c>/0</c> through <c>/32</c>,
/// including RFC 3021 (<c>/31</c> point-to-point) and <c>/32</c> host route edge cases,
/// RFC 1918 / Loopback / Link-Local / CGNAT classification, and binary octet formatting.
/// </summary>
public static class SubnetCalculator
{
    public static IReadOnlyList<(string Cidr, string Label)> CommonPresets { get; } =
    [
        ("192.168.1.42/24", "Home / Office LAN (/24)"),
        ("10.0.0.0/16", "VPC / Cloud Subnet (/16)"),
        ("172.16.40.12/20", "Private Cluster (/20)"),
        ("192.168.10.5/26", "62-Host Segment (/26)"),
        ("10.20.30.5/30", "Classic Router Link (/30)"),
        ("198.51.100.2/31", "RFC 3021 P2P Link (/31)"),
        ("127.0.0.1/32", "Loopback Host Route (/32)"),
        ("0.0.0.0/0", "IPv4 Default Route (/0)")
    ];

    public static SubnetCalculationResult Calculate(string input)
    {
        if (!TryCalculate(input, out SubnetCalculationResult? result, out string? error) || result is null)
        {
            throw new FormatException(error ?? $"Invalid IPv4/CIDR expression: '{input}'.");
        }

        return result;
    }

    public static bool TryCalculate(
        string? input,
        out SubnetCalculationResult? result,
        out string? error)
    {
        result = null;
        error = null;

        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Enter an IPv4 CIDR block such as 192.168.1.42/24.";
            return false;
        }

        string trimmed = input.Trim();
        string ipPart;
        int prefixLength;

        int slashIdx = trimmed.IndexOf('/');
        if (slashIdx >= 0)
        {
            ipPart = trimmed[..slashIdx].Trim();
            string suffix = trimmed[(slashIdx + 1)..].Trim();

            if (int.TryParse(suffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPrefix))
            {
                if (parsedPrefix is < 0 or > 32)
                {
                    error = $"CIDR prefix '/{parsedPrefix}' must be between /0 and /32.";
                    return false;
                }

                prefixLength = parsedPrefix;
            }
            else if (TryParseDottedMaskToPrefix(suffix, out int maskPrefix))
            {
                prefixLength = maskPrefix;
            }
            else
            {
                error = $"Invalid CIDR prefix or subnet mask '{suffix}'. Use /0 through /32 (e.g. /24).";
                return false;
            }
        }
        else
        {
            string[] spaceParts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (spaceParts.Length == 2 && TryParseDottedMaskToPrefix(spaceParts[1], out int maskPrefix))
            {
                ipPart = spaceParts[0];
                prefixLength = maskPrefix;
            }
            else if (spaceParts.Length == 1)
            {
                ipPart = spaceParts[0];
                prefixLength = 32;
            }
            else
            {
                error = "Expected format 'IP/prefix' (e.g. 192.168.1.42/24) or 'IP mask' (e.g. 192.168.1.42 255.255.255.0).";
                return false;
            }
        }

        if (!TryParseStrictIPv4(ipPart, out uint ipValue))
        {
            error = $"'{ipPart}' is not a valid IPv4 address (expected four 0–255 octets).";
            return false;
        }

        // Branch explicitly on prefixLength == 0 because C# uint shifts mask shift counts by & 31.
        uint maskValue = prefixLength == 0 ? 0u : (0xFFFFFFFFu << (32 - prefixLength));
        uint wildcardValue = ~maskValue;
        uint networkValue = ipValue & maskValue;
        uint broadcastValue = networkValue | wildcardValue;

        ulong totalAddresses = 1UL << (32 - prefixLength);
        ulong usableHosts;
        uint firstUsableValue;
        uint lastUsableValue;
        string? specialNote = null;

        if (prefixLength == 32)
        {
            usableHosts = 1UL;
            firstUsableValue = networkValue;
            lastUsableValue = networkValue;
            specialNote = "Host route (/32) — addresses a single IPv4 host.";
        }
        else if (prefixLength == 31)
        {
            // RFC 3021: /31 point-to-point links have 2 usable host addresses (network & broadcast).
            usableHosts = 2UL;
            firstUsableValue = networkValue;
            lastUsableValue = broadcastValue;
            specialNote = "Point-to-point link (/31, RFC 3021) — both addresses are usable.";
        }
        else if (prefixLength == 0)
        {
            usableHosts = totalAddresses - 2UL;
            firstUsableValue = networkValue + 1u;
            lastUsableValue = broadcastValue - 1u;
            specialNote = "Default route (/0) — spans the entire IPv4 address space.";
        }
        else
        {
            usableHosts = totalAddresses - 2UL;
            firstUsableValue = networkValue + 1u;
            lastUsableValue = broadcastValue - 1u;
        }

        string formattedIp = UIntToIPv4(ipValue);
        (bool isRfc1918, string scope) = ClassifyScope(ipValue);

        result = new SubnetCalculationResult
        {
            InputCidr = $"{formattedIp}/{prefixLength}",
            IpAddress = formattedIp,
            PrefixLength = prefixLength,
            NetworkAddress = UIntToIPv4(networkValue),
            BroadcastAddress = UIntToIPv4(broadcastValue),
            FirstUsableHost = UIntToIPv4(firstUsableValue),
            LastUsableHost = UIntToIPv4(lastUsableValue),
            SubnetMask = UIntToIPv4(maskValue),
            WildcardMask = UIntToIPv4(wildcardValue),
            TotalAddresses = totalAddresses,
            UsableHosts = usableHosts,
            IpClass = ClassifyIpClass(ipValue),
            IsPrivateRfc1918 = isRfc1918,
            AddressScope = scope,
            BinaryIp = UIntToDottedBinary(ipValue),
            BinaryMask = UIntToDottedBinary(maskValue),
            BinaryNetwork = UIntToDottedBinary(networkValue),
            BinaryBroadcast = UIntToDottedBinary(broadcastValue),
            SpecialNote = specialNote
        };

        return true;
    }

    public static string BuildSummaryText(SubnetCalculationResult r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"CIDR Input:       {r.InputCidr}");
        sb.AppendLine($"Network Address:  {r.NetworkAddress}/{r.PrefixLength}");
        sb.AppendLine($"Broadcast:        {r.BroadcastAddress}");
        sb.AppendLine($"First Usable:     {r.FirstUsableHost}");
        sb.AppendLine($"Last Usable:      {r.LastUsableHost}");
        sb.AppendLine($"Subnet Mask:      {r.SubnetMask}");
        sb.AppendLine($"Wildcard Mask:    {r.WildcardMask}");
        sb.AppendLine($"Usable Hosts:     {r.UsableHosts:N0} (Total: {r.TotalAddresses:N0})");
        sb.AppendLine($"Class / Scope:    {r.IpClass} · {r.AddressScope}");
        sb.AppendLine($"Binary IP:        {r.BinaryIp}");
        sb.AppendLine($"Binary Mask:      {r.BinaryMask}");
        sb.AppendLine($"Binary Network:   {r.BinaryNetwork}");
        if (!string.IsNullOrWhiteSpace(r.SpecialNote))
        {
            sb.AppendLine($"Note:             {r.SpecialNote}");
        }

        return sb.ToString().TrimEnd();
    }

    public static bool TryParseStrictIPv4(string input, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        string[] octets = input.Trim().Split('.');
        if (octets.Length != 4)
        {
            return false;
        }

        uint acc = 0;
        for (int i = 0; i < 4; i++)
        {
            string part = octets[i];
            if (part.Length == 0 || part.Length > 3)
            {
                return false;
            }

            if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out byte b))
            {
                return false;
            }

            acc = (acc << 8) | b;
        }

        // Cross-check with IPAddress.TryParse for sanity.
        if (!IPAddress.TryParse(input.Trim(), out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        value = acc;
        return true;
    }

    private static bool TryParseDottedMaskToPrefix(string maskText, out int prefixLength)
    {
        prefixLength = 0;
        if (!TryParseStrictIPv4(maskText, out uint mask))
        {
            return false;
        }

        // A valid subnet mask has contiguous 1-bits from MSB followed by contiguous 0-bits.
        int prefix = 0;
        bool seenZero = false;
        for (int bit = 31; bit >= 0; bit--)
        {
            bool isOne = ((mask >> bit) & 1u) == 1u;
            if (isOne)
            {
                if (seenZero)
                {
                    return false;
                }

                prefix++;
            }
            else
            {
                seenZero = true;
            }
        }

        prefixLength = prefix;
        return true;
    }

    private static string UIntToIPv4(uint value)
    {
        return $"{(value >> 24) & 0xFF}.{(value >> 16) & 0xFF}.{(value >> 8) & 0xFF}.{value & 0xFF}";
    }

    private static string UIntToDottedBinary(uint value)
    {
        string o1 = Convert.ToString((value >> 24) & 0xFF, 2).PadLeft(8, '0');
        string o2 = Convert.ToString((value >> 16) & 0xFF, 2).PadLeft(8, '0');
        string o3 = Convert.ToString((value >> 8) & 0xFF, 2).PadLeft(8, '0');
        string o4 = Convert.ToString(value & 0xFF, 2).PadLeft(8, '0');
        return $"{o1}.{o2}.{o3}.{o4}";
    }

    private static string ClassifyIpClass(uint ip)
    {
        uint firstOctet = (ip >> 24) & 0xFF;
        return firstOctet switch
        {
            <= 127 => "Class A",
            <= 191 => "Class B",
            <= 223 => "Class C",
            <= 239 => "Class D (Multicast)",
            _ => "Class E (Reserved)"
        };
    }

    private static (bool IsPrivateRfc1918, string Scope) ClassifyScope(uint ip)
    {
        uint first = (ip >> 24) & 0xFF;
        uint second = (ip >> 16) & 0xFF;
        uint third = (ip >> 8) & 0xFF;

        // RFC 1918 private ranges: 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16
        if (first == 10 ||
            (first == 172 && second is >= 16 and <= 31) ||
            (first == 192 && second == 168))
        {
            return (true, "Private (RFC 1918)");
        }

        if (first == 127)
        {
            return (false, "Loopback (RFC 1122)");
        }

        if (first == 169 && second == 254)
        {
            return (false, "Link-Local (RFC 3927)");
        }

        if (first == 100 && second is >= 64 and <= 127)
        {
            return (false, "Carrier-Grade NAT (RFC 6598)");
        }

        if (first == 0)
        {
            return (false, "Unspecified / This Network");
        }

        if (ip == 0xFFFFFFFFu)
        {
            return (false, "Limited Broadcast");
        }

        if (first is >= 224 and <= 239)
        {
            return (false, "Multicast (RFC 5771)");
        }

        if (first >= 240)
        {
            return (false, "Reserved (Future Use)");
        }

        if ((first == 192 && second == 0 && third == 2) ||
            (first == 198 && second == 51 && third == 100) ||
            (first == 203 && second == 0 && third == 113))
        {
            return (false, "Documentation (TEST-NET)");
        }

        return (false, "Public Routable");
    }
}
