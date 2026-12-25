package dev.airfilter.maui;

import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.ConnectivityManager;
import android.net.LinkProperties;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.VpnService;
import android.os.Build;
import android.os.ParcelFileDescriptor;
import android.system.OsConstants;
import io.nekohasekai.libbox.*;
import java.io.IOException;
import java.io.File;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.net.Inet6Address;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.InterfaceAddress;
import java.net.UnknownHostException;
import java.security.KeyStore;
import java.util.ArrayList;
import java.util.Enumeration;
import java.util.Iterator;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutionException;

public class AirFilterVpnService extends VpnService implements PlatformInterface, CommandServerHandler {
    private static final String CHANNEL = "airfilter-vpn";
    private static final String STOP = "dev.airfilter.maui.STOP";
    private static boolean initialized;
    private static final ExecutorService worker = Executors.newSingleThreadExecutor();
    private static final ExecutorService platformCalls = Executors.newCachedThreadPool();
    private CommandServer server;
    private ParcelFileDescriptor tunnel;
    private ConnectivityManager connectivity;
    private ConnectivityManager.NetworkCallback callback;
    private volatile InterfaceUpdateListener listener;

    public static synchronized void initialize(Context context) throws Exception {
        if (initialized) return;
        SetupOptions options = new SetupOptions();
        File working = context instanceof AirFilterProbeService
                ? new File(context.getFilesDir(), "latency") : context.getFilesDir();
        if (!working.isDirectory() && !working.mkdirs()) throw new IOException("Cannot create the VPN working directory.");
        options.setBasePath(working.getAbsolutePath());
        options.setWorkingPath(working.getAbsolutePath());
        options.setTempPath(context.getCacheDir().getAbsolutePath());
        // Match SFA's workaround for Go callbacks made from Android's native stack.
        options.setFixAndroidStack(Build.VERSION.SDK_INT >= Build.VERSION_CODES.P);
        options.setLogMaxLines(256);
        go.Seq.setContext(context.getApplicationContext());
        Libbox.setup(options);
        Libbox.redirectStderr(new File(context.getCacheDir(),
                context instanceof AirFilterProbeService ? "latency-runtime.log" : "tunnel-runtime.log").getAbsolutePath());
        initialized = true;
    }

    public static String state(Context context) {
        File state = new File(context.getCacheDir(), "vpn-state");
        try { return new String(Files.readAllBytes(state.toPath()), StandardCharsets.UTF_8); }
        catch (IOException ignored) { return "idle"; }
    }

    private void updateState(String value) {
        writeResult(new File(getCacheDir(), "vpn-state"), value);
    }

    private static void writeResult(File destination, String value) {
        File temporary = new File(destination.getParentFile(), destination.getName() + ".tmp");
        try {
            Files.write(temporary.toPath(), value.getBytes(StandardCharsets.UTF_8));
            if (!temporary.renameTo(destination)) temporary.delete();
        } catch (IOException ignored) { }
    }

    @Override public void onCreate() {
        super.onCreate();
        connectivity = getSystemService(ConnectivityManager.class);
    }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null || STOP.equals(intent.getAction())) {
            worker.execute(() -> {
                closeTunnel();
                updateState("idle");
                stopSelfResult(startId);
            });
            return START_NOT_STICKY;
        }
        startForeground(731, notification());
        updateState("starting");
        worker.execute(() -> {
            closeTunnel();
            try {
                String config;
                String configId = intent.getStringExtra("config-id");
                if (configId != null && configId.matches("[0-9a-f]{32}")) {
                    File file = new File(getCacheDir(), "connect-" + configId + ".json");
                    try { config = new String(Files.readAllBytes(file.toPath()), StandardCharsets.UTF_8); }
                    finally { file.delete(); }
                } else {
                    config = intent.getStringExtra("config");
                }
                if (config == null || config.isEmpty()) throw new IOException("VPN configuration is missing.");
                initialize(this);
                server = new CommandServer(this, this);
                server.start();
                server.startOrReloadService(config, new OverrideOptions());
                if (tunnel == null) throw new IOException("The VPN interface could not be established.");
                updateState("connected");
            } catch (Exception | LinkageError error) {
                closeTunnel();
                updateState("error:" + (error.getMessage() == null ? "The VPN service failed." : error.getMessage()));
                stopSelfResult(startId);
            }
        });
        return START_NOT_STICKY;
    }

    protected int startProbe(Intent intent, int startId) {
        if (intent == null) { stopSelf(startId); return START_NOT_STICKY; }
        String config = intent.getStringExtra("config");
        String validation = intent.getStringExtra("validation");
        String latency = intent.getStringExtra("latency");
        if (validation == null && latency == null) { stopSelfResult(startId); return START_NOT_STICKY; }
        File result = new File(getCacheDir(), validation != null ? "validation-" + validation : "latency-" + latency);
        worker.execute(() -> {
            try {
                initialize(this);
                if (validation != null) {
                    Libbox.checkConfig(config);
                    writeResult(result, "ok");
                } else {
                    writeResult(result, Integer.toString(Libbox.simpleURLTest(config)));
                }
            } catch (Exception | LinkageError error) {
                writeResult(result, "probe_unreachable".equals(error.getMessage()) ? "probe_unreachable" : "error");
            } finally {
                stopSelfResult(startId);
            }
        });
        return START_NOT_STICKY;
    }

    protected boolean isProbe() { return false; }

    private android.app.Notification notification() {
        getSystemService(NotificationManager.class).createNotificationChannel(
                new NotificationChannel(CHANNEL, "AirFilter VPN", NotificationManager.IMPORTANCE_LOW));
        Intent launch = getPackageManager().getLaunchIntentForPackage(getPackageName());
        Intent disconnect = new Intent(this, AirFilterVpnService.class).setAction(STOP);
        int flags = PendingIntent.FLAG_IMMUTABLE | PendingIntent.FLAG_UPDATE_CURRENT;
        int icon = getResources().getIdentifier("ic_airfilter_notification", "drawable", getPackageName());
        return new android.app.Notification.Builder(this, CHANNEL)
                .setContentTitle("AirFilter VPN")
                .setSmallIcon(icon == 0 ? android.R.drawable.ic_lock_lock : icon)
                .setContentIntent(PendingIntent.getActivity(this, 1, launch, flags))
                .addAction(new android.app.Notification.Action.Builder(null, "Disconnect",
                        PendingIntent.getService(this, 2, disconnect, flags)).build())
                .setOngoing(true)
                .build();
    }

    private void closeTunnel() {
        if (server != null) {
            CommandServer old = server;
            server = null;
            try { old.closeService(); } catch (Exception ignored) { }
            old.close();
        }
        if (tunnel != null) {
            try { tunnel.close(); } catch (IOException ignored) { }
            tunnel = null;
        }
    }

    @Override public void onRevoke() { stopSelf(); }

    @Override public void onDestroy() {
        worker.execute(() -> {
            closeTunnel();
            if (!isProbe() && !state(this).startsWith("error:")) updateState("idle");
        });
        super.onDestroy();
    }

    @Override public int openTun(TunOptions options) throws Exception {
        if (isProbe()) throw new IOException("Latency checks cannot create a VPN tunnel.");
        return onPlatformThread(() -> establishTun(options));
    }

    private int establishTun(TunOptions options) throws Exception {
        if (prepare(this) != null) throw new IOException("Android VPN permission is required.");
        Builder builder = new Builder().setSession("AirFilter").setMtu(options.getMTU());
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) builder.setMetered(false);
        addAddresses(builder, options.getInet4Address());
        addAddresses(builder, options.getInet6Address());
        if (options.getAutoRoute()) {
            builder.addDnsServer(options.getDNSServerAddress().getValue());
            addRoutes(builder, options.getInet4RouteRange());
            addRoutes(builder, options.getInet6RouteRange());
        }
        StringIterator packages = options.getExcludePackage();
        while (packages.hasNext()) {
            try { builder.addDisallowedApplication(packages.next()); }
            catch (PackageManager.NameNotFoundException ignored) { }
        }
        ParcelFileDescriptor established = builder.establish();
        if (established == null) throw new IOException("Android could not establish the VPN interface.");
        if (tunnel != null) tunnel.close();
        tunnel = established;
        return established.getFd();
    }

    private static void addAddresses(Builder builder, RoutePrefixIterator iterator) {
        while (iterator.hasNext()) {
            RoutePrefix route = iterator.next();
            builder.addAddress(route.address(), route.prefix());
        }
    }

    private static void addRoutes(Builder builder, RoutePrefixIterator iterator) {
        while (iterator.hasNext()) {
            RoutePrefix route = iterator.next();
            builder.addRoute(route.address(), route.prefix());
        }
    }

    @Override public boolean usePlatformAutoDetectInterfaceControl() { return true; }
    @Override public void autoDetectInterfaceControl(int fd) throws IOException {
        if (isProbe()) return;
        if (!protect(fd)) throw new IOException("Android could not protect an outbound socket.");
    }

    private Network physicalNetwork() {
        Network active = connectivity.getActiveNetwork();
        if (active != null && isPhysical(active)) return active;
        Network fallback = null;
        for (Network candidate : connectivity.getAllNetworks()) {
            if (!isPhysical(candidate)) continue;
            NetworkCapabilities caps = connectivity.getNetworkCapabilities(candidate);
            if (caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) return candidate;
            if (fallback == null) fallback = candidate;
        }
        return fallback;
    }

    private boolean isPhysical(Network network) {
        NetworkCapabilities caps = connectivity.getNetworkCapabilities(network);
        return caps != null && caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) &&
                caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN);
    }

    private void updateInterface() {
        InterfaceUpdateListener target = listener;
        if (target == null) return;
        Network network = physicalNetwork();
        LinkProperties properties = network == null ? null : connectivity.getLinkProperties(network);
        try {
            java.net.NetworkInterface iface = properties == null || properties.getInterfaceName() == null ? null
                    : java.net.NetworkInterface.getByName(properties.getInterfaceName());
            if (iface == null) target.updateDefaultInterface("", -1, false, false);
            else target.updateDefaultInterface(iface.getName(), iface.getIndex(), connectivity.isActiveNetworkMetered(), false);
        } catch (IOException ignored) { }
    }

    @Override public void startDefaultInterfaceMonitor(InterfaceUpdateListener target) {
        listener = target;
        callback = new ConnectivityManager.NetworkCallback() {
            @Override public void onAvailable(Network network) { updateInterface(); }
            @Override public void onLost(Network network) { updateInterface(); }
            @Override public void onLinkPropertiesChanged(Network network, LinkProperties properties) { updateInterface(); }
        };
        connectivity.registerNetworkCallback(new NetworkRequest.Builder()
                .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                .addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(), callback);
        platformCalls.execute(this::updateInterface);
    }

    @Override public void closeDefaultInterfaceMonitor(InterfaceUpdateListener target) {
        listener = null;
        if (callback != null) {
            connectivity.unregisterNetworkCallback(callback);
            callback = null;
        }
    }

    @Override public NetworkInterfaceIterator getInterfaces() throws Exception {
        return onPlatformThread(this::collectInterfaces);
    }

    private NetworkInterfaceIterator collectInterfaces() throws IOException {
        List<io.nekohasekai.libbox.NetworkInterface> interfaces = new ArrayList<>();
        for (Network candidate : connectivity.getAllNetworks()) {
            LinkProperties properties = connectivity.getLinkProperties(candidate);
            if (properties == null || properties.getInterfaceName() == null) continue;
            java.net.NetworkInterface iface = java.net.NetworkInterface.getByName(properties.getInterfaceName());
            if (iface == null) continue;
            io.nekohasekai.libbox.NetworkInterface entry = new io.nekohasekai.libbox.NetworkInterface();
            entry.setName(iface.getName());
            entry.setIndex(iface.getIndex());
            entry.setMTU(iface.getMTU());
            entry.setFlags(iface.isUp() ? OsConstants.IFF_UP | OsConstants.IFF_RUNNING : 0);
            List<String> addresses = new ArrayList<>();
            for (InterfaceAddress address : iface.getInterfaceAddresses()) {
                String ip = address.getAddress().getHostAddress().split("%", 2)[0];
                addresses.add(ip + "/" + address.getNetworkPrefixLength());
            }
            entry.setAddresses(strings(addresses));
            List<String> dns = new ArrayList<>();
            for (InetAddress address : properties.getDnsServers()) dns.add(address.getHostAddress());
            entry.setDNSServer(strings(dns));
            interfaces.add(entry);
        }
        Iterator<io.nekohasekai.libbox.NetworkInterface> iterator = interfaces.iterator();
        return new NetworkInterfaceIterator() {
            @Override public boolean hasNext() { return iterator.hasNext(); }
            @Override public io.nekohasekai.libbox.NetworkInterface next() { return iterator.next(); }
        };
    }

    @Override public LocalDNSTransport localDNSTransport() {
        return new LocalDNSTransport() {
            @Override public boolean raw() { return false; }
            @Override public void exchange(ExchangeContext context, byte[] request) { context.errorCode(4); }
            @Override public void lookup(ExchangeContext context, String family, String domain) throws Exception {
                onPlatformThread(() -> { resolve(context, family, domain); return null; });
            }
            private void resolve(ExchangeContext context, String family, String domain) throws IOException {
                Network network = physicalNetwork();
                if (network == null) throw new IOException("There is no underlying network.");
                try {
                    List<String> addresses = new ArrayList<>();
                    for (InetAddress addr : network.getAllByName(domain)) {
                        boolean v6 = addr instanceof Inet6Address;
                        if ((family.endsWith("4") && v6) || (family.endsWith("6") && !v6)) continue;
                        addresses.add(addr.getHostAddress());
                    }
                    context.success(String.join("\n", addresses));
                } catch (UnknownHostException error) { context.errorCode(3); }
            }
        };
    }

    private static <T> T onPlatformThread(Callable<T> work) throws Exception {
        try { return platformCalls.submit(work).get(); }
        catch (InterruptedException error) { Thread.currentThread().interrupt(); throw error; }
        catch (ExecutionException error) {
            if (error.getCause() instanceof Exception) throw (Exception)error.getCause();
            throw error;
        }
    }

    @Override public StringIterator systemCertificates() {
        List<String> certificates = new ArrayList<>();
        try {
            KeyStore store = KeyStore.getInstance("AndroidCAStore");
            store.load(null);
            Enumeration<String> aliases = store.aliases();
            while (aliases.hasMoreElements()) {
                byte[] cert = store.getCertificate(aliases.nextElement()).getEncoded();
                certificates.add("-----BEGIN CERTIFICATE-----\n"
                        + android.util.Base64.encodeToString(cert, android.util.Base64.DEFAULT)
                        + "-----END CERTIFICATE-----");
            }
        } catch (Exception ignored) { }
        return strings(certificates);
    }

    private static StringIterator strings(List<String> values) {
        Iterator<String> iterator = values.iterator();
        return new StringIterator() {
            @Override public int len() { return values.size(); }
            @Override public boolean hasNext() { return iterator.hasNext(); }
            @Override public String next() { return iterator.next(); }
        };
    }

    @Override public boolean underNetworkExtension() { return false; }
    @Override public boolean includeAllNetworks() { return false; }
    @Override public boolean useProcFS() { return Build.VERSION.SDK_INT < Build.VERSION_CODES.Q; }
    @Override public void clearDNSCache() { }
    @Override public WIFIState readWIFIState() { return null; }
    @Override public void sendNotification(io.nekohasekai.libbox.Notification notification) { }
    @Override public ConnectionOwner findConnectionOwner(int protocol, String host, int port, String remote, int remotePort) throws Exception {
        // Libbox requires a non-null owner even when Android cannot attribute the socket.
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q || isProbe()) return unknownOwner();
        return onPlatformThread(() -> {
            int uid;
            try {
                uid = connectivity.getConnectionOwnerUid(protocol,
                        new InetSocketAddress(InetAddress.getByName(host), port),
                        new InetSocketAddress(InetAddress.getByName(remote), remotePort));
            } catch (SecurityException | IllegalArgumentException | UnknownHostException error) {
                return unknownOwner();
            }
            if (uid < 0) return unknownOwner();
            String[] packages = getPackageManager().getPackagesForUid(uid);
            ConnectionOwner owner = new ConnectionOwner();
            owner.setUserId(uid);
            owner.setUserName(packages != null && packages.length != 0 ? packages[0] : "");
            if (packages != null) owner.setAndroidPackageNames(strings(java.util.Arrays.asList(packages)));
            return owner;
        });
    }

    private static ConnectionOwner unknownOwner() {
        ConnectionOwner owner = new ConnectionOwner();
        owner.setUserId(-1);
        return owner;
    }

    @Override public SystemProxyStatus getSystemProxyStatus() { return new SystemProxyStatus(); }
    @Override public void serviceReload() { }
    @Override public void serviceStop() { stopSelf(); }
    @Override public void setSystemProxyEnabled(boolean enabled) { }
    @Override public void writeDebugMessage(String message) { }
}
