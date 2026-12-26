package com.barkbark.update

import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.pm.ApplicationInfo
import androidx.core.content.FileProvider
import androidx.core.content.edit
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.io.InterruptedIOException

/**
 * Configuration for a BarkBark Android app's self-updater:
 *   UpdateConfig(name = "BarkBark Example", repo = "Thmyris/bb-example", short = "BBExample")
 * Expects `<short>-android.apk` on the repository's GitHub releases (falling back to legacy `<short>.apk`; public or private with a saved token).
 */
data class UpdateConfig(
    val name: String,
    val repo: String,
    val short: String,
    val apkName: String = "$short-android.apk",
    val fallbackApkNames: List<String> = listOf("$short.apk"),
)

/**
 * Self-updates from the app's GitHub releases (public, or private with an optional read-only
 * fine-grained GitHub token saved in Settings), only when the user says so (the BarkBark suite's
 * standard): checks a few seconds after the app opens and then at most once every 24 h, offers
 * Update now / Later / Skip this version, verifies the downloaded APK's package name and version,
 * and hands it to Android's package installer via FileProvider.
 *
 * Copy unchanged into app/src/main/java/com/barkbark/update/UpdateManager.kt.
 */
class UpdateManager(
    context: Context,
    val config: UpdateConfig,
    private val scope: CoroutineScope = CoroutineScope(SupervisorJob() + Dispatchers.Main),
) {
    sealed interface State {
        data object Idle : State
        data object Checking : State
        data class Latest(val version: String) : State
        data class Failed(val message: String) : State
        data class Offer(val release: GitHubReleases.Release, val notes: String) : State
        data class Downloading(val tag: String, val fraction: Float) : State
    }

    private val app = context.applicationContext
    private val prefs = app.getSharedPreferences("updates", 0)
    private val _state = MutableStateFlow<State>(State.Idle)
    val state: StateFlow<State> = _state.asStateFlow()
    private val _auto = MutableStateFlow(prefs.getBoolean(KEY_AUTO, true))
    val autoCheck: StateFlow<Boolean> = _auto.asStateFlow()

    /** Optional read-only GitHub token for private repositories; "" when none is saved. */
    private val _token = MutableStateFlow(prefs.getString(KEY_TOKEN, "") ?: "")
    val githubToken: StateFlow<String> = _token.asStateFlow()

    val currentVersion: String =
        app.packageManager.getPackageInfo(app.packageName, 0).versionName ?: "0"

    private val debuggable = app.applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE != 0
    private var job: Job? = null
    private var lookedThisRun = false
    private val updateDir = File(app.cacheDir, "updates")

    init {
        updateDir.deleteRecursively()
    }

    private fun releases(): GitHubReleases {
        val api = prefs.getString(KEY_API, null)?.takeIf { debuggable } ?: GITHUB_API
        return GitHubReleases(
            apiBase = api,
            repo = config.repo,
            apkName = config.apkName,
            userAgent = "${config.short}/$currentVersion (Android)",
            token = _token.value.ifBlank { null },
            fallbackApkNames = config.fallbackApkNames,
        )
    }

    /** Saves (or with "" removes) the GitHub token, then immediately checks for updates when saved. */
    fun setGitHubToken(token: String) {
        val t = token.trim()
        _token.value = t
        prefs.edit { if (t.isEmpty()) remove(KEY_TOKEN) else putString(KEY_TOKEN, t) }
        if (t.isNotEmpty()) checkNow()
    }

    /** Debug builds / tests only: point update checks at a local GitHub stand-in. */
    fun setApiOverride(url: String?) {
        if (!debuggable) return
        prefs.edit {
            if (url.isNullOrBlank()) remove(KEY_API) else putString(KEY_API, url)
            remove(KEY_LAST_CHECK)
        }
    }

    fun setAutoCheck(on: Boolean) {
        _auto.value = on
        prefs.edit { putBoolean(KEY_AUTO, on) }
    }

    /** Call when the main Activity becomes visible (e.g. Lifecycle ON_START). */
    fun onAppVisible() {
        if (!_auto.value || job?.isActive == true || _state.value != State.Idle) return
        val last = prefs.getLong(KEY_LAST_CHECK, 0)
        if (System.currentTimeMillis() - last < CHECK_INTERVAL_MS) return
        val wait = if (lookedThisRun) 0L else START_DELAY_MS
        job = scope.launch {
            delay(wait)
            check(manual = false)
        }
    }

    /** Manual "Check for updates" button/menu action. */
    fun checkNow() {
        job?.cancel()
        job = scope.launch { check(manual = true) }
    }

    private suspend fun check(manual: Boolean) {
        lookedThisRun = true
        prefs.edit { putLong(KEY_LAST_CHECK, System.currentTimeMillis()) }
        if (manual) _state.value = State.Checking
        try {
            val gh = releases()
            val release = withContext(Dispatchers.IO) { gh.latest() }
            val skipped = prefs.getString(KEY_SKIPPED, null)
            when {
                !isNewer(release.tag, currentVersion) ->
                    _state.value = if (manual) State.Latest(currentVersion) else State.Idle
                !manual && release.tag == skipped -> _state.value = State.Idle
                else -> {
                    val since = try {
                        withContext(Dispatchers.IO) { gh.since(currentVersion) }
                    } catch (e: GitHubReleases.Failure) {
                        null
                    }
                    _state.value = State.Offer(release, updateNotes(release, since))
                }
            }
        } catch (e: GitHubReleases.Failure) {
            _state.value = if (manual) State.Failed(e.message ?: "The check failed.") else State.Idle
        }
    }

    fun later() {
        _state.value = State.Idle
    }

    fun skip(tag: String) {
        prefs.edit { putString(KEY_SKIPPED, tag) }
        _state.value = State.Idle
    }

    fun dismiss() {
        job?.cancel()
        _state.value = State.Idle
    }

    fun updateNow(release: GitHubReleases.Release) {
        val asset = release.apk
        if (asset == null) {
            _state.value = State.Failed("This release has no ${config.apkName} to install.")
            return
        }
        job?.cancel()
        _state.value = State.Downloading(release.tag, 0f)
        job = scope.launch {
            val file = File(updateDir, config.apkName)
            try {
                withContext(Dispatchers.IO) {
                    releases().download(
                        asset, file,
                        report = { _state.value = State.Downloading(release.tag, it) },
                        cancelled = { !isActive },
                    )
                }
                checkApk(file, release.tag)
                install(file)
                _state.value = State.Idle
            } catch (e: GitHubReleases.Failure) {
                _state.value = State.Failed(e.message ?: "The update failed.")
            } catch (e: InterruptedIOException) {
                file.delete()
            } catch (e: CancellationException) {
                file.delete()
                throw e
            }
        }
    }

    private fun checkApk(file: File, tag: String) {
        val info = app.packageManager.getPackageArchiveInfo(file.path, 0)
        if (info == null || info.packageName != app.packageName) {
            file.delete()
            throw GitHubReleases.Failure("The download isn't ${config.name}.")
        }
        if (!isNewer(info.versionName, currentVersion)) {
            file.delete()
            throw GitHubReleases.Failure("The download is v${info.versionName}, not $tag.")
        }
    }

    private fun install(file: File) {
        val uri = FileProvider.getUriForFile(app, "${app.packageName}.updates", file)
        val intent = Intent(Intent.ACTION_VIEW)
            .setDataAndType(uri, "application/vnd.android.package-archive")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
        try {
            app.startActivity(intent)
        } catch (e: ActivityNotFoundException) {
            throw GitHubReleases.Failure("This phone has no app that installs APKs.")
        }
    }

    companion object {
        const val GITHUB_API = "https://api.github.com"
        const val CREATE_TOKEN_URL = "https://github.com/settings/personal-access-tokens/new"
        const val CHECK_INTERVAL_MS = 24 * 3600 * 1000L
        const val START_DELAY_MS = 5_000L

        private const val KEY_AUTO = "auto"
        private const val KEY_LAST_CHECK = "lastCheck"
        private const val KEY_SKIPPED = "skipped"
        private const val KEY_API = "api"
        private const val KEY_TOKEN = "githubToken"
    }
}
