using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Numerics;
using System.Text.Json;

namespace AirFilter;

static class Whitelist
{
    private sealed record Country(string Name, string[] Prefixes);
    private static readonly Lazy<Dictionary<string, Country>> Countries = new(() =>
    {
        using var resource = typeof(Whitelist).Assembly.GetManifestResourceStream("AirFilter.WhitelistCountries")
            ?? throw new InvalidOperationException("The country IP database is missing.");
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<string, Country>>(gzip)
            ?? throw new InvalidOperationException("The country IP database is invalid.");
    });

    public static string Website(string input)
    {
        var value = input.Trim();
        if (value.StartsWith("*.")) value = value[2..];
        if (!value.Contains("://")) value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("https" or "http") || uri.UserInfo.Length != 0 ||
            uri.HostNameType != UriHostNameType.Dns || !uri.IdnHost.Contains('.'))
            throw new FormatException("Enter a website domain or HTTP(S) URL.");
        return "domain:" + uri.IdnHost.TrimEnd('.').ToLowerInvariant();
    }

    public static string CountryRule(string input)
    {
        var value = input.Trim();
        var code = Countries.Value.Keys.FirstOrDefault(key =>
            key.Equals(value, StringComparison.OrdinalIgnoreCase) ||
            Countries.Value[key].Name.Equals(value, StringComparison.OrdinalIgnoreCase));
        return code is null ? throw new FormatException("Enter a country name in English or a two-letter code, such as IR.")
            : "country:" + code;
    }

    public static string AddressRule(string input)
    {
        var value = input.Trim();
        if (value.Contains('-'))
        {
            var ends = value.Split('-', StringSplitOptions.TrimEntries);
            if (ends.Length != 2) throw new FormatException("Enter a valid IP range.");
            var first = ParseAddress(ends[0]);
            var last = ParseAddress(ends[1]);
            if (first.AddressFamily != last.AddressFamily || Number(first) > Number(last))
                throw new FormatException("Use an ascending IP range of the same address family.");
            return $"{first}-{last}";
        }
        var parts = value.Split('/');
        var address = ParseAddress(parts[0]);
        if (parts.Length == 1) return address.ToString();
        var width = address.GetAddressBytes().Length * 8;
        if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) ||
            prefix < 0 || prefix > width)
            throw new FormatException("Enter a valid CIDR prefix.");
        var hostBits = width - prefix;
        return $"{ToAddress(Number(address) >> hostBits << hostBits, width / 8)}/{prefix}";
    }

    public static string Label(string rule)
    {
        if (rule.StartsWith("domain:", StringComparison.Ordinal)) return rule[7..];
        if (rule.StartsWith("country:", StringComparison.Ordinal))
        {
            var code = rule[8..];
            return Countries.Value.TryGetValue(code, out var country) ? $"{country.Name} ({code})" : code;
        }
        return rule;
    }

    public static string[] Domains(IEnumerable<string> rules) => rules
        .Where(rule => rule.StartsWith("domain:", StringComparison.Ordinal))
        .Select(rule => rule[7..]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static string[] Prefixes(IEnumerable<string> rules) => rules
        .Where(rule => !rule.StartsWith("domain:", StringComparison.Ordinal))
        .SelectMany(PrefixesForRule).Distinct(StringComparer.Ordinal).ToArray();

    private static IEnumerable<string> PrefixesForRule(string rule)
    {
        if (rule.StartsWith("country:", StringComparison.Ordinal))
            return Countries.Value.TryGetValue(rule[8..], out var country) ? country.Prefixes
                : throw new FormatException("The selected country is unavailable in the IP database.");
        var normalized = AddressRule(rule);
        if (normalized.Contains('/')) return new[] { normalized };
        if (!normalized.Contains('-'))
        {
            var address = ParseAddress(normalized);
            return new[] { $"{address}/{address.GetAddressBytes().Length * 8}" };
        }
        var ends = normalized.Split('-');
        return RangePrefixes(ParseAddress(ends[0]), ParseAddress(ends[1]));
    }

    private static IEnumerable<string> RangePrefixes(IPAddress first, IPAddress last)
    {
        var size = first.GetAddressBytes().Length;
        var width = size * 8;
        var current = Number(first);
        var end = Number(last);
        while (current <= end)
        {
            var hostBits = 0;
            while (hostBits < width)
            {
                var block = BigInteger.One << (hostBits + 1);
                if (current % block != 0 || current + block - 1 > end) break;
                hostBits++;
            }
            yield return $"{ToAddress(current, size)}/{width - hostBits}";
            current += BigInteger.One << hostBits;
        }
    }

    private static IPAddress ParseAddress(string value)
    {
        if (value.Contains('%') || !IPAddress.TryParse(value, out var address))
            throw new FormatException("Enter a valid IPv4 or IPv6 address, CIDR, or IP range.");
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    private static BigInteger Number(IPAddress address) => new(address.GetAddressBytes(), isUnsigned: true, isBigEndian: true);

    private static IPAddress ToAddress(BigInteger number, int size)
    {
        var bytes = number.ToByteArray(isUnsigned: true, isBigEndian: true);
        var address = new byte[size];
        bytes.CopyTo(address, size - bytes.Length);
        return new IPAddress(address);
    }
}