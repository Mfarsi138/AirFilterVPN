package io.nekohasekai.sfa.simple

import androidx.annotation.StringRes
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import io.nekohasekai.sfa.R
import org.json.JSONObject

private data class EditField(
    @StringRes val label: Int,
    val owner: JSONObject,
    val key: String,
    val isPort: Boolean = false,
    val isSecret: Boolean = false,
) {
    val initial: String get() = owner.optString(key, "")
}

private class ConfigForm(text: String) {
    val document = JSONObject(text)
    private val proxy = document.optJSONArray("outbounds")?.let { items ->
        (0 until items.length()).mapNotNull { items.optJSONObject(it) }
            .filter { it.optString("type") in setOf("vless", "vmess") }.singleOrNull()
    }
    private val wireguard = document.optJSONArray("endpoints")?.let { items ->
        (0 until items.length()).mapNotNull { items.optJSONObject(it) }
            .filter { it.optString("type") == "wireguard" }.singleOrNull()
    }
    val protocol = when {
        proxy != null && wireguard == null -> proxy.optString("type").uppercase()
        wireguard != null && proxy == null -> "WireGuard"
        else -> "sing-box"
    }
    val fields: List<EditField> = buildList {
        if (proxy != null && wireguard == null) {
            add(EditField(R.string.af_edit_host, proxy, "server"))
            add(EditField(R.string.af_edit_port, proxy, "server_port", isPort = true))
            add(EditField(R.string.af_edit_uuid, proxy, "uuid", isSecret = true))
            proxy.optJSONObject("tls")?.takeIf { it.optBoolean("enabled") }?.let {
                add(EditField(R.string.af_edit_sni, it, "server_name"))
            }
            proxy.optJSONObject("transport")?.let {
                when (it.optString("type")) {
                    "ws", "http", "httpupgrade" -> add(EditField(R.string.af_edit_path, it, "path"))
                    "grpc" -> add(EditField(R.string.af_edit_grpc, it, "service_name"))
                }
            }
        } else if (wireguard != null && proxy == null) {
            val peers = wireguard.optJSONArray("peers")
            if (peers?.length() == 1) peers.optJSONObject(0)?.let {
                add(EditField(R.string.af_edit_host, it, "address"))
                add(EditField(R.string.af_edit_port, it, "port", isPort = true))
                add(EditField(R.string.af_edit_public_key, it, "public_key"))
            }
            add(EditField(R.string.af_edit_private_key, wireguard, "private_key", isSecret = true))
        }
    }

    fun apply(values: List<String>): String {
        // Validate first so toggling views never partially applies invalid fields.
        val updated = fields.zip(values).filter { (field, value) -> field.initial != value }.map { (field, value) ->
            field to if (field.isPort) requireNotNull(value.trim().toIntOrNull()?.takeIf { it in 1..65535 })
            else value.trim()
        }
        updated.forEach { (field, value) -> field.owner.put(field.key, value) }
        return document.toString(2)
    }
}

@Composable
internal fun ConfigEditor(
    initialName: String,
    initialJson: String,
    editable: Boolean,
    onDismiss: () -> Unit,
    onSave: (name: String, json: String) -> Unit,
) {
    var name by remember { mutableStateOf(initialName) }
    var raw by remember { mutableStateOf(initialJson) }
    var form by remember { mutableStateOf(runCatching { ConfigForm(initialJson) }.getOrNull()) }
    var values by remember { mutableStateOf(form?.fields?.map { it.initial }.orEmpty()) }
    var jsonMode by remember { mutableStateOf(form == null) }
    var invalid by remember { mutableStateOf(false) }

    fun currentJson(): String? {
        if (jsonMode) return raw
        if (form?.fields?.map { it.initial } == values) return raw
        return runCatching { ConfigForm(raw).apply(values) }.getOrNull()
    }

    AlertDialog(
        onDismissRequest = { if (editable) onDismiss() },
        title = { Text(stringResource(R.string.af_edit_config)) },
        text = {
            Column(
                Modifier.heightIn(max = 490.dp).verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                OutlinedTextField(name, { name = it.take(80) }, label = { Text(stringResource(R.string.af_text_26)) },
                    singleLine = true, enabled = editable, modifier = Modifier.fillMaxWidth())
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    FilterChip(selected = !jsonMode, enabled = editable, onClick = {
                        if (jsonMode) {
                            val parsed = runCatching { ConfigForm(raw) }.getOrNull()
                            invalid = parsed == null
                            if (parsed != null) {
                                form = parsed
                                values = parsed.fields.map { it.initial }
                                jsonMode = false
                            }
                        }
                    }, label = { Text(stringResource(R.string.af_edit_form)) })
                    FilterChip(selected = jsonMode, enabled = editable, onClick = {
                        if (!jsonMode) {
                            val text = currentJson()
                            invalid = text == null
                            if (text != null) { raw = text; jsonMode = true }
                        }
                    }, label = { Text("JSON") })
                }
                HorizontalDivider()
                if (invalid) {
                    Text(stringResource(R.string.af_edit_check_fields), color = MaterialTheme.colorScheme.error)
                }
                if (jsonMode) {
                    CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Ltr) {
                        OutlinedTextField(raw, { if (it.length <= ConfigImporter.MAX_BYTES) { raw = it; invalid = false } },
                            label = { Text("sing-box JSON") }, modifier = Modifier.fillMaxWidth(),
                            minLines = 6, maxLines = 11, enabled = editable)
                    }
                } else {
                    Text(form?.protocol.orEmpty(), style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.primary)
                    if (values.isEmpty()) Text(stringResource(R.string.af_edit_json_only))
                    form?.fields?.forEachIndexed { index, field ->
                        val label = stringResource(field.label)
                        CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Ltr) {
                            OutlinedTextField(
                                value = values[index],
                                onValueChange = { value ->
                                    if (value.length <= 2048) {
                                        values = values.toMutableList().apply { set(index, value) }
                                        invalid = false
                                    }
                                },
                                label = { Text(label) },
                                singleLine = true,
                                enabled = editable,
                                modifier = Modifier.fillMaxWidth(),
                                keyboardOptions = KeyboardOptions(keyboardType = if (field.isPort) KeyboardType.Number
                                    else if (field.isSecret) KeyboardType.Password else KeyboardType.Uri),
                                visualTransformation = if (field.isSecret) PasswordVisualTransformation() else VisualTransformation.None,
                            )
                        }
                    }
                }
            }
        },
        confirmButton = {
            Button(enabled = editable && name.isNotBlank(), onClick = {
                val json = currentJson()
                invalid = json == null
                if (json != null) onSave(name.trim(), json)
            }) { Text(stringResource(R.string.af_text_28)) }
        },
        dismissButton = {
            TextButton(onClick = onDismiss, enabled = editable) { Text(stringResource(R.string.af_text_48)) }
        },
    )
}
