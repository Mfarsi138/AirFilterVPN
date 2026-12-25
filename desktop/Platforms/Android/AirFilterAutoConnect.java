package dev.airfilter.maui;

import android.accessibilityservice.AccessibilityService;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.VpnService;
import android.os.SystemClock;
import android.view.accessibility.AccessibilityEvent;
import java.io.File;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.UUID;

public final class AirFilterAutoConnect extends AccessibilityService {
    private String previousPackage = "";
    private long lastAttempt;

    @Override public void onAccessibilityEvent(AccessibilityEvent event) {
        if (event.getEventType() != AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED || event.getPackageName() == null) return;
        final String app = event.getPackageName().toString();
        if (app.equals(previousPackage)) return;
        previousPackage = app;
        final SharedPreferences preferences = getSharedPreferences("auto-connect", MODE_PRIVATE);
        String state = AirFilterVpnService.state(this);
        if (!preferences.getBoolean("enabled", false) || "connected".equals(state) || "starting".equals(state)) return;
        String config = preferences.getString("config", "");
        String apps = preferences.getString("packages", "");
        if (config.isEmpty() || !("\n" + apps + "\n").contains("\n" + app + "\n")
                || VpnService.prepare(this) != null || SystemClock.elapsedRealtime() - lastAttempt < 3000) return;
        lastAttempt = SystemClock.elapsedRealtime();
        String id = UUID.randomUUID().toString().replace("-", "");
        File file = new File(getCacheDir(), "connect-" + id + ".json");
        try {
            Files.write(file.toPath(), config.getBytes(StandardCharsets.UTF_8));
            startForegroundService(new Intent(this, AirFilterVpnService.class).putExtra("config-id", id));
        } catch (IOException | IllegalStateException | SecurityException ignored) {
            file.delete();
            // Some devices allow the VPN to start only while AirFilter is in the foreground.
        }
    }

    @Override public void onInterrupt() { }
}
