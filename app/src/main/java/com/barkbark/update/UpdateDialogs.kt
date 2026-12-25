package com.barkbark.update

import android.content.ActivityNotFoundException
import android.content.ClipboardManager
import android.content.Intent
import android.net.Uri
import android.widget.Toast
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.barkbark.update.UpdateManager.State

/**
 * Jetpack Compose Material 3 dialogs and private-repo token UI for [UpdateManager]:
 * - [UpdateDialogs]: Checking, Latest, Failed, Offer (with CHANGELOG.md formatting), Downloading.
 * - [GitHubTokenSection]: optional guided fine-grained read-only GitHub token setup for private repos.
 * Copy unchanged into app/src/main/java/com/barkbark/update/UpdateDialogs.kt.
 */
@Composable
fun UpdateDialogs(updates: UpdateManager) {
    val state by updates.state.collectAsStateWithLifecycle()
    val auto by updates.autoCheck.collectAsStateWithLifecycle()
    val appName = updates.config.name

    when (val s = state) {
        State.Idle -> Unit
        State.Checking -> AlertDialog(
            onDismissRequest = updates::dismiss,
            title = { Text("Checking for updates\u2026") },
            text = { LinearProgressIndicator(Modifier.fillMaxWidth()) },
            confirmButton = { TextButton(onClick = updates::dismiss) { Text("Cancel") } },
        )
        is State.Latest -> AlertDialog(
            onDismissRequest = updates::dismiss,
            title = { Text("You're up to date") },
            text = { Text("$appName v${s.version} is the latest version.") },
            confirmButton = { TextButton(onClick = updates::dismiss) { Text("OK") } },
        )
        is State.Failed -> AlertDialog(
            onDismissRequest = updates::dismiss,
            title = { Text("Couldn't check for updates") },
            text = { Text(s.message) },
            confirmButton = { TextButton(onClick = updates::dismiss) { Text("OK") } },
        )
        is State.Offer -> AlertDialog(
            onDismissRequest = updates::later,
            title = { Text("$appName ${s.release.tag}") },
            text = {
                Column {
                    Text("You have version ${updates.currentVersion}.")
                    if (s.notes.isNotBlank()) {
                        Spacer(Modifier.height(12.dp))
                        Text("What's new", style = MaterialTheme.typography.titleSmall)
                        Spacer(Modifier.height(4.dp))
                        Column(Modifier.heightIn(max = 280.dp).verticalScroll(rememberScrollState())) {
                            Text(notesText(s.notes), style = MaterialTheme.typography.bodyMedium)
                        }
                    }
                    Spacer(Modifier.height(8.dp))
                    Row(
                        Modifier.fillMaxWidth().clickable { updates.setAutoCheck(!auto) },
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Checkbox(checked = auto, onCheckedChange = updates::setAutoCheck)
                        Text("Check for updates automatically", style = MaterialTheme.typography.bodyMedium)
                    }
                }
            },
            // Stacked vertically so three action labels never clip on narrow phone screens.
            confirmButton = {
                Column(horizontalAlignment = Alignment.End) {
                    TextButton(onClick = { updates.updateNow(s.release) }) { Text("Update now") }
                    TextButton(onClick = updates::later) { Text("Later") }
                    TextButton(onClick = { updates.skip(s.release.tag) }) { Text("Skip this version") }
                }
            },
        )
        is State.Downloading -> AlertDialog(
            onDismissRequest = {},
            title = { Text("Downloading ${s.tag}\u2026") },
            text = {
                Column {
                    LinearProgressIndicator(progress = { s.fraction }, modifier = Modifier.fillMaxWidth())
                    Spacer(Modifier.height(8.dp))
                    Text(
                        "Android will ask to install it.",
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            },
            confirmButton = { TextButton(onClick = updates::dismiss) { Text("Cancel") } },
        )
    }
}

/**
 * Standard BarkBark private-repo update sign-in section: place right under "Check for updates" in
 * Settings when the app's GitHub repository is private. Links directly to GitHub's fine-grained
 * token page with exact step-by-step instructions (what to select and what not to select), plus a
 * one-tap Paste button and Save/Remove controls.
 */
@Composable
fun GitHubTokenSection(updates: UpdateManager) {
    val context = LocalContext.current
    val token by updates.githubToken.collectAsStateWithLifecycle()
    var typed by remember { mutableStateOf("") }
    val repoShort = updates.config.repo.substringAfter('/')

    if (token.isNotBlank()) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(
                "Signed in to GitHub for updates.",
                Modifier.weight(1f),
                color = Color(0xFF43A047),
            )
            TextButton(onClick = { updates.setGitHubToken("") }) { Text("Remove") }
        }
        return
    }

    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Text("GitHub sign-in (private repo)", style = MaterialTheme.typography.titleSmall)
        Text(
            "Needed for in-app updates while the repository is private.",
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        OutlinedButton(onClick = {
            try {
                context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(UpdateManager.CREATE_TOKEN_URL)))
            } catch (_: ActivityNotFoundException) {
                Toast.makeText(context, "No browser found to open GitHub", Toast.LENGTH_SHORT).show()
            }
        }) { Text("Create read-only token on GitHub") }
        Surface(
            color = MaterialTheme.colorScheme.surfaceContainerLow,
            shape = RoundedCornerShape(10.dp),
            modifier = Modifier.fillMaxWidth(),
        ) {
            Column(
                Modifier.padding(12.dp),
                verticalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Text("What to pick on that page:", style = MaterialTheme.typography.labelLarge)
                Text("1. Sign in to GitHub if asked.", style = MaterialTheme.typography.bodySmall)
                Text("2. Token name: anything (e.g. Phone updates).", style = MaterialTheme.typography.bodySmall)
                Text("3. Expiration: pick any length (e.g. 1 year).", style = MaterialTheme.typography.bodySmall)
                Text(
                    "4. Repository access: tap \"Only select repositories\" \u2192 select $repoShort. Do NOT pick \"All repositories\".",
                    style = MaterialTheme.typography.bodySmall,
                )
                Text(
                    "5. Permissions \u2192 Repository permissions \u2192 set \"Contents\" to \"Read-only\". Do NOT enable anything else (Metadata turns on by itself).",
                    style = MaterialTheme.typography.bodySmall,
                )
                Text(
                    "6. Tap \"Generate token\", copy the github_pat_\u2026 token, then tap Paste and Save below.",
                    style = MaterialTheme.typography.bodySmall,
                )
            }
        }
        OutlinedTextField(
            value = typed,
            onValueChange = { typed = it },
            label = { Text("GitHub token (github_pat_\u2026)") },
            singleLine = true,
            visualTransformation = PasswordVisualTransformation(),
            keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
            modifier = Modifier.fillMaxWidth(),
        )
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = {
                val clip = context.getSystemService(ClipboardManager::class.java)?.primaryClip
                clip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(context)?.let {
                    typed = it.toString().trim()
                }
            }) { Text("Paste") }
            Button(
                enabled = typed.isNotBlank(),
                onClick = { updates.setGitHubToken(typed); typed = "" },
            ) { Text("Save") }
        }
    }
}

/** Formats CHANGELOG.md release notes: "## v1.2" headings, "- " bullets, and **bold**. */
private fun notesText(notes: String): AnnotatedString = buildAnnotatedString {
    notes.trim().lines().forEachIndexed { i, raw ->
        if (i > 0) append('\n')
        val line = raw.trimEnd()
        when {
            line.startsWith("#") -> withStyle(SpanStyle(fontWeight = FontWeight.Bold)) {
                append(line.trimStart('#', ' '))
            }
            else -> {
                val text = if (line.startsWith("- ") || line.startsWith("* ")) "\u2022 " + line.substring(2) else line
                text.split("**").forEachIndexed { j, part ->
                    if (j % 2 == 1) withStyle(SpanStyle(fontWeight = FontWeight.Bold)) { append(part) } else append(part)
                }
            }
        }
    }
}
