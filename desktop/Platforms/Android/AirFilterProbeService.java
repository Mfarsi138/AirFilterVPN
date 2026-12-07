package dev.airfilter.maui;

import android.content.Intent;

public final class AirFilterProbeService extends AirFilterVpnService {
    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        return startProbe(intent, startId);
    }

    @Override protected boolean isProbe() { return true; }
}
