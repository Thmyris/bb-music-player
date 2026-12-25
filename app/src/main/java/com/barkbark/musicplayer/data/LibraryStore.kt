package com.barkbark.musicplayer.data

import com.barkbark.musicplayer.model.LibrarySnapshot
import com.barkbark.musicplayer.model.Playlist
import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.Track
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * Pure-JVM JSON-backed local music library & ReplayGain override store.
 * Persists synced tracks, playlists, and locally scanned ReplayGain values atomically.
 */
class LibraryStore(
    private val rootDir: File,
    private val storageProvider: (() -> MusicStorageBackend)? = null,
) {

    val musicDir: File = File(rootDir, "music")
    private val libraryFile = File(rootDir, "library.json")
    private val rgOverridesFile = File(rootDir, "rg_overrides.json")
    private val lock = Any()

    private val _library = MutableStateFlow(LibrarySnapshot())
    val library: StateFlow<LibrarySnapshot> = _library.asStateFlow()

    val current: LibrarySnapshot
        get() = _library.value

    init {
        rootDir.mkdirs()
        musicDir.mkdirs()
        reload()
    }

    fun reload() {
        synchronized(lock) {
            val overrides = loadRgOverridesLocked()
            val snapshot = loadLibraryLocked(overrides)
            _library.value = snapshot
        }
    }

    fun saveLibrary(tracks: List<Track>, playlists: List<Playlist>, syncEpochMs: Long) {
        synchronized(lock) {
            val overrides = loadRgOverridesLocked()
            val merged = tracks.map { track ->
                val overrideRg = overrides[track.id]
                val effectiveRg = when {
                    track.replayGain?.hasAnyGain() == true -> track.replayGain.mergeWith(overrideRg)
                    overrideRg != null -> overrideRg.mergeWith(track.replayGain)
                    else -> track.replayGain
                }
                track.copy(replayGain = effectiveRg)
            }
            val snap = LibrarySnapshot(merged, playlists, syncEpochMs)
            writeLibraryLocked(snap)
            _library.value = snap
        }
    }

    fun saveReplayGainOverrides(scanned: Map<String, ReplayGainInfo>) {
        if (scanned.isEmpty()) return
        synchronized(lock) {
            val overrides = loadRgOverridesLocked().toMutableMap()
            overrides.putAll(scanned)
            writeRgOverridesLocked(overrides)

            val cur = _library.value
            val updatedTracks = cur.tracks.map { t ->
                val rg = scanned[t.id] ?: return@map t
                t.copy(replayGain = rg)
            }
            val snap = cur.copy(tracks = updatedTracks)
            writeLibraryLocked(snap)
            _library.value = snap
        }
    }

    fun getReplayGainOverrides(): Map<String, ReplayGainInfo> = synchronized(lock) {
        loadRgOverridesLocked()
    }

    private fun loadLibraryLocked(overrides: Map<String, ReplayGainInfo>): LibrarySnapshot {
        if (!libraryFile.isFile) return LibrarySnapshot()
        return try {
            val obj = JSONObject(libraryFile.readText())
            val tracksArr = obj.optJSONArray("tracks") ?: JSONArray()
            val parsedTracks = ArrayList<Track>(tracksArr.length())
            var hasContentUris = false
            for (i in 0 until tracksArr.length()) {
                val t = Track.fromJson(tracksArr.getJSONObject(i))
                if (t.localPath.startsWith("content://")) hasContentUris = true
                parsedTracks.add(t)
            }
            val backend = if (hasContentUris) runCatching { storageProvider?.invoke() }.getOrNull() else null
            val knownSafLocations = if (backend != null) {
                runCatching { backend.listAllFiles().mapTo(HashSet()) { it.location } }.getOrNull()
            } else {
                null
            }
            val tracks = ArrayList<Track>(parsedTracks.size)
            for (t in parsedTracks) {
                val exists = if (t.localPath.startsWith("content://")) {
                    when {
                        knownSafLocations != null && t.localPath in knownSafLocations -> true
                        backend != null -> runCatching { backend.exists(t.localPath) }.getOrDefault(false)
                        else -> true
                    }
                } else {
                    File(t.localPath).isFile
                }
                if (exists) {
                    val mergedRg = t.replayGain?.mergeWith(overrides[t.id]) ?: overrides[t.id]
                    tracks.add(t.copy(replayGain = mergedRg))
                }
            }
            val validIds = tracks.mapTo(HashSet(tracks.size)) { it.id }
            val plArr = obj.optJSONArray("playlists") ?: JSONArray()
            val playlists = ArrayList<Playlist>(plArr.length())
            for (i in 0 until plArr.length()) {
                val pl = Playlist.fromJson(plArr.getJSONObject(i))
                playlists.add(pl.copy(trackIds = pl.trackIds.filter { it in validIds }))
            }
            LibrarySnapshot(
                tracks = tracks,
                playlists = playlists,
                lastSyncEpochMs = obj.optLong("last_sync_epoch_ms", 0L),
            )
        } catch (_: Exception) {
            LibrarySnapshot()
        }
    }

    private fun writeLibraryLocked(snapshot: LibrarySnapshot) {
        val obj = JSONObject().apply {
            put("last_sync_epoch_ms", snapshot.lastSyncEpochMs)
            put("tracks", JSONArray().apply { snapshot.tracks.forEach { put(it.toJson()) } })
            put("playlists", JSONArray().apply { snapshot.playlists.forEach { put(it.toJson()) } })
        }
        writeAtomically(libraryFile, obj.toString(2))
    }

    private fun loadRgOverridesLocked(): Map<String, ReplayGainInfo> {
        if (!rgOverridesFile.isFile) return emptyMap()
        return try {
            val obj = JSONObject(rgOverridesFile.readText())
            val map = LinkedHashMap<String, ReplayGainInfo>()
            val keys = obj.keys()
            while (keys.hasNext()) {
                val k = keys.next()
                ReplayGainInfo.fromJson(obj.optJSONObject(k))?.let { map[k] = it }
            }
            map
        } catch (_: Exception) {
            emptyMap()
        }
    }

    private fun writeRgOverridesLocked(map: Map<String, ReplayGainInfo>) {
        val obj = JSONObject()
        for ((k, v) in map) {
            obj.put(k, v.toJson())
        }
        writeAtomically(rgOverridesFile, obj.toString(2))
    }

    private fun writeAtomically(target: File, content: String) {
        target.parentFile?.mkdirs()
        val tmp = File(target.parentFile, "${target.name}.tmp")
        tmp.writeText(content)
        if (!tmp.renameTo(target)) {
            target.writeText(content)
            tmp.delete()
        }
    }
}
