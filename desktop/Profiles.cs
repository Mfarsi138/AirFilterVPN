using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AirFilter;

sealed record Profile(string Id, string Name, string Protocol, string ServerJson)
{
    public override string ToString() => Name;
}

sealed class Settings
{
    public List<Profile> Profiles { get; set; } = [];
    public List<string> DirectApps { get; set; } = [];
    public List<string> DirectIps { get; set; } = [];
    public List<string> TriggerApps { get; set; } = [];
    public string? Selected { get; set; }
    public string? DefaultProfile { get; set; }
    public bool AutoPick { get; set; }
    public bool AndroidAutoConnect { get; set; }
    public bool Persian { get; set; }
    public PairedAirFilter? PairedHost { get; set; }
    public bool AutoPeer { get; set; }
    public string? PairingToken { get; set; }

    public static Settings Load(string file) =>
        File.Exists(file) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(file)) ?? new() : new();

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this));
        File.Move(temporary, file, overwrite: true);
    }
}

static class Profiles
{
    private static readonly JsonSerializerOptions Formatted = new() { WriteIndented = true };

    public static Profile FromPeer(VpnShare share)
    {
        share.Validate();
        return Create("AirFilter shared connection", new JsonObject
        {
            ["type"] = "socks", ["server"] = share.Address, ["server_port"] = share.Port,
            ["version"] = "5", ["username"] = VpnShare.Username, ["password"] = share.Password,
            ["udp_over_tcp"] = true,
        });
    }

    public static Profile[] Import(string source)
    {
        if (source.Length > 500_000) throw new FormatException("The selected configuration is too large.");
        var text = source.Trim().TrimStart('\uFEFF').Trim();
        if (text.StartsWith('{')) return [ReadJson(text)];
        if (text.StartsWith('[')) return [ReadWireGuard(text)];
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith('#')).ToArray();
        if (lines.Length == 0) throw new FormatException("Paste a server link or open a configuration file.");
        return lines.Select(line => line.StartsWith("vless://", StringComparison.OrdinalIgnoreCase) ? ReadVless(line)
            : line.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase) ? ReadVmess(line)
            : throw new FormatException("Use a VLESS link, a VMess link, a WireGuard .conf, or sing-box JSON.")).ToArray();
    }

    public static Profile Edit(Profile previous, string name, string server, string port, string json, bool raw)
    {
        var node = JsonNode.Parse(json)?.AsObject() ?? throw new FormatException("Expected a JSON object.");
        if (!raw)
        {
            var endpoint = Endpoint(node);
            endpoint[node["type"]?.ToString() == "wireguard" ? "address" : "server"] = ValidateHost(server);
            endpoint[node["type"]?.ToString() == "wireguard" ? "port" : "server_port"] = ValidatePort(port);
        }
        return Create(name, node) with { Id = previous.Id };
    }

    public static (string Server, string Port) Address(Profile profile)
    {
        var node = JsonNode.Parse(profile.ServerJson)!.AsObject();
        var endpoint = Endpoint(node);
        return profile.Protocol == "wireguard" ? (endpoint["address"]!.ToString(), endpoint["port"]!.ToString())
            : (endpoint["server"]!.ToString(), endpoint["server_port"]!.ToString());
    }

    public static string ExportQr(Profile profile)
    {
        var config = Config(profile, []);
        var server = (profile.Protocol == "wireguard" ? config["endpoints"]![0] : config["outbounds"]![1])!.AsObject();
        var directTag = profile.Name.Equals("airfilter-direct", StringComparison.Ordinal) ? "direct" : "airfilter-direct";
        config["outbounds"]![0]!["tag"] = directTag;
        server["tag"] = profile.Name;
        config["route"]!["final"] = profile.Name;
        config["route"]!["default_domain_resolver"] = "bootstrap";
        config["inbounds"]![0]!.AsObject().Remove("interface_name");
        var dns = config["dns"]!.AsObject();
        var servers = (JsonArray)dns["servers"]!;
        servers[0] = new JsonObject { ["type"] = "udp", ["tag"] = "bootstrap", ["server"] = "1.1.1.1" };
        foreach (var address in servers.Skip(1).OfType<JsonObject>()) address["detour"] = profile.Name;
        if (servers.Count == 1)
        {
            servers.Add(new JsonObject { ["type"] = "https", ["tag"] = "remote", ["server"] = "1.1.1.1", ["detour"] = profile.Name });
            dns["final"] = "remote";
        }
        return config.ToJsonString();
    }

    public static JsonObject Config(Profile profile, IReadOnlyList<string> bypass, int? proxyPort = null,
        IReadOnlyList<string>? directIps = null, bool android = false, bool tunnelDns = false, VpnShare? share = null)
    {
        var server = JsonNode.Parse(profile.ServerJson)!.AsObject();
        var wireGuardDns = server["airfilter_dns"] is JsonArray configuredDns
            ? configuredDns.Select(value => value!.ToString()).Where(value => IPAddress.TryParse(value, out _)).ToArray()
            : [];
        server.Remove("airfilter_dns");
        var endpoint = profile.Protocol == "wireguard";
        server["tag"] = "vpn";
        var rules = new JsonArray();
        var domains = proxyPort is null ? Whitelist.Domains(directIps ?? []) : [];
        if (proxyPort is null)
        {
            rules.Add(new JsonObject { ["port"] = 53, ["action"] = "hijack-dns" });
            var addresses = Whitelist.Prefixes(directIps ?? []);
            if (addresses.Length > 0)
                rules.Add(new JsonObject { ["ip_cidr"] = Strings(addresses), ["outbound"] = "direct" });
            if (!android && bypass.Count > 0) rules.Add(new JsonObject { ["process_path"] = Strings(bypass), ["outbound"] = "direct" });
            if (domains.Length > 0)
            {
                rules.Add(new JsonObject { ["action"] = "sniff" });
                rules.Add(new JsonObject { ["domain_suffix"] = Strings(domains), ["outbound"] = "direct" });
            }
        }
        var outbounds = new JsonArray(new JsonObject { ["type"] = "direct", ["tag"] = "direct" });
        if (!endpoint) outbounds.Add(server);
        var dnsServers = new JsonArray(android
            ? new JsonObject { ["type"] = "udp", ["tag"] = "bootstrap", ["server"] = "1.1.1.1" }
            : new JsonObject { ["type"] = "local", ["tag"] = "system" });
        for (var index = 0; index < wireGuardDns.Length; index++)
            dnsServers.Add(new JsonObject { ["type"] = "udp", ["tag"] = $"wg-dns-{index}", ["server"] = wireGuardDns[index], ["detour"] = "vpn" });
        var useVpnDns = android || tunnelDns || share is not null;
        if (useVpnDns && wireGuardDns.Length == 0)
            dnsServers.Add(new JsonObject { ["type"] = "https", ["tag"] = "vpn-dns", ["server"] = "1.1.1.1", ["detour"] = "vpn" });
        if (endpoint && proxyPort is not null && !android)
        {
            if (server["address"] is not JsonArray addresses || addresses.Count == 0)
                throw new FormatException("WireGuard needs an interface address.");
            var allowed = Endpoint(server)["allowed_ips"] as JsonArray;
            var ipv4 = addresses.Any(address => address?.ToString().Contains(':') == false);
            var ipv6 = addresses.Any(address => address?.ToString().Contains(':') == true);
            if (allowed?.Any(prefix => prefix?.ToString() == "0.0.0.0/0") == true &&
                allowed.Any(prefix => prefix?.ToString() == "::/0") == false)
                ipv6 = false;
            if (allowed?.Any(prefix => prefix?.ToString() == "::/0") == true &&
                allowed.Any(prefix => prefix?.ToString() == "0.0.0.0/0") == false)
                ipv4 = false;
            // Mixed-proxy requests arrive as hostnames, unlike traffic from the Windows TUN.
            rules.Add(new JsonObject
            {
                ["action"] = "resolve", ["server"] = wireGuardDns.Length > 0 ? "wg-dns-0" : "system",
                ["strategy"] = !ipv4 ? "ipv6_only" : ipv6 ? "prefer_ipv4" : "ipv4_only",
            });
        }
        var result = new JsonObject
        {
            ["log"] = new JsonObject { ["level"] = "warn" },
            ["dns"] = new JsonObject { ["servers"] = dnsServers, ["final"] = wireGuardDns.Length > 0 ? "wg-dns-0" : useVpnDns ? "vpn-dns" : "system" },
            ["inbounds"] = proxyPort is int port
                ? new JsonArray(new JsonObject { ["type"] = "mixed", ["listen"] = "127.0.0.1", ["listen_port"] = port })
                : new JsonArray(new JsonObject
                {
                    ["type"] = "tun", ["tag"] = "airfilter-tun", ["interface_name"] = "AirFilter",
                    ["address"] = Strings(new[] { "172.29.244.1/30", "fdfe:dcba:9876::1/126" }),
                    ["auto_route"] = true, ["strict_route"] = true, ["stack"] = "mixed",
                }),
            ["outbounds"] = outbounds,
            ["route"] = new JsonObject
            {
                ["rules"] = rules, ["auto_detect_interface"] = !endpoint || proxyPort is null || android,
                ["default_domain_resolver"] = android ? "bootstrap" : "system", ["final"] = "vpn",
            },
        };
        if (profile.Protocol == "socks" && proxyPort is null)
            result["inbounds"]![0]!["route_exclude_address"] = new JsonArray(server["server"]!.ToString() + "/32");
        if (share is not null && proxyPort is null)
        {
            share.Validate();
            result["inbounds"]!.AsArray().Add(new JsonObject
            {
                ["type"] = "mixed", ["tag"] = "airfilter-share",
                ["listen"] = share.Address, ["listen_port"] = share.Port,
                ["users"] = new JsonArray(new JsonObject { ["username"] = VpnShare.Username, ["password"] = share.Password }),
            });
            rules.Insert(0, new JsonObject { ["inbound"] = "airfilter-share", ["outbound"] = "vpn" });
            if (endpoint)
                rules.Insert(0, new JsonObject
                {
                    ["inbound"] = "airfilter-share", ["action"] = "resolve",
                    ["server"] = wireGuardDns.Length > 0 ? "wg-dns-0" : "vpn-dns",
                });
        }
        if (domains.Length > 0)
            result["dns"]!["rules"] = new JsonArray(new JsonObject
            {
                ["domain_suffix"] = Strings(domains), ["action"] = "route", ["server"] = android ? "bootstrap" : "system",
            });
        if (android && proxyPort is null)
        {
            var tun = result["inbounds"]![0]!.AsObject();
            tun.Remove("interface_name");
            if (bypass.Count > 0) tun["exclude_package"] = Strings(bypass);
        }
        if (endpoint) result["endpoints"] = new JsonArray(server);
        return result;
    }

    private static Profile ReadJson(string text)
    {
        var json = JsonNode.Parse(text)?.AsObject() ?? throw new FormatException("Expected a JSON object.");
        if (json["type"] is not null) return Create(json["tag"]?.ToString(), json);
        var candidates = new[] { json["endpoints"] as JsonArray, json["outbounds"] as JsonArray }
            .Where(array => array is not null).SelectMany(array => array!).OfType<JsonObject>()
            .Where(node => node["type"]?.ToString() is "vless" or "vmess" or "wireguard").ToArray();
        if (candidates.Length != 1) throw new FormatException("Import JSON with one VLESS, VMess, or WireGuard server.");
        var server = candidates[0];
        if (server["type"]?.ToString() == "wireguard" && json["dns"]?["servers"] is JsonArray servers)
        {
            var configured = servers.OfType<JsonObject>()
                .Where(entry => entry["type"]?.ToString() == "udp" &&
                    entry["tag"]?.ToString().StartsWith("wg-dns-", StringComparison.Ordinal) == true &&
                    entry["detour"]?.ToString() == server["tag"]?.ToString())
                .Select(entry => entry["server"]?.ToString() ?? "")
                .Where(address => IPAddress.TryParse(address, out _)).ToArray();
            if (configured.Length > 0) server["airfilter_dns"] = Strings(configured);
        }
        return Create(server["tag"]?.ToString(), server);
    }

    private static Profile ReadVless(string text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) throw new FormatException("Invalid VLESS link.");
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            query[Uri.UnescapeDataString(parts[0])] = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
        }
        string Field(string key, string fallback = "") => query.GetValueOrDefault(key, fallback);
        if (Field("encryption", "none") is not ("none" or "")) throw new FormatException("This VLESS encryption mode is unsupported.");
        if (Field("headerType", "none") is not ("none" or "")) throw new FormatException("This VLESS header type is unsupported.");
        var node = new JsonObject
        {
            ["type"] = "vless", ["server"] = ValidateHost(uri.Host), ["server_port"] = ValidatePort(uri.Port.ToString()),
            ["uuid"] = ValidateUuid(uri.UserInfo),
        };
        if (Field("flow").Length > 0) node["flow"] = Field("flow");
        AddTransport(node, Field("type", "tcp"), Field("path"), Field("host"), Field("serviceName"));
        AddTls(node, Field("security", "none"), Field("sni", uri.Host), Field("fp"), Field("pbk"), Field("sid"));
        return Create(Uri.UnescapeDataString(uri.Fragment.TrimStart('#')), node);
    }

    private static Profile ReadVmess(string text)
    {
        var base64 = text[8..].Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        var input = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(base64)))!.AsObject();
        string Field(string key, string fallback = "") => input[key]?.ToString() ?? fallback;
        if (Field("aid", "0") is not ("0" or "")) throw new FormatException("VMess alterId must be zero.");
        if (Field("type", "none") is not ("none" or "")) throw new FormatException("This VMess header type is unsupported.");
        var node = new JsonObject
        {
            ["type"] = "vmess", ["server"] = ValidateHost(Field("add")), ["server_port"] = ValidatePort(Field("port")),
            ["uuid"] = ValidateUuid(Field("id")), ["security"] = Field("scy", "auto"), ["alter_id"] = 0,
        };
        var host = Field("host");
        var path = Field("path");
        AddTransport(node, Field("net", "tcp"), path, host, path);
        AddTls(node, Field("tls", "none"), Field("sni", host.Length == 0 ? Field("add") : host), Field("fp"), "", "");
        return Create(Field("ps"), node);
    }

    private static Profile ReadWireGuard(string text)
    {
        var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var peer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? section = null;
        var foundPeer = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#', 2)[0].Trim();
            if (line.Length == 0) continue;
            if (line.Equals("[Interface]", StringComparison.OrdinalIgnoreCase)) { section = local; continue; }
            if (line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase))
            {
                if (foundPeer) throw new FormatException("Import a WireGuard profile with one peer.");
                foundPeer = true;
                section = peer;
                continue;
            }
            var pair = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (section is null || pair.Length != 2 || !section.TryAdd(pair[0], pair[1])) throw new FormatException("Invalid WireGuard configuration.");
        }
        string Local(string key) => local.GetValueOrDefault(key, "");
        string Peer(string key) => peer.GetValueOrDefault(key, "");
        if (local.Keys.Any(key => !new[] { "Address", "PrivateKey", "DNS", "MTU" }.Contains(key, StringComparer.OrdinalIgnoreCase)))
            throw new FormatException("Use a WireGuard profile without custom interface scripts.");
        if (!Uri.TryCreate("wg://" + Peer("Endpoint"), UriKind.Absolute, out var uri))
            throw new FormatException("WireGuard peer needs an endpoint with a port.");
        var allowed = List(Peer("AllowedIPs"));
        var interfaceAddresses = List(Local("Address"));
        if ((!allowed.Contains("0.0.0.0/0") && !allowed.Contains("::/0")) || interfaceAddresses.Length == 0)
            throw new FormatException("Import a full-tunnel WireGuard profile with an interface address.");
        var p = new JsonObject
        {
            ["address"] = ValidateHost(uri.Host), ["port"] = ValidatePort(uri.Port.ToString()),
            ["public_key"] = ValidateKey(Peer("PublicKey")), ["allowed_ips"] = Strings(allowed),
        };
        if (Peer("PresharedKey").Length > 0) p["pre_shared_key"] = ValidateKey(Peer("PresharedKey"));
        if (Peer("PersistentKeepalive").Length > 0 && int.TryParse(Peer("PersistentKeepalive"), out var keepalive)
            && keepalive is >= 0 and <= 65535) p["persistent_keepalive_interval"] = keepalive;
        var node = new JsonObject
        {
            ["type"] = "wireguard", ["system"] = false, ["address"] = Strings(interfaceAddresses),
            ["private_key"] = ValidateKey(Local("PrivateKey")), ["peers"] = new JsonArray(p),
        };
        if (int.TryParse(Local("MTU"), out var mtu) && mtu is >= 576 and <= 9000) node["mtu"] = mtu;
        var dns = List(Local("DNS")).Where(value => IPAddress.TryParse(value, out _)).ToArray();
        if (dns.Length > 0) node["airfilter_dns"] = Strings(dns);
        return Create(uri.Host, node);
    }

    private static void AddTransport(JsonObject node, string type, string path, string host, string service)
    {
        if (type is "" or "tcp" or "none") return;
        var transport = new JsonObject { ["type"] = type };
        switch (type)
        {
            case "ws":
            case "httpupgrade":
                transport["path"] = path.Length == 0 ? "/" : path;
                if (host.Length > 0)
                {
                    if (type == "ws") transport["headers"] = new JsonObject { ["Host"] = host };
                    else transport["host"] = host;
                }
                break;
            case "grpc":
                transport["service_name"] = service;
                break;
            case "http":
            case "h2":
                transport["type"] = "http";
                transport["path"] = path.Length == 0 ? "/" : path;
                if (host.Length > 0) transport["host"] = Strings(List(host));
                break;
            default:
                throw new FormatException($"Unsupported transport: {type}.");
        }
        node["transport"] = transport;
    }

    private static void AddTls(JsonObject node, string mode, string sni, string fingerprint, string publicKey, string shortId)
    {
        if (mode is "" or "none") return;
        if (mode is not ("tls" or "reality")) throw new FormatException("Unsupported TLS mode.");
        var tls = new JsonObject { ["enabled"] = true, ["server_name"] = sni };
        if (mode == "reality")
        {
            if (publicKey.Length == 0) throw new FormatException("Reality requires a public key.");
            tls["reality"] = new JsonObject { ["enabled"] = true, ["public_key"] = publicKey, ["short_id"] = shortId };
            if (fingerprint.Length == 0) fingerprint = "chrome";
        }
        if (fingerprint.Length > 0) tls["utls"] = new JsonObject { ["enabled"] = true, ["fingerprint"] = fingerprint };
        node["tls"] = tls;
    }

    private static Profile Create(string? name, JsonObject server)
    {
        var type = server["type"]?.ToString();
        if (type is not ("vless" or "vmess" or "wireguard" or "socks")) throw new FormatException("Unsupported server protocol.");
        CheckLocalPaths(server);
        var address = Endpoint(server);
        var host = ValidateHost(address[type == "wireguard" ? "address" : "server"]?.ToString() ?? "");
        _ = ValidatePort(address[type == "wireguard" ? "port" : "server_port"]?.ToString() ?? "");
        if (type == "wireguard")
        {
            _ = ValidateKey(server["private_key"]?.ToString() ?? "");
            _ = ValidateKey(address["public_key"]?.ToString() ?? "");
        }
        else if (type == "socks")
        {
            if (server["username"]?.ToString() != VpnShare.Username || server["version"]?.ToString() != "5")
                throw new FormatException("Invalid AirFilter sharing profile.");
            new VpnShare(host, ValidatePort(server["server_port"]?.ToString() ?? ""), server["password"]?.ToString() ?? "").Validate();
        }
        else _ = ValidateUuid(server["uuid"]?.ToString() ?? "");
        return new Profile(Guid.NewGuid().ToString("N"), string.IsNullOrWhiteSpace(name) ? host : name.Trim(),
            type, server.ToJsonString(Formatted));
    }

    private static void CheckLocalPaths(JsonNode node)
    {
        if (node is JsonArray array) foreach (var child in array.OfType<JsonNode>()) CheckLocalPaths(child);
        if (node is not JsonObject obj) return;
        foreach (var (key, value) in obj)
        {
            if (key.EndsWith("_path", StringComparison.OrdinalIgnoreCase) ||
                key.EndsWith("_directory", StringComparison.OrdinalIgnoreCase) ||
                key is "detour" or "netns" or "netns_path")
                throw new FormatException("Server profiles cannot contain local file paths or external routing references.");
            if (value is not null) CheckLocalPaths(value);
        }
    }

    private static JsonObject Endpoint(JsonObject node) => node["type"]?.ToString() == "wireguard"
        ? node["peers"] is JsonArray { Count: 1 } peers && peers[0] is JsonObject item ? item
            : throw new FormatException("A WireGuard profile must have one peer.")
        : node;

    private static string ValidateHost(string value)
    {
        var host = value.Trim().Trim('[', ']');
        return Uri.CheckHostName(host) != UriHostNameType.Unknown ? host : throw new FormatException("Enter a valid server address.");
    }

    private static int ValidatePort(string value) => int.TryParse(value, out var port) && port > 0 && port <= 65535
        ? port : throw new FormatException("Port must be from 1 to 65535.");
    private static string ValidateUuid(string value) => Guid.TryParse(value, out var uuid)
        ? uuid.ToString() : throw new FormatException("The server UUID is invalid.");
    private static string ValidateKey(string value) => Convert.FromBase64String(value).Length == 32
        ? value : throw new FormatException("A WireGuard key must contain 32 bytes.");
    private static string[] List(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
}
