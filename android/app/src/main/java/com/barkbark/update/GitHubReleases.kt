package com.barkbark.update

import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import java.io.File
import java.io.IOException
import java.io.InterruptedIOException
import java.net.HttpURLConnection
import java.net.URL

/**
 * The BarkBark suite's GitHub Releases client for Android (android/README.md in the suite assets):
 * fetches the latest release of [repo] and its [apkName] asset. Plain JVM code (no Android
 * classes), so unit tests run it against a local HttpServer on 127.0.0.1. Copy unchanged into
 * app/src/main/java/com/barkbark/update/GitHubReleases.kt.
 *
 * With a [token] (a read-only fine-grained GitHub token for the repository) it works for private
 * repositories: every API call carries `Authorization: Bearer <token>`, and the APK comes through
 * the API's asset URL (`apiUrl`), whose redirect to GitHub's signed file host is followed without
 * the Authorization header.
 */
class GitHubReleases(
    private val apiBase: String,
    private val repo: String,
    private val apkName: String,
    private val userAgent: String,
    private val token: String? = null,
    private val fallbackApkNames: List<String> = emptyList(),
) {
    /** [url]: public download URL; [apiUrl]: API asset URL used for authenticated private downloads. */
    class Asset(val url: String, val size: Long, val apiUrl: String = "")

    class Release(val tag: String, val notes: String, val pageUrl: String, val apk: Asset?)

    /** What went wrong, in words for the user. */
    class Failure(message: String) : Exception(message)

    fun latest(): Release = parseRelease(
        getJson("/repos/$repo/releases/latest") as? JSONObject
            ?: throw Failure("GitHub's answer has no release in it."),
        apkName,
        fallbackApkNames,
    )

    /** Published releases newer than [current], newest first: (tag, notes). */
    fun since(current: String): List<Pair<String, String>> {
        val list = getJson("/repos/$repo/releases?per_page=100") as? JSONArray
            ?: throw Failure("GitHub's answer has no releases in it.")
        val now = versionTuple(current) ?: emptyList()
        return (0 until list.length()).mapNotNull { list.optJSONObject(it) }
            .filter { !it.optBoolean("draft") && !it.optBoolean("prerelease") }
            .mapNotNull { r -> versionTuple(r.optString("tag_name"))?.let { v -> v to r } }
            .filter { (v, _) -> compareVersions(v, now) > 0 }
            .sortedWith { a, b -> compareVersions(b.first, a.first) }
            .map { (_, r) -> r.optString("tag_name") to r.optString("body").trim() }
    }

    fun download(
        asset: Asset,
        dest: File,
        report: (Float) -> Unit = {},
        cancelled: () -> Boolean = { false },
    ) {
        val conn = if (signedIn && asset.apiUrl.isNotEmpty()) openSignedDownload(asset.apiUrl)
        else open(asset.url, "application/octet-stream")
        try {
            val code = conn.responseCode
            if (code == 401) throw Failure(BAD_TOKEN)
            if (code != 200) throw Failure("The download failed (GitHub answered $code).")
            val total = conn.contentLengthLong.takeIf { it > 0 } ?: asset.size
            var done = 0L
            dest.parentFile?.mkdirs()
            conn.inputStream.use { input ->
                dest.outputStream().use { output ->
                    val buf = ByteArray(1 shl 16)
                    while (true) {
                        if (cancelled()) throw InterruptedIOException("Cancelled")
                        val n = input.read(buf)
                        if (n < 0) break
                        output.write(buf, 0, n)
                        done += n
                        if (total > 0) report((done.toFloat() / total).coerceAtMost(1f))
                    }
                }
            }
            if (asset.size > 0 && done != asset.size) {
                throw Failure("The download is incomplete ($done of ${asset.size} bytes).")
            }
        } catch (e: IOException) {
            dest.delete()
            if (e is InterruptedIOException && cancelled()) throw e
            throw Failure("The download stopped. Check the connection and try again.")
        } catch (e: Failure) {
            dest.delete()
            throw e
        } finally {
            conn.disconnect()
        }
    }

    private val signedIn get() = !token.isNullOrBlank()

    private fun open(url: String, accept: String, withToken: Boolean = false): HttpURLConnection =
        (URL(url).openConnection() as HttpURLConnection).apply {
            connectTimeout = 15_000
            readTimeout = 30_000
            instanceFollowRedirects = true
            setRequestProperty("Accept", accept)
            setRequestProperty("User-Agent", userAgent)
            if (withToken && signedIn) setRequestProperty("Authorization", "Bearer ${token!!.trim()}")
        }

    /**
     * Private release asset: ask the GitHub API with the token, then follow the 302 redirect to
     * GitHub's signed file host without the Authorization header (the CDN rejects requests carrying both).
     */
    private fun openSignedDownload(apiUrl: String): HttpURLConnection {
        val first = open(apiUrl, "application/octet-stream", withToken = true).apply {
            instanceFollowRedirects = false
        }
        val code = try {
            first.responseCode
        } catch (e: IOException) {
            first.disconnect()
            throw Failure("The download stopped. Check the connection and try again.")
        }
        if (code !in 300..399) return first
        val location = first.getHeaderField("Location")
        first.disconnect()
        if (location.isNullOrEmpty()) throw Failure("The download failed (GitHub sent no file address).")
        return open(URL(URL(apiUrl), location).toString(), "application/octet-stream")
    }

    private fun getJson(path: String): Any {
        val conn = open(apiBase.trimEnd('/') + path, "application/vnd.github+json", withToken = true)
        try {
            val code = try {
                conn.responseCode
            } catch (e: IOException) {
                throw Failure("Couldn't reach GitHub. Check the connection.")
            }
            when (code) {
                200 -> Unit
                401 -> throw Failure(BAD_TOKEN)
                404 -> throw Failure(
                    if (signedIn) "No release found. Is the GitHub token allowed to read this app's repository?"
                    else "No release found. If the app's GitHub repository is private, add a GitHub token in Settings."
                )
                403, 429 -> throw Failure("GitHub is busy. Try again later.")
                else -> throw Failure("GitHub answered $code. Try again later.")
            }
            val text = try {
                conn.inputStream.bufferedReader().use { it.readText() }
            } catch (e: IOException) {
                throw Failure("Couldn't reach GitHub. Check the connection.")
            }
            return try {
                if (text.trimStart().startsWith("[")) JSONArray(text) else JSONObject(text)
            } catch (e: JSONException) {
                throw Failure("GitHub's answer couldn't be read.")
            }
        } finally {
            conn.disconnect()
        }
    }

    companion object {
        const val BAD_TOKEN = "GitHub didn't accept the token. Check it, or make a new one."

        fun parseRelease(json: JSONObject, apkName: String, fallbackApkNames: List<String> = emptyList()): Release {
            val tag = json.optString("tag_name")
            if (versionTuple(tag) == null) throw Failure("GitHub's answer names no release version.")
            val assets = json.optJSONArray("assets") ?: JSONArray()
            val items = (0 until assets.length()).mapNotNull { assets.optJSONObject(it) }
                .filter { it.optString("browser_download_url").isNotEmpty() || it.optString("url").isNotEmpty() }
            val candidates = listOf(apkName) + fallbackApkNames
            val chosen = candidates.firstNotNullOfOrNull { name ->
                items.firstOrNull { it.optString("name") == name }
            }
            val apk = chosen?.let { Asset(it.optString("browser_download_url"), it.optLong("size"), it.optString("url")) }
            return Release(tag, json.optString("body").trim(), json.optString("html_url"), apk)
        }
    }
}

/** [1, 10] for "v1.10" or "1.10", trailing zeros dropped (1.0 is 1); null when there's no version. */
fun versionTuple(text: String?): List<Int>? {
    val m = Regex("""^\s*[vV]?(\d+(?:\.\d+)*)""").find(text ?: return null) ?: return null
    val parts = m.groupValues[1].split('.').map { it.toIntOrNull() ?: return null }.toMutableList()
    while (parts.size > 1 && parts.last() == 0) parts.removeAt(parts.lastIndex)
    return parts
}

fun compareVersions(a: List<Int>, b: List<Int>): Int {
    for (i in 0 until maxOf(a.size, b.size)) {
        val c = a.getOrElse(i) { 0 }.compareTo(b.getOrElse(i) { 0 })
        if (c != 0) return c
    }
    return 0
}

fun isNewer(tag: String?, current: String): Boolean {
    val new = versionTuple(tag) ?: return false
    return compareVersions(new, versionTuple(current) ?: emptyList()) > 0
}

/** Every version since this one under its version as a heading, or just the release's own notes. */
fun updateNotes(release: GitHubReleases.Release, since: List<Pair<String, String>>?): String =
    if (since != null && since.size > 1) {
        since.joinToString("\n\n") { (tag, notes) -> "## $tag\n\n${notes.ifEmpty { "(no notes)" }}" }
    } else {
        release.notes
    }
