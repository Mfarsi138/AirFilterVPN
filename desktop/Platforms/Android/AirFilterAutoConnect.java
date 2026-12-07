package dev.airfilter.maui;

import android.accessibilityservice.AccessibilityService;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.VpnService;
import android.os.SystemClock;
import android.view.accessibility.AccessibilityEvent;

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
        try {
            startForegroundService(new Intent(this, AirFilterVpnService.class).putExtra("config", config));
        } catch (IllegalStateException | SecurityException ignored) {
            // Some devices allow the VPN to start only while AirFilter is in the foreground.
        }
    }

    @Override public void onInterrupt() { }
}
