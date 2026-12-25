package com.barkbark.musicplayer.sync

import android.content.Context
import com.barkbark.musicplayer.data.FileDirectoryBackend
import com.barkbark.musicplayer.data.LibraryStore
import com.barkbark.musicplayer.data.MusicFolderManager
import com.barkbark.musicplayer.data.MusicStorageBackend
import com.barkbark.musicplayer.data.StoredFile
import com.barkbark.musicplayer.model.Playlist
import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.Track
import com.barkbark.musicplayer.replaygain.ReplayGainTagParser
import org.json.JSONArray
import org.json.JSONObject
import java.io.IOException
import java.io.OutputStream
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.security.MessageDigest
import java.util.Locale
import kotlin.math.abs

/**
 * Pure-JVM HTTP sync client communicating with BarkBark Jarvis (`/v1/music/` over Tailscale Serve)
 * or the standalone PC BarkBark Music Server (`/api/` over Tailscale/LAN).
 * Handles automatic endpoint detection, health checks, manifest fetching, atomic differential
 * downloads, orphan cleanup, embedded ReplayGain tag extraction, and PC-side ReplayGain scanning.
 */
class SyncClient(
    private val connectTimeoutMs: Int = 8_000,
    private val readTimeoutMs: Int = 30_000,
) {
    private enum class ApiMode(val prefix: String) {
        JARVIS("/v1/music"),
        LEGACY("/api"),
    }

    data class ServerHealth(
        val serverName: String,
        val version: String,
        val trackCount: Int,
        val playlistCount: Int,
        val scanningReplayGain: Boolean,
        val rgScannedCount: Int,
    )

    data class RemoteTrack(
        val id: String,
        val title: String,
        val artist: String,
        val album: String,
        val relativePath: String,
        val size: Long,
        val mtime: Double,
        val durationMs: Long,
        val replayGain: ReplayGainInfo?,
    )

    data class RemoteManifest(
        val tracks: List<RemoteTrack>,
        val playlists: List<Playlist>,
    )

    data class SyncProgress(
        val completedFiles: Int,
        val totalToDownload: Int,
        val currentFileName: String,
    )

    data class SyncResult(
        val downloaded: Int,
        val skippedUpToDate: Int,
        val deletedOrphans: Int,
        val totalTracks: Int,
        val totalPlaylists: Int,
        val tagsUpdated: Int = 0,
    )

    class SyncException(message: String, cause: Throwable? = null) : IOException(message, cause)

    fun normalizeBaseUrl(rawUrl: String): String {
        val trimmed = rawUrl.trim().trimEnd('/')
        if (trimmed.isEmpty()) throw SyncException("Server URL is empty.")
        if (trimmed.startsWith("http://", ignoreCase = true) ||
            trimmed.startsWith("https://", ignoreCase = true)
        ) {
            return trimmed
        }
        // Tailscale Serve MagicDNS hostnames (pc.tailnet.ts.net) serve HTTPS on port 443.
        val hostPart = trimmed.substringBefore('/')
        val isTailnetHttps = !hostPart.contains(':') && hostPart.endsWith(".ts.net", ignoreCase = true)
        return if (isTailnetHttps) "https://$trimmed" else "http://$trimmed"
    }

    fun checkHealth(serverUrl: String, token: String): ServerHealth {
        val base = normalizeBaseUrl(serverUrl)
        val (_, body) = getJsonAuto(base, "health", token)
        return ServerHealth(
            serverName = body.optString("server", "BarkBark Music Server"),
            version = body.optString("version", "1.0"),
            trackCount = body.optInt("track_count", 0),
            playlistCount = body.optInt("playlist_count", 0),
            scanningReplayGain = body.optBoolean("scanning_replaygain", false),
            rgScannedCount = body.optInt("rg_scanned_count", 0),
        )
    }

    fun fetchManifest(serverUrl: String, token: String): RemoteManifest =
        fetchManifestWithMode(normalizeBaseUrl(serverUrl), token).second

    private fun fetchManifestWithMode(base: String, token: String): Pair<ApiMode, RemoteManifest> {
        val (mode, obj) = getJsonAuto(base, "manifest", token)
        val tracksArr = obj.optJSONArray("tracks") ?: JSONArray()
        val tracks = ArrayList<RemoteTrack>(tracksArr.length())
        for (i in 0 until tracksArr.length()) {
            val t = tracksArr.getJSONObject(i)
            tracks.add(
                RemoteTrack(
                    id = t.getString("id"),
                    title = t.optString("title", ""),
                    artist = t.optString("artist", ""),
                    album = t.optString("album", ""),
                    relativePath = t.optString("relative_path", ""),
                    size = t.optLong("size", 0L),
                    mtime = t.optDouble("mtime", 0.0),
                    durationMs = t.optLong("duration_ms", 0L),
                    replayGain = ReplayGainInfo.fromJson(t.optJSONObject("replaygain")),
                ),
            )
        }
        val plArr = obj.optJSONArray("playlists") ?: JSONArray()
        val playlists = ArrayList<Playlist>(plArr.length())
        for (i in 0 until plArr.length()) {
            playlists.add(Playlist.fromJson(plArr.getJSONObject(i)))
        }
        return mode to RemoteManifest(tracks, playlists)
    }

    fun triggerRemoteReplayGainScan(serverUrl: String, token: String, albumScan: Boolean = false): String {
        val base = normalizeBaseUrl(serverUrl)
        val query = if (albumScan) "?mode=album" else "?mode=track"
        val first = postJsonRaw("$base${ApiMode.JARVIS.prefix}/scan-replaygain$query", token)
        val result = if (first.first == 404) {
            postJsonRaw("$base${ApiMode.LEGACY.prefix}/scan-replaygain$query", token)
        } else {
            first
        }
        val (code, text) = result
        if (code !in 200..299) {
            throw SyncException(errorMessage(code, text, token))
        }
        return runCatching { JSONObject(text).optString("status", "Scan started") }
            .getOrDefault("Scan started")
    }

    fun deleteRemoteTrack(serverUrl: String, token: String, trackId: String): String {
        val base = normalizeBaseUrl(serverUrl)
        val encodedId = URLEncoder.encode(trackId, "UTF-8").replace("+", "%20")
        val first = postJsonRaw("$base${ApiMode.JARVIS.prefix}/delete/$encodedId", token)
        val fallbackToLegacy = first.first == 404 && (
            extractServerError(first.second).let { err ->
                err == null || err.equals("Not found", ignoreCase = true) ||
                    err.contains("No such endpoint", ignoreCase = true)
            }
            )
        val result = if (fallbackToLegacy) {
            postJsonRaw("$base${ApiMode.LEGACY.prefix}/delete/$encodedId", token)
        } else {
            first
        }
        val (code, text) = result
        if (code !in 200..299) {
            val serverErr = extractServerError(text)
            if (code == 404 && serverErr != null &&
                (serverErr.contains("No such endpoint", ignoreCase = true) || serverErr.equals("Not found", ignoreCase = true))
            ) {
                throw SyncException("Restart BarkBark Jarvis on your PC to enable remote pt2 deletion.")
            }
            throw SyncException(errorMessage(code, text, token))
        }
        return runCatching {
            JSONObject(text).optString("status").takeIf { it.isNotBlank() } ?: "Deleted from PC pt2 folder"
        }.getOrDefault("Deleted from PC pt2 folder")
    }

    /**
     * Performs a full differential sync against BarkBark Jarvis or the standalone PC server:
     * - Downloads only tracks missing locally or with changed size/mtime
     * - Parses embedded ReplayGain tags as fallback when the server manifest doesn't carry them
     * - Removes local audio files that were deleted from the PC server
     */
    fun syncNow(
        serverUrl: String,
        token: String,
        libraryStore: LibraryStore,
        storage: MusicStorageBackend = FileDirectoryBackend(libraryStore.musicDir),
        context: Context? = null,
        cancelled: () -> Boolean = { false },
        onProgress: (SyncProgress) -> Unit = {},
    ): SyncResult {
        val base = normalizeBaseUrl(serverUrl)
        val (mode, manifest) = fetchManifestWithMode(base, token)
        val existingById = libraryStore.current.trackById
        val localOverrides = libraryStore.getReplayGainOverrides()

        val existingFiles = storage.listAllFiles()
        val existingByLocation = existingFiles.associateBy { it.location }
        val existingByRelLower = existingFiles.associateBy {
            it.relativePath.replace('\\', '/').lowercase(Locale.US)
        }

        // Determine target relative path & which tracks need downloading
        val toDownload = ArrayList<Pair<RemoteTrack, String>>()
        val resolvedStoredByTrackId = HashMap<String, StoredFile>(manifest.tracks.size)
        val claimedRelLower = HashSet<String>(manifest.tracks.size)

        for (rt in manifest.tracks) {
            var targetRelPath = MusicFolderManager.sanitizeRelativePath(rt.relativePath, rt.id)
            if (!claimedRelLower.add(targetRelPath.lowercase(Locale.US))) {
                targetRelPath = MusicFolderManager.disambiguateRelativePath(targetRelPath, rt.id)
                claimedRelLower.add(targetRelPath.lowercase(Locale.US))
            }
            val legacyRelPath = safeLocalFileName(rt.id, rt.relativePath)

            val prev = existingById[rt.id]
            val existingMatch = (prev?.localPath?.let { existingByLocation[it] })
                ?: existingByRelLower[targetRelPath.lowercase(Locale.US)]
                ?: existingByRelLower[legacyRelPath.lowercase(Locale.US)]

            val upToDate = existingMatch != null &&
                existingMatch.size == rt.size &&
                (prev == null || abs(prev.mtime - rt.mtime) < 1.0)

            if (upToDate) {
                resolvedStoredByTrackId[rt.id] = checkNotNull(existingMatch)
            } else {
                toDownload.add(rt to targetRelPath)
            }
        }

        var downloadedCount = 0
        val downloadedIds = HashSet<String>(toDownload.size)
        for ((idx, pair) in toDownload.withIndex()) {
            if (cancelled()) throw SyncException("Sync cancelled.")
            val (rt, targetRelPath) = pair
            onProgress(SyncProgress(idx, toDownload.size, rt.title.ifBlank { rt.relativePath }))
            val encodedId = URLEncoder.encode(rt.id, "UTF-8").replace("+", "%20")
            val stored = downloadTrackToStorage(
                url = "$base${mode.prefix}/file/$encodedId",
                token = token,
                storage = storage,
                relativePath = targetRelPath,
                cancelled = cancelled,
            )
            resolvedStoredByTrackId[rt.id] = stored
            downloadedIds.add(rt.id)
            downloadedCount++
        }
        onProgress(SyncProgress(toDownload.size, toDownload.size, ""))

        // Build final track list with merged ReplayGain metadata and detect tag/RG-only updates
        val localTracks = ArrayList<Track>(manifest.tracks.size)
        val expectedLocations = HashSet<String>(manifest.tracks.size)
        var tagsUpdatedCount = 0

        for (rt in manifest.tracks) {
            val stored = resolvedStoredByTrackId[rt.id] ?: continue
            expectedLocations.add(stored.location)

            val localTagRg = if (rt.replayGain?.hasAnyGain() != true) {
                ReplayGainTagParser.parseLocation(context, stored.location, rt.relativePath)
            } else {
                null
            }
            val overrideRg = if (rt.id in downloadedIds) null else localOverrides[rt.id]
            val mergedRg = rt.replayGain
                ?.mergeWith(localTagRg)
                ?.mergeWith(overrideRg)
                ?: localTagRg?.mergeWith(overrideRg)
                ?: overrideRg

            val nextTrack = Track(
                id = rt.id,
                title = rt.title.ifBlank {
                    rt.relativePath.substringAfterLast('/').substringBeforeLast('.')
                },
                artist = rt.artist,
                album = rt.album,
                relativePath = rt.relativePath,
                localPath = stored.location,
                size = stored.size,
                mtime = rt.mtime,
                durationMs = rt.durationMs,
                replayGain = mergedRg,
            )
            if (rt.id !in downloadedIds) {
                val prev = existingById[rt.id]
                if (prev != null && hasTagsOrReplayGainChanged(prev, nextTrack)) {
                    tagsUpdatedCount++
                }
            }
            localTracks.add(nextTrack)
        }

        // Remove orphaned audio files no longer in server manifest.
        // In user-chosen folders, only delete files previously tracked by BarkBark so personal files (e.g. cover.jpg) stay safe.
        val previouslyTrackedLocations = existingById.values.mapTo(HashSet(existingById.size)) { it.localPath }
        var deletedOrphans = 0
        for (sf in existingFiles) {
            val canDelete = storage.isDefault || sf.location in previouslyTrackedLocations
            if (canDelete && sf.location !in expectedLocations && !sf.relativePath.endsWith(".tmp")) {
                if (storage.delete(sf.location)) deletedOrphans++
            }
        }
        if (deletedOrphans > 0) {
            runCatching { storage.pruneEmptyDirs() }
        }

        val validIds = localTracks.mapTo(HashSet(localTracks.size)) { it.id }
        val filteredPlaylists = manifest.playlists.map { pl ->
            pl.copy(trackIds = pl.trackIds.filter { it in validIds })
        }

        libraryStore.saveLibrary(localTracks, filteredPlaylists, System.currentTimeMillis())

        return SyncResult(
            downloaded = downloadedCount,
            skippedUpToDate = (manifest.tracks.size - toDownload.size - tagsUpdatedCount).coerceAtLeast(0),
            deletedOrphans = deletedOrphans,
            totalTracks = localTracks.size,
            totalPlaylists = filteredPlaylists.size,
            tagsUpdated = tagsUpdatedCount,
        )
    }

    private fun hasTagsOrReplayGainChanged(prev: Track, next: Track): Boolean {
        if (prev.title != next.title ||
            prev.artist != next.artist ||
            prev.album != next.album ||
            prev.durationMs != next.durationMs ||
            prev.relativePath != next.relativePath
        ) {
            return true
        }
        return !replayGainEquals(prev.replayGain, next.replayGain)
    }

    private fun replayGainEquals(a: ReplayGainInfo?, b: ReplayGainInfo?): Boolean {
        if (a === b) return true
        if (a == null || b == null) return false
        return floatApproxEquals(a.trackGainDb, b.trackGainDb) &&
            floatApproxEquals(a.trackPeak, b.trackPeak) &&
            floatApproxEquals(a.albumGainDb, b.albumGainDb) &&
            floatApproxEquals(a.albumPeak, b.albumPeak)
    }

    private fun floatApproxEquals(a: Float?, b: Float?): Boolean {
        if (a == null && b == null) return true
        if (a == null || b == null) return false
        return abs(a - b) < 1e-4f
    }

    private fun downloadTrackToStorage(
        url: String,
        token: String,
        storage: MusicStorageBackend,
        relativePath: String,
        cancelled: () -> Boolean,
    ): StoredFile {
        val conn = open(url, "GET", token)
        try {
            val code = conn.responseCode
            if (code !in 200..299) {
                throw SyncException(errorMessage(code, readStream(conn, code), token))
            }
            return storage.writeFile(relativePath) { output: OutputStream ->
                conn.inputStream.use { input ->
                    val buf = ByteArray(64 * 1024)
                    while (true) {
                        if (cancelled()) {
                            throw SyncException("Sync cancelled.")
                        }
                        val n = input.read(buf)
                        if (n <= 0) break
                        output.write(buf, 0, n)
                    }
                    output.flush()
                }
            }
        } catch (e: Exception) {
            if (e is SyncException) throw e
            throw SyncException("Download failed: ${e.message}", e)
        } finally {
            conn.disconnect()
        }
    }

    private fun getJsonAuto(base: String, endpoint: String, token: String): Pair<ApiMode, JSONObject> {
        val (jarvisCode, jarvisText) = getJsonRaw("$base${ApiMode.JARVIS.prefix}/$endpoint", token)
        if (jarvisCode in 200..299) {
            return ApiMode.JARVIS to parseJsonOrThrow(jarvisText)
        }
        if (jarvisCode != 404) {
            throw SyncException(errorMessage(jarvisCode, jarvisText, token))
        }
        val (legacyCode, legacyText) = getJsonRaw("$base${ApiMode.LEGACY.prefix}/$endpoint", token)
        if (legacyCode in 200..299) {
            return ApiMode.LEGACY to parseJsonOrThrow(legacyText)
        }
        if (legacyCode == 404) {
            val (healthCode, _) = runCatching { getJsonRaw("$base/v1/health", token) }.getOrDefault(0 to "")
            if (healthCode in 200..299) {
                throw SyncException(
                    "Connected to BarkBark Jarvis, but music hosting is unavailable. " +
                        "Update Jarvis or enable File Hosting in Ctrl+Alt+R.",
                )
            }
        }
        throw SyncException(errorMessage(legacyCode, legacyText, token))
    }

    private fun parseJsonOrThrow(text: String): JSONObject = try {
        JSONObject(text)
    } catch (e: Exception) {
        throw SyncException("Server sent an invalid JSON response.", e)
    }

    private fun getJsonRaw(url: String, token: String): Pair<Int, String> {
        val conn = open(url, "GET", token)
        return try {
            val code = conn.responseCode
            code to readStream(conn, code)
        } catch (e: SyncException) {
            throw e
        } catch (e: Exception) {
            throw SyncException("Could not reach PC server: ${e.message}", e)
        } finally {
            conn.disconnect()
        }
    }

    private fun postJsonRaw(url: String, token: String): Pair<Int, String> {
        val conn = open(url, "POST", token)
        return try {
            conn.doOutput = true
            conn.setFixedLengthStreamingMode(0)
            conn.outputStream.close()
            val code = conn.responseCode
            code to readStream(conn, code)
        } catch (e: SyncException) {
            throw e
        } catch (e: Exception) {
            throw SyncException("Could not reach PC server: ${e.message}", e)
        } finally {
            conn.disconnect()
        }
    }

    private fun open(url: String, method: String, token: String): HttpURLConnection {
        val conn = (URL(url).openConnection() as HttpURLConnection).apply {
            requestMethod = method
            connectTimeout = connectTimeoutMs
            readTimeout = readTimeoutMs
            setRequestProperty("User-Agent", "BarkBarkMusicPlayer/Android")
            if (token.isNotBlank()) {
                setRequestProperty("X-Sync-Token", token.trim())
                setRequestProperty("Authorization", "Bearer ${token.trim()}")
            }
        }
        return conn
    }

    private fun readStream(conn: HttpURLConnection, code: Int): String {
        val stream = if (code in 200..299) conn.inputStream else conn.errorStream
        return stream?.bufferedReader()?.use { it.readText() } ?: ""
    }

    private fun extractServerError(body: String): String? =
        runCatching { JSONObject(body).optString("error").trim().ifBlank { null } }.getOrNull()

    private fun errorMessage(code: Int, body: String, token: String): String {
        val serverErr = extractServerError(body)
        return when (code) {
            401, 403 -> if (token.isBlank()) {
                "Authentication failed (HTTP $code). Use the same Tailscale account as BarkBark Jarvis, or set your Sync Token."
            } else {
                "Authentication failed (HTTP $code). Check your Sync Token or Tailscale login."
            }
            404 -> "Endpoint not found (HTTP 404). Check your Server URL."
            503 -> serverErr ?: "Server is temporarily unavailable (HTTP 503)."
            else -> serverErr ?: "Server returned HTTP $code${if (body.isNotBlank()) ": ${body.take(120)}" else ""}"
        }
    }

    companion object {
        fun safeLocalFileName(trackId: String, relativePath: String): String {
            val fileName = relativePath.substringAfterLast('/').substringAfterLast('\\')
            val ext = fileName.substringAfterLast('.', "")
                .takeIf { fileName.contains('.') }
                .orEmpty()
                .lowercase()
                .filter { it.isLetterOrDigit() }
                .take(8)
                .ifBlank { "audio" }
            val cleaned = trackId.filter { it.isLetterOrDigit() || it == '_' || it == '-' }
            val safeId = if (cleaned.isNotEmpty() && cleaned == trackId && cleaned.length <= 32) {
                cleaned
            } else {
                val digest = MessageDigest.getInstance("SHA-256")
                    .digest(trackId.toByteArray(Charsets.UTF_8))
                    .take(6)
                    .joinToString("") { "%02x".format(it) }
                val prefix = cleaned.take(20)
                if (prefix.isNotEmpty()) "${prefix}_$digest" else "trk_$digest"
            }
            return "$safeId.$ext"
        }
    }
}
