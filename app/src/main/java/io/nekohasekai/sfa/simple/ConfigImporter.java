package io.nekohasekai.sfa.simple;

import org.json.JSONArray;
import org.json.JSONObject;
import java.net.URI;
import java.net.URLDecoder;
import java.nio.charset.StandardCharsets;
import java.util.Base64;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.UUID;

/** Converts share links locally; never contacts a subscription service. */
public final class ConfigImporter {
    private ConfigImporter() {}
    public static final int MAX_BYTES = 1024 * 1024;

    public static String suggestedName(String text) {
        try {
            if (text.startsWith("vless://")) {
                String fragment = new URI(text.trim()).getRawFragment();
                return fragment == null ? "" : decode(fragment);
            }
            if (text.startsWith("vmess://")) {
                return new JSONObject(new String(base64(text.trim().substring(8).split("#", 2)[0]), StandardCharsets.UTF_8)).optString("ps", "");
            }
        } catch (Exception ignored) { }
        return "";
    }

    public static String parse(String input) throws Exception {
        if (input.length() > MAX_BYTES) throw new IllegalArgumentException("کانفیگ بیش از حد بزرگ است");
        String text = input.trim();
        if (text.startsWith("{")) {
            JSONObject config = new JSONObject(text);
            JSONArray inbounds = config.optJSONArray("inbounds");
            boolean tun = false;
            if (inbounds != null) for (int i = 0; i < inbounds.length(); i++) {
                JSONObject inbound = inbounds.getJSONObject(i);
                if ("tun".equals(inbound.optString("type"))) {
                    tun = true;
                    // The single-page app owns per-app routing, including the all-apps mode.
                    inbound.remove("include_package");
                    inbound.remove("exclude_package");
                    inbound.remove("include_uid");
                    inbound.remove("exclude_uid");
                    inbound.remove("include_android_user");
                }
            }
            if (!tun) throw new IllegalArgumentException("JSON باید کانفیگ sing-box و دارای ورودی tun باشد؛ JSON خام V2Ray پذیرفته نیست");
            return config.toString(2);
        }
        if (text.startsWith("[Interface]")) return wireguard(text).toString(2);
        if (text.startsWith("vless://")) return vless(text).toString(2);
        if (text.startsWith("vmess://")) return vmess(text).toString(2);
        throw new IllegalArgumentException("لینک vless:// یا vmess://، فایل WireGuard یا JSON کامل sing-box وارد کنید");
    }

    private static JSONObject base() throws Exception {
        return new JSONObject("{\"log\":{\"level\":\"warn\"},\"dns\":{\"servers\":[{\"type\":\"udp\",\"tag\":\"bootstrap\",\"server\":\"1.1.1.1\"},{\"type\":\"https\",\"tag\":\"remote\",\"server\":\"1.1.1.1\",\"detour\":\"proxy\"}],\"final\":\"remote\"},\"inbounds\":[{\"type\":\"tun\",\"tag\":\"tun-in\",\"address\":[\"172.19.0.1/30\",\"fdfe:dcba:9876::1/126\"],\"auto_route\":true,\"strict_route\":true,\"stack\":\"mixed\"}],\"outbounds\":[{\"type\":\"direct\",\"tag\":\"direct\"}],\"route\":{\"rules\":[{\"port\":53,\"action\":\"hijack-dns\"}],\"final\":\"proxy\",\"auto_detect_interface\":true,\"default_domain_resolver\":\"bootstrap\"}}");
    }

    private static JSONObject vless(String link) throws Exception {
        URI uri = new URI(link);
        Map<String, String> q = query(uri.getRawQuery());
        rejectUnknown(q, "encryption,security,sni,fp,pbk,sid,spx,flow,type,headerType,host,path,serviceName,alpn,mode");
        require("none".equals(q.getOrDefault("encryption", "none")), "رمزنگاری این لینک VLESS پشتیبانی نمی‌شود");
        require("none".equals(q.getOrDefault("headerType", "none")), "هدر TCP این لینک پشتیبانی نمی‌شود");
        String id = decode(uri.getRawUserInfo() == null ? "" : uri.getRawUserInfo());
        UUID.fromString(id);
        JSONObject outbound = new JSONObject().put("type", "vless").put("tag", "proxy")
            .put("server", host(uri)).put("server_port", port(uri.getPort())).put("uuid", id);
        if (!q.getOrDefault("flow", "").isEmpty()) outbound.put("flow", q.get("flow"));
        tls(outbound, q.getOrDefault("security", "none"), q.getOrDefault("sni", host(uri)),
            q.getOrDefault("fp", "chrome"), q.getOrDefault("pbk", ""), q.getOrDefault("sid", ""), q.getOrDefault("alpn", ""));
        transport(outbound, q.getOrDefault("type", "tcp"), q.getOrDefault("host", ""),
            q.getOrDefault("path", "/"), q.getOrDefault("serviceName", ""));
        if (q.containsKey("mode")) require("gun".equals(q.get("mode")), "فقط gRPC با حالت gun پشتیبانی می‌شود");
        JSONObject config = base();
        config.getJSONArray("outbounds").put(outbound);
        return config;
    }

    private static JSONObject vmess(String link) throws Exception {
        String payload = link.substring(8).split("#", 2)[0];
        JSONObject v = new JSONObject(new String(base64(payload), StandardCharsets.UTF_8));
        UUID.fromString(v.getString("id"));
        require(v.optInt("aid", 0) == 0, "VMess قدیمی با alterId غیرصفر پشتیبانی نمی‌شود");
        require("none".equals(v.optString("type", "none")) || v.optString("type").isEmpty(), "هدر VMess پشتیبانی نمی‌شود");
        JSONObject outbound = new JSONObject().put("type", "vmess").put("tag", "proxy")
            .put("server", v.getString("add")).put("server_port", port(v.getInt("port")))
            .put("uuid", v.getString("id")).put("security", v.optString("scy", "auto"));
        String serverName = v.optString("sni", "");
        if (serverName.isEmpty()) serverName = v.optString("host", v.getString("add"));
        tls(outbound, v.optString("tls", "").isEmpty() ? "none" : v.getString("tls"),
            serverName, v.optString("fp", "chrome"), "", "", v.optString("alpn", ""));
        transport(outbound, v.optString("net", "tcp"), v.optString("host", ""), v.optString("path", "/"), v.optString("path", ""));
        JSONObject config = base();
        config.getJSONArray("outbounds").put(outbound);
        return config;
    }

    private static void tls(JSONObject outbound, String security, String sni, String fp, String publicKey, String shortId, String alpn) throws Exception {
        if ("none".equals(security)) return;
        require("tls".equals(security) || "reality".equals(security), "نوع TLS پشتیبانی نمی‌شود");
        JSONObject tls = new JSONObject().put("enabled", true).put("server_name", sni);
        tls.put("utls", new JSONObject().put("enabled", true).put("fingerprint", fp.isEmpty() ? "chrome" : fp));
        if (!alpn.isEmpty()) tls.put("alpn", csv(alpn));
        if ("reality".equals(security)) {
            require(!publicKey.isEmpty(), "کلید عمومی Reality وجود ندارد");
            tls.put("reality", new JSONObject().put("enabled", true).put("public_key", publicKey).put("short_id", shortId));
        }
        outbound.put("tls", tls);
    }

    private static void transport(JSONObject outbound, String type, String host, String path, String service) throws Exception {
        if ("tcp".equals(type) || type.isEmpty()) return;
        JSONObject t = new JSONObject().put("type", "h2".equals(type) ? "http" : type);
        switch (type) {
            case "ws":
                require(!path.contains("?ed="), "WebSocket early-data را با JSON sing-box وارد کنید");
                t.put("path", path);
                if (!host.isEmpty()) t.put("headers", new JSONObject().put("Host", host));
                break;
            case "grpc": t.put("service_name", service); break;
            case "h2": case "http":
                t.put("path", path);
                if (!host.isEmpty()) t.put("host", csv(host));
                break;
            case "httpupgrade": t.put("path", path).put("host", host); break;
            default: throw new IllegalArgumentException("ترنسپورت " + type + " پشتیبانی نمی‌شود؛ کانفیگ سازگار sing-box لازم است");
        }
        outbound.put("transport", t);
    }

    private static JSONObject wireguard(String text) throws Exception {
        Map<String, String> iface = new LinkedHashMap<>(), peer = new LinkedHashMap<>();
        Map<String, String> section = null;
        for (String raw : text.split("\\r?\\n")) {
            String line = raw.split("#", 2)[0].trim();
            if (line.isEmpty()) continue;
            if (line.equalsIgnoreCase("[Interface]")) { require(section == null, "بخش Interface تکراری است"); section = iface; continue; }
            if (line.equalsIgnoreCase("[Peer]")) { require(section == iface && peer.isEmpty(), "فقط یک Peer پشتیبانی می‌شود"); section = peer; continue; }
            int eq = line.indexOf('=');
            require(section != null && eq > 0, "ساختار فایل WireGuard نامعتبر است");
            String key = line.substring(0, eq).trim().toLowerCase();
            require(!section.containsKey(key), "فیلد WireGuard تکراری است: " + key);
            section.put(key, line.substring(eq + 1).trim());
        }
        rejectUnknown(iface, "privatekey,address,dns,mtu,listenport");
        rejectUnknown(peer, "publickey,presharedkey,endpoint,allowedips,persistentkeepalive");
        key(iface.get("privatekey")); key(peer.get("publickey"));
        JSONArray addresses = csv(needed(iface, "address"));
        JSONArray allowed = csv(needed(peer, "allowedips"));
        boolean fullTunnel = false;
        for (int i = 0; i < allowed.length(); i++) if ("0.0.0.0/0".equals(allowed.getString(i))) fullTunnel = true;
        require(fullTunnel, "این نسخه به WireGuard تمام‌تونل با AllowedIPs=0.0.0.0/0 نیاز دارد");
        URI endpoint = new URI("wg://" + needed(peer, "endpoint"));
        JSONObject p = new JSONObject().put("address", host(endpoint)).put("port", port(endpoint.getPort()))
            .put("public_key", peer.get("publickey")).put("allowed_ips", allowed);
        if (peer.containsKey("presharedkey")) { key(peer.get("presharedkey")); p.put("pre_shared_key", peer.get("presharedkey")); }
        if (peer.containsKey("persistentkeepalive")) p.put("persistent_keepalive_interval", Integer.parseInt(peer.get("persistentkeepalive")));
        JSONObject wg = new JSONObject().put("type", "wireguard").put("tag", "proxy")
            .put("address", addresses).put("private_key", iface.get("privatekey"))
            .put("mtu", Integer.parseInt(iface.getOrDefault("mtu", "1420"))).put("peers", new JSONArray().put(p));
        if (iface.containsKey("listenport")) wg.put("listen_port", port(Integer.parseInt(iface.get("listenport"))));
        JSONObject config = base();
        config.put("endpoints", new JSONArray().put(wg));
        if (iface.containsKey("dns")) {
            String dns = csv(iface.get("dns")).getString(0);
            require(dns.matches("[0-9.]+|[0-9a-fA-F:]+"), "DNS فایل WireGuard باید آدرس IP باشد");
            config.getJSONObject("dns").getJSONArray("servers").put(1,
                new JSONObject().put("type", "udp").put("tag", "remote").put("server", dns).put("detour", "proxy"));
        }
        return config;
    }

    private static void key(String key) { require(key != null && base64(key).length == 32, "کلید WireGuard نامعتبر است"); }
    private static String needed(Map<String, String> map, String key) { String value = map.get(key); require(value != null && !value.isEmpty(), "فیلد لازم وجود ندارد: " + key); return value; }
    private static int port(int value) { require(value > 0 && value <= 65535, "پورت نامعتبر است"); return value; }
    private static String host(URI uri) { String host = uri.getHost(); require(host != null && !host.isEmpty(), "آدرس سرور نامعتبر است"); return host.startsWith("[") ? host.substring(1, host.length() - 1) : host; }
    private static byte[] base64(String value) { return Base64.getDecoder().decode(value.replace('-', '+').replace('_', '/')); }
    private static String decode(String value) throws Exception { return URLDecoder.decode(value.replace("+", "%2B"), "UTF-8"); }
    private static JSONArray csv(String value) { JSONArray array = new JSONArray(); for (String part : value.split(",")) if (!part.trim().isEmpty()) array.put(part.trim()); return array; }
    private static Map<String, String> query(String query) throws Exception {
        Map<String, String> result = new LinkedHashMap<>();
        if (query != null) for (String part : query.split("&")) {
            String[] pair = part.split("=", 2); String key = decode(pair[0]);
            require(!result.containsKey(key), "پارامتر تکراری است: " + key);
            result.put(key, pair.length == 2 ? decode(pair[1]) : "");
        }
        return result;
    }
    private static void rejectUnknown(Map<String, String> map, String supported) {
        for (String key : map.keySet()) require(("," + supported + ",").contains("," + key + ","), "گزینه پشتیبانی نمی‌شود: " + key);
    }
    private static void require(boolean ok, String message) { if (!ok) throw new IllegalArgumentException(message); }
}
