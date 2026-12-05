package io.nekohasekai.sfa.simple

import android.Manifest
import android.content.Intent
import android.content.ClipboardManager
import androidx.compose.runtime.saveable.rememberSaveable
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.net.VpnService
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.view.WindowManager
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.background
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.lifecycleScope
import io.nekohasekai.libbox.Libbox
import io.nekohasekai.sfa.R
import io.nekohasekai.sfa.bg.BoxService
import io.nekohasekai.sfa.bg.ServiceConnection
import io.nekohasekai.sfa.constant.Alert
import io.nekohasekai.sfa.constant.ServiceMode
import io.nekohasekai.sfa.constant.Status
import io.nekohasekai.sfa.database.Profile
import io.nekohasekai.sfa.database.ProfileManager
import io.nekohasekai.sfa.database.Settings
import io.nekohasekai.sfa.database.TypedProfile
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.util.UUID

class SimpleActivity : AppCompatActivity(), ServiceConnection.Callback {
    private var persian by mutableStateOf(false)

    override fun attachBaseContext(base: android.content.Context) {
        val language = base.getSharedPreferences("airfilter_ui", MODE_PRIVATE).getString("language", "en") ?: "en"
        val config = android.content.res.Configuration(base.resources.configuration)
        config.setLocale(java.util.Locale.forLanguageTag(language))
        super.attachBaseContext(base.createConfigurationContext(config))
    }

    private val connection = ServiceConnection(this, this)
    private var status by mutableStateOf(Status.Stopped)
    private var profiles by mutableStateOf<List<Profile>>(emptyList())
    private var selected by mutableLongStateOf(-1L)
    private var apps by mutableStateOf<List<AppEntry>>(emptyList())
    private var excluded by mutableStateOf<Set<String>>(emptySet())
    private var busy by mutableStateOf(false)
    private var testing by mutableStateOf(false)
    private var testProgress by mutableStateOf("")
    private var results by mutableStateOf<Map<Long, Int>>(emptyMap())
    private var error by mutableStateOf<String?>(null)
    private var incomingConfig by mutableStateOf<Uri?>(null)
    private var configEdit by mutableStateOf<ConfigEdit?>(null)
    private val editable get() = status == Status.Stopped && !busy && !testing

    private val vpnPermission = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        if (it.resultCode == RESULT_OK) startTunnel() else error = getString(R.string.af_text_00)
    }
    private var localNetworkRequested = false
    private val localNetwork = registerForActivityResult(ActivityResultContracts.RequestPermission()) { prepareTunnel() }
    private val notifications = registerForActivityResult(ActivityResultContracts.RequestPermission()) { prepareTunnel() }
    private val filePicker = registerForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        uri?.let(::importFile)
    }

    private fun importFile(uri: Uri) {
        if (editable) lifecycleScope.launch {
            try {
                val text = withContext(Dispatchers.IO) {
                    contentResolver.openInputStream(uri)?.use { stream ->
                        val buffer = ByteArray(ConfigImporter.MAX_BYTES + 1)
                        var size = 0
                        while (size < buffer.size) {
                            val count = stream.read(buffer, size, buffer.size - size)
                            if (count < 0) break
                            size += count
                        }
                        require(size <= ConfigImporter.MAX_BYTES) { getString(R.string.af_text_01) }
                        String(buffer, 0, size, Charsets.UTF_8)
                    } ?: throw IllegalArgumentException(getString(R.string.af_text_02))
                }
                importConfig(text)
            } catch (_: Exception) { error = getString(R.string.af_text_03) }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        acceptConfigIntent(intent)
    }

    private fun acceptConfigIntent(intent: Intent?) {
        if (intent?.action == Intent.ACTION_VIEW) {
            incomingConfig = intent.data?.takeIf { it.scheme == "content" }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        persian = resources.configuration.locales[0].language == "fa"
        if (savedInstanceState == null) acceptConfigIntent(intent)
        enableEdgeToEdge()
        window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        lifecycleScope.launch {
            Settings.serviceMode = ServiceMode.VPN
            Settings.autoRedirect = false
            Settings.perAppProxyEnabled = true
            Settings.perAppProxyManagedMode = false
            Settings.perAppProxyMode = Settings.PER_APP_PROXY_EXCLUDE
            Settings.checkUpdateEnabled = false
            Settings.autoUpdateEnabled = false
            Settings.allowBypass = false
            excluded = Settings.perAppProxyList
            refreshProfiles()
            connection.connect()
            setContent { Page() }
            apps = withContext(Dispatchers.IO) {
                @Suppress("DEPRECATION")
                packageManager.getInstalledApplications(0).filter {
                    it.packageName != packageName && packageManager.checkPermission(Manifest.permission.INTERNET, it.packageName) == PackageManager.PERMISSION_GRANTED
                }.map { AppEntry(it.packageName, it.loadLabel(packageManager).toString(), it.flags and ApplicationInfo.FLAG_SYSTEM != 0) }
                    .sortedWith(compareBy<AppEntry> { it.system }.thenBy { it.name.lowercase() })
            }
        }
    }

    private suspend fun refreshProfiles() {
        profiles = withContext(Dispatchers.IO) { ProfileManager.list() }
        selected = Settings.selectedProfile
    }

    private fun prepareTunnel() {
        if (!editable || profiles.none { it.id == selected }) return
        if (Build.VERSION.SDK_INT >= 37 && !localNetworkRequested && ContextCompat.checkSelfPermission(this, Manifest.permission.ACCESS_LOCAL_NETWORK) != PackageManager.PERMISSION_GRANTED) {
            localNetworkRequested = true
            localNetwork.launch(Manifest.permission.ACCESS_LOCAL_NETWORK)
            return
        }
        try {
            val intent = VpnService.prepare(this)
            if (intent == null) startTunnel() else vpnPermission.launch(intent)
        } catch (_: Exception) { error = getString(R.string.af_text_04) }
    }

    private fun startTunnel() {
        if (!editable) return
        status = Status.Starting
        try {
            Settings.startedByUser = true
            ContextCompat.startForegroundService(this, Intent(this, Settings.serviceClass()))
        } catch (_: Exception) {
            status = Status.Stopped
            error = getString(R.string.af_text_05)
        }
    }

    private fun toggleTunnel() {
        if (status == Status.Started) {
            status = Status.Stopping
            BoxService.stop()
        } else if (editable && profiles.any { it.id == selected }) {
            if (Build.VERSION.SDK_INT >= 33 && ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                notifications.launch(Manifest.permission.POST_NOTIFICATIONS)
            } else prepareTunnel()
        }
    }

    private suspend fun importConfig(text: String, name: String = "") {
        if (!editable) return
        busy = true
        try {
            require(text.length <= ConfigImporter.MAX_BYTES) { getString(R.string.af_text_06) }
            val entries = if (text.trimStart().startsWith("vless://") || text.trimStart().startsWith("vmess://"))
                text.lineSequence().map { it.trim() }.filter { it.isNotEmpty() }.toList() else listOf(text.trim())
            val configs = withContext(Dispatchers.Default) { entries.map { ConfigImporter.parse(it) } }
            try { withContext(Dispatchers.IO) { configs.forEach { Libbox.checkConfig(it) } } }
            catch (_: Exception) { error = getString(R.string.af_text_07); return }
            withContext(Dispatchers.IO) {
                val directory = File(filesDir, "configs").apply { mkdirs() }
                configs.forEachIndexed { index, config ->
                    val file = File(directory, "${UUID.randomUUID()}.json")
                    try {
                        file.writeText(config)
                        val label = if (name.isNotBlank()) name.trim() + (if (configs.size > 1) " ${index + 1}" else "")
                            else ConfigImporter.suggestedName(entries[index]).ifBlank { getString(R.string.af_text_08, profiles.size + index + 1) }
                        val profile = Profile(name = label.take(80), typed = TypedProfile().apply { path = file.path })
                        profile.userOrder = ProfileManager.nextOrder()
                        ProfileManager.create(profile, andSelect = true)
                    } catch (e: Exception) { file.delete(); throw e }
                }
            }
            refreshProfiles()
        } catch (e: IllegalArgumentException) {
            error = if (persian) e.message?.take(200) ?: getString(R.string.af_invalid) else getString(R.string.af_invalid)
        } catch (_: Exception) { error = getString(R.string.af_text_10); refreshProfiles() }
        finally { busy = false }
    }

    private fun testAll(autoSelect: Boolean) {
        if (!editable || profiles.isEmpty()) return
        testing = true
        latencyProbeInProgress = true
        results = emptyMap()
        lifecycleScope.launch {
            try {
                // Sequential cores keep WireGuard listeners and memory use isolated.
                profiles.forEachIndexed { index, profile ->
                    testProgress = getString(R.string.af_text_11, index + 1, profiles.size, profile.name)
                    val delay = withContext(Dispatchers.IO) {
                        try { Libbox.simpleURLTest(File(profile.typed.path).readText()).toInt() }
                        catch (e: kotlinx.coroutines.CancellationException) { throw e }
                        catch (e: Exception) {
                            when (e.message) {
                                "probe_unreachable" -> -1
                                "probe_no_tunnel" -> -3
                                else -> -2
                            }
                        }
                    }
                    results = results + (profile.id to delay)
                }
                val best = results.filterValues { it > 0 }.minByOrNull { it.value }?.key
                if (autoSelect && best != null) { Settings.selectedProfile = best; selected = best }
                testProgress = if (best == null) getString(R.string.af_text_12) else if (autoSelect) getString(R.string.af_text_13) else getString(R.string.af_text_14)
            } finally {
                latencyProbeInProgress = false
                testing = false
            }
        }
    }

    private fun editSelectedConfig() {
        val profile = profiles.firstOrNull { it.id == selected } ?: return
        if (!editable) return
        busy = true
        lifecycleScope.launch {
            try {
                val file = File(profile.typed.path)
                val text = withContext(Dispatchers.IO) {
                    require(file.length() <= ConfigImporter.MAX_BYTES)
                    file.readText()
                }
                configEdit = ConfigEdit(profile.id, profile.name, text)
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (_: Exception) {
                error = getString(R.string.af_text_03)
            } finally {
                busy = false
            }
        }
    }

    private fun saveConfigEdit(draft: ConfigEdit, name: String, text: String) {
        val profile = profiles.firstOrNull { it.id == draft.profileId } ?: return
        if (!editable) return
        busy = true
        lifecycleScope.launch {
            try {
                withContext(Dispatchers.IO) {
                    val oldFile = File(profile.typed.path).canonicalFile
                    val directory = File(filesDir, "configs").canonicalFile
                    val newFile = if (text == draft.text) null else {
                        val config = ConfigImporter.parse(text)
                        val bytes = config.toByteArray(Charsets.UTF_8)
                        require(bytes.size <= ConfigImporter.MAX_BYTES)
                        Libbox.checkConfig(config)
                        File(directory, "${UUID.randomUUID()}.json").also { it.writeBytes(bytes) }
                    }
                    val old = profile.typed
                    val typed = TypedProfile().apply {
                        path = newFile?.path ?: old.path
                        type = old.type
                        remoteURL = old.remoteURL
                        lastUpdated = old.lastUpdated
                        autoUpdate = old.autoUpdate
                        autoUpdateInterval = old.autoUpdateInterval
                    }
                    val updated = Profile(profile.id, profile.userOrder, name, profile.icon, typed)
                    try {
                        check(ProfileManager.update(updated) == 1)
                    } catch (e: Exception) {
                        if (newFile != null && ProfileManager.get(profile.id)?.typed?.path != newFile.path) newFile.delete()
                        throw e
                    }
                    if (newFile != null && oldFile.parentFile == directory) oldFile.delete()
                }
                refreshProfiles()
                results = results - profile.id
                testProgress = ""
                configEdit = null
            } catch (e: kotlinx.coroutines.CancellationException) {
                throw e
            } catch (_: Exception) {
                error = getString(R.string.af_edit_invalid)
            } finally {
                busy = false
            }
        }
    }

    private fun deleteProfiles(ids: Set<Long>) {
        if (!editable || ids.isEmpty()) return
        busy = true
        lifecycleScope.launch {
            try {
                withContext(Dispatchers.IO) {
                    profiles.filter { it.id in ids }.forEach { profile ->
                        ProfileManager.delete(profile)
                        val file = File(profile.typed.path).canonicalFile
                        if (file.parentFile == File(filesDir, "configs").canonicalFile) file.delete()
                    }
                }
                if (selected in ids) Settings.selectedProfile = -1L
                results = results - ids
                refreshProfiles()
            } catch (_: Exception) { error = getString(R.string.af_text_15); refreshProfiles() }
            finally { busy = false }
        }
    }

    override fun onServiceStatusChanged(status: Status) {
        lifecycleScope.launch {
            this@SimpleActivity.status = status
            if (status == Status.Started) selected = Settings.selectedProfile
        }
    }
    override fun onServiceAlert(type: Alert, message: String?) {
        lifecycleScope.launch { error = getString(R.string.af_text_16, type.name) }
    }
    override fun onDestroy() { connection.disconnect(); super.onDestroy() }

    @Composable
    private fun Page() {
        val dark = isSystemInDarkTheme()
        val colors = if (dark) darkColorScheme(primary = Color(0xFF84D4F4), secondary = Color(0xFF76DFD2), background = Color(0xFF101E2D), surface = Color(0xFF1A2C3F), surfaceVariant = Color(0xFF243A50), outlineVariant = Color(0xFF34506A))
            else lightColorScheme(primary = Color(0xFF176183), secondary = Color(0xFF137E76), background = Color(0xFFEDF3F8), surface = Color.White, surfaceVariant = Color(0xFFE1ECF4), outlineVariant = Color(0xFFCADAE6))
        var showPing by rememberSaveable { mutableStateOf(false) }
        var showApps by rememberSaveable { mutableStateOf(false) }
        var showAdvanced by rememberSaveable { mutableStateOf(false) }
        val autoConnectPrefs = remember { getSharedPreferences(UI_PREFERENCES, MODE_PRIVATE) }
        var triggerProfile by remember { mutableLongStateOf(autoConnectPrefs.getLong(AUTO_CONNECT_PROFILE, -1)) }
        var triggerApps by remember { mutableStateOf(autoConnectPrefs.getStringSet(AUTO_CONNECT_APPS, emptySet()).orEmpty()) }
        var showTriggerPicker by rememberSaveable { mutableStateOf(false) }
        var showTriggerDisclosure by rememberSaveable { mutableStateOf(false) }
        var showImport by remember { mutableStateOf(false) }
        var config by remember { mutableStateOf("") }
        var name by remember { mutableStateOf("") }
        var search by remember { mutableStateOf("") }
        var showSystem by remember { mutableStateOf(false) }
        var autoSelect by remember { mutableStateOf(getPreferences(0).getBoolean("autoSelect", true)) }
        var pendingDelete by remember { mutableStateOf<Set<Long>>(emptySet()) }
        val scope = rememberCoroutineScope()
        MaterialTheme(colorScheme = colors) {
            CompositionLocalProvider(LocalLayoutDirection provides if (persian) LayoutDirection.Rtl else LayoutDirection.Ltr) {
                Surface(Modifier.fillMaxSize(), color = colors.background) {
                    LazyColumn(Modifier.fillMaxSize().safeDrawingPadding(), contentPadding = PaddingValues(20.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        item {
                            Row(Modifier.fillMaxWidth().padding(vertical = 8.dp), verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                                AirFilterTurbine(Modifier.size(44.dp))
                                Column(Modifier.weight(1f)) {
                                    Text("AirFilter", style = MaterialTheme.typography.headlineMedium, fontWeight = FontWeight.Bold)
                                    Text(getString(R.string.af_text_17), color = colors.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
                                }
                                Surface(color = colors.surfaceVariant, shape = RoundedCornerShape(10.dp)) {
                                    Text("VPN", Modifier.padding(horizontal = 12.dp, vertical = 8.dp), style = MaterialTheme.typography.labelMedium, color = colors.primary)
                                }
                            }
                        }
                        item {
                            Surface(Modifier.fillMaxWidth(), shape = RoundedCornerShape(28.dp), color = Color(0xFF152C43), border = BorderStroke(1.dp, Color(0xFF34546E))) {
                                Column(
                                    Modifier.background(Brush.verticalGradient(listOf(Color(0xFF213F59), Color(0xFF102237)))).padding(20.dp),
                                    horizontalAlignment = Alignment.CenterHorizontally,
                                    verticalArrangement = Arrangement.spacedBy(20.dp),
                                ) {
                                    AirFilterConnectButton(
                                        status,
                                        enabled = !busy && !testing && (status == Status.Started || (status == Status.Stopped && selected != -1L)),
                                        disabledHint = when { testing -> getString(R.string.af_text_18); busy -> getString(R.string.af_text_19); else -> getString(R.string.af_text_20) },
                                        onClick = ::toggleTunnel,
                                    )
                                    HorizontalDivider(color = Color(0xFF36526A))
                                    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                                        Column(Modifier.weight(1f)) {
                                            Text(getString(R.string.af_text_21), color = Color(0xFFABC1D3), style = MaterialTheme.typography.labelMedium)
                                            Text(profiles.firstOrNull { it.id == selected }?.name ?: getString(R.string.af_text_22), color = Color(0xFFEAF2F8), style = MaterialTheme.typography.titleSmall, maxLines = 1, overflow = TextOverflow.Ellipsis)
                                        }
                                        val selectedDelay = results[selected]
                                        Text(if (selectedDelay != null && selectedDelay > 0) "$selectedDelay ms" else "—", color = Color(0xFF84D4F4), style = MaterialTheme.typography.titleMedium)
                                    }
                                    if (status != Status.Stopped) Text(getString(R.string.af_text_23), color = Color(0xFFABC1D3), style = MaterialTheme.typography.bodySmall)
                                }
                            }
                        }
                        item {
                            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                                Text(getString(R.string.af_text_24), style = MaterialTheme.typography.titleLarge, modifier = Modifier.weight(1f))
                                TextButton(onClick = { showImport = !showImport }, enabled = editable) { Text(getString(R.string.af_text_25)) }
                            }
                        }
                        if (showImport) item {
                            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                                OutlinedTextField(name, { name = it.take(80) }, label = { Text(getString(R.string.af_text_26)) }, modifier = Modifier.fillMaxWidth(), enabled = editable, singleLine = true)
                                Text(getString(R.string.af_text_27), style = MaterialTheme.typography.bodySmall)
                                CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Ltr) {
                                    OutlinedTextField(config, { if (it.length <= ConfigImporter.MAX_BYTES) config = it }, label = { Text("vless:// · vmess:// · WireGuard · sing-box JSON") }, modifier = Modifier.fillMaxWidth(), minLines = 3, maxLines = 7, enabled = editable)
                                }
                                OutlinedButton(onClick = {
                                    val clipboard = getSystemService(ClipboardManager::class.java)
                                    val pasted = clipboard?.primaryClip?.takeIf { it.itemCount > 0 }
                                        ?.getItemAt(0)?.coerceToText(this@SimpleActivity)?.toString()
                                    when {
                                        pasted.isNullOrBlank() -> error = getString(R.string.af_clip_empty)
                                        pasted.length > ConfigImporter.MAX_BYTES -> error = getString(R.string.af_clip_large)
                                        else -> config = pasted
                                    }
                                }, enabled = editable) { Text(getString(R.string.af_clipboard)) }
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    Button(onClick = { scope.launch { val before = profiles.size; importConfig(config, name); if (profiles.size > before) { config = ""; name = ""; showImport = false } } }, enabled = editable && config.isNotBlank()) { Text(getString(R.string.af_text_28)) }
                                    OutlinedButton(onClick = { filePicker.launch(arrayOf("*/*")) }, enabled = editable) { Text(getString(R.string.af_text_29)) }
                                }
                            }
                        }
                        items(profiles, key = { "profile-${it.id}" }) { profile ->
                            Surface(Modifier.fillMaxWidth(), shape = RoundedCornerShape(16.dp), color = if (selected == profile.id) colors.surfaceVariant else colors.surface, border = BorderStroke(1.dp, if (selected == profile.id) colors.primary.copy(alpha = .55f) else colors.outlineVariant)) {
                                Row(Modifier.padding(horizontal = 4.dp, vertical = 6.dp), verticalAlignment = Alignment.CenterVertically) {
                                    RadioButton(selected == profile.id, onClick = { Settings.selectedProfile = profile.id; selected = profile.id }, enabled = editable)
                                    Column(Modifier.weight(1f)) {
                                        Text(profile.name, fontWeight = FontWeight.Medium, maxLines = 2, overflow = TextOverflow.Ellipsis)
                                        results[profile.id]?.let { delay ->
                                            val label = when (delay) {
                                                -1 -> getString(R.string.af_probe_unreachable)
                                                -3 -> getString(R.string.af_probe_no_tunnel)
                                                -2 -> getString(R.string.af_probe_setup)
                                                else -> "$delay ms"
                                            }
                                            Text(label, color = if (delay > 0) colors.primary else colors.error, style = MaterialTheme.typography.bodySmall)
                                        }
                                    }
                                    TextButton(onClick = { pendingDelete = setOf(profile.id) }, enabled = editable) { Text(getString(R.string.af_text_31)) }
                                }
                            }
                        }
                        item { SectionToggle(getString(R.string.af_ping_section), showPing) { showPing = !showPing } }
                        if (showPing && profiles.isEmpty()) item { Text(getString(R.string.af_no_servers)) }
                        if (showPing && profiles.isNotEmpty()) item {
                            Column {
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    OutlinedButton(onClick = { testAll(autoSelect) }, enabled = editable) { Text(getString(R.string.af_text_33)) }
                                    TextButton(onClick = { pendingDelete = results.filterValues { it == -1 }.keys }, enabled = editable && -1 in results.values) { Text(getString(R.string.af_text_34)) }
                                }
                                if (testing) LinearProgressIndicator(Modifier.fillMaxWidth())
                                if (testProgress.isNotEmpty()) Text(testProgress, style = MaterialTheme.typography.bodySmall)
                                Text(getString(R.string.af_text_35), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                            }
                        }
                        item { SectionToggle(getString(R.string.af_apps_section), showApps) { showApps = !showApps } }
                        if (showApps) {
                        item {
                            Text(getString(R.string.af_text_36), style = MaterialTheme.typography.bodyMedium)
                        }
                        item {
                            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                TextButton(onClick = { excluded = emptySet(); Settings.perAppProxyList = excluded }, enabled = editable) { Text(getString(R.string.af_text_37)) }
                                TextButton(onClick = { excluded = apps.map { it.pkg }.toSet(); Settings.perAppProxyList = excluded }, enabled = editable && apps.isNotEmpty()) { Text(getString(R.string.af_text_38)) }
                            }
                            OutlinedTextField(search, { search = it }, label = { Text(getString(R.string.af_text_39)) }, singleLine = true, modifier = Modifier.fillMaxWidth())
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Checkbox(showSystem, { showSystem = it })
                                Text(getString(R.string.af_text_40))
                            }
                        }
                        val visibleApps = apps.filter { (showSystem || !it.system) && (it.name.contains(search, true) || it.pkg.contains(search, true)) }
                        if (visibleApps.isEmpty()) item { Text(getString(R.string.af_text_41)) }
                        items(visibleApps, key = { it.pkg }) { app ->
                            Row(Modifier.fillMaxWidth().padding(vertical = 4.dp), verticalAlignment = Alignment.CenterVertically) {
                                Surface(shape = RoundedCornerShape(12.dp), color = if (app.pkg !in excluded) colors.primaryContainer else colors.surfaceVariant) {
                                    Box(Modifier.size(40.dp), contentAlignment = Alignment.Center) {
                                        Text(app.name.take(1), fontWeight = FontWeight.Bold, color = if (app.pkg !in excluded) colors.onPrimaryContainer else colors.onSurfaceVariant)
                                    }
                                }
                                Spacer(Modifier.width(12.dp))
                                Column(Modifier.weight(1f)) {
                                    Text(app.name)
                                    Text(app.pkg, style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant)
                                }
                                Switch(app.pkg !in excluded, modifier = Modifier.semantics { contentDescription = getString(R.string.af_text_42, app.name) }, onCheckedChange = { useVPN ->
                                    excluded = if (useVPN) excluded - app.pkg else excluded + app.pkg
                                    Settings.perAppProxyList = excluded
                                }, enabled = editable)
                            }
                        }
                        }
                        item { SectionToggle(getString(R.string.af_advanced), showAdvanced) { showAdvanced = !showAdvanced } }
                        if (showAdvanced) item {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Text(getString(R.string.af_language), Modifier.weight(1f))
                                for ((language, label) in listOf("en" to "English", "fa" to "فارسی")) {
                                    FilterChip(selected = persian == (language == "fa"), enabled = !busy && !testing,
                                        onClick = {
                                            if (persian != (language == "fa")) {
                                                getSharedPreferences("airfilter_ui", MODE_PRIVATE).edit().putString("language", language).apply()
                                                recreate()
                                            }
                                        }, label = { Text(label) }, modifier = Modifier.padding(start = 6.dp))
                                }
                            }
                        }
                        if (showAdvanced) item {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Checkbox(autoSelect, onCheckedChange = {
                                    autoSelect = it
                                    getPreferences(0).edit().putBoolean("autoSelect", it).apply()
                                }, enabled = editable)
                                Text(getString(R.string.af_text_32), style = MaterialTheme.typography.bodyMedium)
                            }
                            OutlinedButton(onClick = ::editSelectedConfig, enabled = editable && profiles.any { it.id == selected }) {
                                Text(getString(R.string.af_edit_config))
                            }
                            Text(getString(R.string.af_trigger_default, profiles.firstOrNull { it.id == triggerProfile }?.name
                                ?: getString(R.string.af_trigger_none)))
                            OutlinedButton(
                                enabled = editable && profiles.any { it.id == selected },
                                onClick = {
                                    triggerProfile = selected
                                    autoConnectPrefs.edit().putLong(AUTO_CONNECT_PROFILE, selected).apply()
                                },
                            ) { Text(getString(R.string.af_trigger_set_default)) }
                            OutlinedButton(onClick = { showTriggerPicker = true }, enabled = apps.isNotEmpty()) {
                                Text(getString(R.string.af_trigger_choose, triggerApps.size))
                            }
                            if (triggerApps.isNotEmpty() && profiles.any { it.id == triggerProfile }) {
                                Text(
                                    getString(
                                        if (autoConnectServiceConnected.value) R.string.af_trigger_ready
                                        else R.string.af_trigger_disconnected
                                    ),
                                    style = MaterialTheme.typography.bodySmall,
                                )
                            }
                            OutlinedButton(onClick = { showTriggerDisclosure = true }) {
                                Text(getString(R.string.af_trigger_enable))
                            }
                        }
                        item { Text(getString(R.string.af_text_43), style = MaterialTheme.typography.bodySmall, color = colors.onSurfaceVariant) }
                    }
                    if (busy) Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
                }
                if (showTriggerDisclosure) {
                    AlertDialog(
                        onDismissRequest = { showTriggerDisclosure = false },
                        title = { Text(getString(R.string.af_trigger_title)) },
                        text = { Text(getString(R.string.af_trigger_disclosure)) },
                        confirmButton = {
                            TextButton(onClick = {
                                showTriggerDisclosure = false
                                startActivity(Intent(android.provider.Settings.ACTION_ACCESSIBILITY_SETTINGS))
                            }) { Text(getString(R.string.af_trigger_enable)) }
                        },
                        dismissButton = {
                            TextButton(onClick = { showTriggerDisclosure = false }) { Text(getString(R.string.af_text_48)) }
                        },
                    )
                }
                if (showTriggerPicker) {
                    AlertDialog(
                        onDismissRequest = { showTriggerPicker = false },
                        title = { Text(getString(R.string.af_trigger_title)) },
                        text = {
                            LazyColumn(Modifier.heightIn(max = 360.dp)) {
                                items(apps.filter { !it.system || it.pkg in triggerApps }, key = { it.pkg }) { app ->
                                    Row(verticalAlignment = Alignment.CenterVertically) {
                                        Checkbox(app.pkg in triggerApps, onCheckedChange = { enabled ->
                                            triggerApps = if (enabled) triggerApps + app.pkg else triggerApps - app.pkg
                                            autoConnectPrefs.edit().putStringSet(AUTO_CONNECT_APPS, triggerApps).apply()
                                        })
                                        Text(app.name)
                                    }
                                }
                            }
                        },
                        confirmButton = {
                            TextButton(onClick = { showTriggerPicker = false }) { Text(getString(R.string.af_text_45)) }
                        },
                    )
                }
                configEdit?.let { draft ->
                    ConfigEditor(
                        initialName = draft.name,
                        initialJson = draft.text,
                        editable = editable,
                        onDismiss = { if (!busy) configEdit = null },
                        onSave = { name, json -> saveConfigEdit(draft, name, json) },
                    )
                }
                error?.let { message ->
                    AlertDialog(onDismissRequest = { error = null }, title = { Text(getString(R.string.af_text_44)) }, text = { Text(message) }, confirmButton = { TextButton(onClick = { error = null }) { Text(getString(R.string.af_text_45)) } })
                }
                incomingConfig?.let { uri ->
                    AlertDialog(
                        onDismissRequest = { incomingConfig = null },
                        title = { Text(getString(R.string.af_text_29)) },
                        text = { Text(getString(if (editable) R.string.af_external_confirm else R.string.af_external_wait)) },
                        confirmButton = {
                            TextButton(enabled = editable, onClick = {
                                incomingConfig = null
                                importFile(uri)
                            }) { Text(getString(R.string.af_text_29)) }
                        },
                        dismissButton = { TextButton(onClick = { incomingConfig = null }) { Text(getString(R.string.af_text_48)) } },
                    )
                }
                if (pendingDelete.isNotEmpty()) AlertDialog(onDismissRequest = { pendingDelete = emptySet() }, title = { Text(getString(R.string.af_text_46, pendingDelete.size)) }, text = { Text(getString(R.string.af_text_47)) }, confirmButton = { TextButton(onClick = { val ids = pendingDelete; pendingDelete = emptySet(); deleteProfiles(ids) }) { Text(getString(R.string.af_text_31)) } }, dismissButton = { TextButton(onClick = { pendingDelete = emptySet() }) { Text(getString(R.string.af_text_48)) } })
            }
        }
    }

    @Composable
    private fun SectionToggle(title: String, expanded: Boolean, onClick: () -> Unit) {
        OutlinedButton(onClick = onClick, modifier = Modifier.fillMaxWidth()
            .semantics { androidx.compose.ui.semantics.SemanticsProperties.StateDescription.let { this[it] = getString(if (expanded) R.string.af_expanded else R.string.af_collapsed) } }) {
            Text(title, Modifier.weight(1f))
            Text(if (expanded) "−" else "+")
        }
    }

    private data class ConfigEdit(val profileId: Long, val name: String, val text: String)
    private data class AppEntry(val pkg: String, val name: String, val system: Boolean)
}
