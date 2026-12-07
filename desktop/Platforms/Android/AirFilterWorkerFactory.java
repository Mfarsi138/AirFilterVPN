package dev.airfilter.maui;

import android.app.Application;
import androidx.core.app.CoreComponentFactory;

public final class AirFilterWorkerFactory extends CoreComponentFactory {
    @Override public Application instantiateApplication(ClassLoader loader, String name)
            throws InstantiationException, IllegalAccessException, ClassNotFoundException {
        String process = Application.getProcessName();
        if (process != null && (process.endsWith(":tunnel") || process.endsWith(":latency"))) return new Application();
        return super.instantiateApplication(loader, name);
    }
}
