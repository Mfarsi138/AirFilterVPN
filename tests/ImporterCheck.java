import io.nekohasekai.sfa.simple.ConfigImporter;
import org.json.JSONObject;
import java.nio.charset.StandardCharsets;
import java.util.Base64;

public class ImporterCheck {
    static int checks;
    static void check(boolean condition) { checks++; if (!condition) throw new AssertionError("check " + checks); }
    static void invalid(String input) throws Exception {
        try { ConfigImporter.parse(input); throw new AssertionError("accepted invalid config"); }
        catch (IllegalArgumentException | org.json.JSONException | java.net.URISyntaxException expected) { checks++; }
    }
    public static void main(String[] args) throws Exception {
        String uuid = "11111111-1111-4111-8111-111111111111";
        String link = "vless://" + uuid + "@example.com:443?security=tls&type=ws&host=cdn.example.com&path=%2Fvpn#test";
        JSONObject config = new JSONObject(ConfigImporter.parse(link));
        JSONObject out = config.getJSONArray("outbounds").getJSONObject(1);
        check(out.getJSONObject("transport").getString("path").equals("/vpn"));
        check(out.getJSONObject("tls").getBoolean("enabled"));
        check(!out.getJSONObject("tls").optBoolean("insecure"));
        check(config.getJSONObject("dns").getJSONArray("servers").getJSONObject(1).getString("detour").equals("proxy"));
        check(config.getJSONObject("route").getString("final").equals("proxy"));
        check(config.getJSONObject("route").getJSONArray("rules").getJSONObject(0).getInt("port") == 53);
        check(config.getJSONObject("route").getJSONArray("rules").getJSONObject(0).getString("action").equals("hijack-dns"));
        check(config.getJSONArray("inbounds").getJSONObject(0).getBoolean("strict_route"));
        config.getJSONArray("inbounds").getJSONObject(0).put("exclude_package", new org.json.JSONArray().put("com.test"));
        check(!new JSONObject(ConfigImporter.parse(config.toString())).getJSONArray("inbounds").getJSONObject(0).has("exclude_package"));
        JSONObject ipv6 = new JSONObject(ConfigImporter.parse("vless://" + uuid + "@[2001:db8::1]:443"));
        check(ipv6.getJSONArray("outbounds").getJSONObject(1).getString("server").equals("2001:db8::1"));
        JSONObject vmess = new JSONObject().put("v", "2").put("add", "example.com").put("port", "443").put("id", uuid).put("aid", "0").put("net", "grpc").put("type", "none").put("path", "tunnel").put("tls", "tls");
        String vmessLink = "vmess://" + Base64.getUrlEncoder().withoutPadding().encodeToString(vmess.toString().getBytes(StandardCharsets.UTF_8));
        out = new JSONObject(ConfigImporter.parse(vmessLink)).getJSONArray("outbounds").getJSONObject(1);
        check(out.getString("type").equals("vmess"));
        check(out.getJSONObject("transport").getString("service_name").equals("tunnel"));
        String key = Base64.getEncoder().encodeToString(new byte[32]);
        String wg = "[Interface]\nPrivateKey = " + key + "\nAddress=10.0.0.2/32\nDNS=10.0.0.1\n[Peer]\nPublicKey=" + key + "\nEndpoint=[2001:db8::1]:51820\nAllowedIPs=0.0.0.0/0, ::/0\nPersistentKeepalive=25";
        JSONObject w = new JSONObject(ConfigImporter.parse(wg));
        check(w.getJSONArray("endpoints").getJSONObject(0).getString("type").equals("wireguard"));
        check(w.getJSONArray("endpoints").getJSONObject(0).getJSONArray("peers").getJSONObject(0).getInt("persistent_keepalive_interval") == 25);
        check(w.getJSONObject("dns").getJSONArray("servers").getJSONObject(1).getString("server").equals("10.0.0.1"));
        invalid(wg + "\n[Peer]\nPublicKey=" + key);
        invalid(wg.replace("0.0.0.0/0", "192.168.0.0/16"));
        invalid(wg.replace("Address=", "PostUp=bad\nAddress="));
        invalid(link.replace("#test", "&security=none"));
        invalid(link.replace("type=ws", "type=xhttp"));
        invalid(link.replace("security=tls", "security=reality"));
        invalid(link.replace("443", "99999"));
        invalid(link.replace(uuid, "bad-uuid"));
        invalid(link.replace("security=tls", "allowInsecure=1"));
        invalid("{\"outbounds\":[]}");
        invalid("https://example.com/subscription");
        invalid("x".repeat(ConfigImporter.MAX_BYTES + 1));
        invalid(wg.replace("0.0.0.0/0", "10.0.0.0/0"));
        System.out.println("PASS: " + checks + " importer checks");
    }
}
