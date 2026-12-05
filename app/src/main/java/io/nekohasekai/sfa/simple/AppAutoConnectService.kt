package io.nekohasekai.sfa.simple

import android.accessibilityservice.AccessibilityService
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import android.net.VpnService
import android.os.SystemClock
import android.util.Log
import android.view.accessibility.AccessibilityEvent
import androidx.compose.runtime.mutableStateOf
import androidx.core.content.ContextCompat
import io.nekohasekai.sfa.bg.VPNService
import io.nekohasekai.sfa.database.ProfileManager
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

internal const val UI_PREFERENCES = "airfilter_ui"
internal const val AUTO_CONNECT_APPS = "auto_connect_apps"
internal const val AUTO_CONNECT_PROFILE = "auto_connect_profile"
internal var latencyProbeInProgress = false
internal val autoConnectServiceConnected = mutableStateOf(false)

class AppAutoConnectService : AccessibilityService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val preferences by lazy { getSharedPreferences(UI_PREFERENCES, Context.MODE_PRIVATE) }
    private val changed = SharedPreferences.OnSharedPreferenceChangeListener { _, key ->
        if (key == AUTO_CONNECT_APPS || key == AUTO_CONNECT_PROFILE) updateEventFilter()
    }
    private var nextAttemptAt = 0L

    override fun onServiceConnected() {
        preferences.registerOnSharedPreferenceChangeListener(changed)
        updateEventFilter()
        autoConnectServiceConnected.value = true
    }

    private fun updateEventFilter() {
        val info = serviceInfo ?: return
        val packages = preferences.getStringSet(AUTO_CONNECT_APPS, emptySet()).orEmpty()
        info.packageNames = if (packages.isEmpty() || preferences.getLong(AUTO_CONNECT_PROFILE, -1) < 0) {
            arrayOf(packageName)
        } else {
            packages.toTypedArray()
        }
        serviceInfo = info
    }

    override fun onAccessibilityEvent(event: AccessibilityEvent?) {
        if (event?.eventType != AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED) return
        val opened = event.packageName?.toString() ?: return
        if (opened !in preferences.getStringSet(AUTO_CONNECT_APPS, emptySet()).orEmpty()) return
        val defaultId = preferences.getLong(AUTO_CONNECT_PROFILE, -1)
        val now = SystemClock.elapsedRealtime()
        if (defaultId < 0 || now < nextAttemptAt || latencyProbeInProgress) return
        nextAttemptAt = now + 5_000
        scope.launch {
            try {
                if (withContext(Dispatchers.IO) { ProfileManager.get(defaultId) } == null) return@launch
                val network = getSystemService(ConnectivityManager::class.java)
                val vpnActive = network?.getNetworkCapabilities(network.activeNetwork)
                    ?.hasTransport(NetworkCapabilities.TRANSPORT_VPN) == true
                if (latencyProbeInProgress || vpnActive ||
                    VpnService.prepare(this@AppAutoConnectService) != null
                ) return@launch
                try {
                    val startVpn = Intent(this@AppAutoConnectService, VPNService::class.java)
                        .putExtra(VPNService.EXTRA_AUTO_CONNECT_PROFILE, defaultId)
                    ContextCompat.startForegroundService(this@AppAutoConnectService, startVpn)
                } catch (_: IllegalStateException) {
                    Log.w("AirFilter", "Android blocked auto-connect from the background")
                } catch (_: SecurityException) {
                    Log.w("AirFilter", "Android denied auto-connect")
                }
            } catch (_: IllegalStateException) {
                Log.w("AirFilter", "Auto-connect could not read its profile")
            } catch (_: SecurityException) {
                Log.w("AirFilter", "Auto-connect could not check VPN permission")
            }
        }
    }

    override fun onInterrupt() = Unit

    override fun onDestroy() {
        autoConnectServiceConnected.value = false
        preferences.unregisterOnSharedPreferenceChangeListener(changed)
        scope.cancel()
        super.onDestroy()
    }
}
