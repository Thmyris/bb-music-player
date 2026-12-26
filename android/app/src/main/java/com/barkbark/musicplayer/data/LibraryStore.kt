package com.barkbark.musicplayer.data

import com.barkbark.musicplayer.model.LibrarySnapshot
import com.barkbark.musicplayer.model.PlayerSettings
import com.barkbark.musicplayer.model.Playlist
import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.Track
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.util.UUID

/**
 * Pure-JVM JSON-backed local music library, user playlists, and ReplayGain override store.
 * Persists synced tracks, playlists, starred/user playlists, and locally scanned ReplayGain values atomically.
 */
class LibraryStore(
    val rootDir: File,
    private val storageProvider: (() -> MusicStorageBackend)? = null,
) {

    val musicDir: File = File(rootDir, "music")
    private val libraryFile = File(rootDir, "library.json")
    private val rgOverridesFile = File(rootDir, "rg_overrides.json")
    private val userPlaylistsFile = File(rootDir, "user_playlists.json")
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
            val userPlaylists = loadUserPlaylistsLocked()
            val snapshot = loadLibraryLocked(overrides, userPlaylists)
            _library.value = snapshot
        }
    }

    fun saveLibrary(tracks: List<Track>, playlists: List<Playlist>, syncEpochMs: Long) {
        synchronized(lock) {
            val overrides = loadRgOverridesLocked()
            val userPlaylists = loadUserPlaylistsLocked()
            val merged = tracks.map { track ->
                val overrideRg = overrides[track.id]
                val effectiveRg = when {
                    track.replayGain?.hasAnyGain() == true -> track.replayGain.mergeWith(overrideRg)
                    overrideRg != null -> overrideRg.mergeWith(track.replayGain)
                    else -> track.replayGain
                }
                track.copy(replayGain = effectiveRg)
            }
            val snap = LibrarySnapshot(
                tracks = merged,
                playlists = playlists,
                userPlaylists = userPlaylists,
                lastSyncEpochMs = syncEpochMs,
            )
            writeLibraryLocked(snap)
            _library.value = snap
        }
    }

    data class StarToggleResult(
        val added: Boolean,
        val playlist: Playlist,
    )

    /**
     * Toggles [trackId] starred state like YouTube's Save button:
     * - If [trackId] is not starred in any user playlist, adds it to [preferredPlaylistId]
     *   (falling back to the first user playlist / Favorites).
     * - If [trackId] is already starred in one or more user playlists, removes it from them so
     *   tapping a lit star unstars the track cleanly.
     */
    fun toggleQuickStar(trackId: String, preferredPlaylistId: String?): StarToggleResult {
        synchronized(lock) {
            val list = loadUserPlaylistsLocked().toMutableList()
            val currentlyStarred = list.any { trackId in it.trackIds }
            if (currentlyStarred) {
                var primaryRemoved: Playlist? = null
                for (i in list.indices) {
                    val pl = list[i]
                    if (trackId in pl.trackIds) {
                        val updated = pl.copy(trackIds = pl.trackIds.filterNot { it == trackId })
                        list[i] = updated
                        if (primaryRemoved == null || pl.id == preferredPlaylistId) {
                            primaryRemoved = updated
                        }
                    }
                }
                saveUserPlaylistsLocked(list)
                return StarToggleResult(added = false, playlist = primaryRemoved ?: list.first())
            } else {
                val targetIdx = list.indexOfFirst { it.id == preferredPlaylistId }
                    .takeIf { it >= 0 } ?: 0
                val target = list[targetIdx]
                val updated = target.copy(trackIds = target.trackIds + trackId)
                list[targetIdx] = updated
                saveUserPlaylistsLocked(list)
                return StarToggleResult(added = true, playlist = updated)
            }
        }
    }

    /** Adds or removes [trackId] in a specific user playlist (from the long-press playlist picker). */
    fun setTrackInUserPlaylist(trackId: String, playlistId: String, include: Boolean): Playlist? {
        synchronized(lock) {
            val list = loadUserPlaylistsLocked().toMutableList()
            val idx = list.indexOfFirst { it.id == playlistId }
            if (idx < 0) return null
            val pl = list[idx]
            val nextIds = if (include) {
                if (trackId in pl.trackIds) pl.trackIds else pl.trackIds + trackId
            } else {
                pl.trackIds.filterNot { it == trackId }
            }
            val updated = pl.copy(trackIds = nextIds)
            list[idx] = updated
            saveUserPlaylistsLocked(list)
            return updated
        }
    }

    /** Creates a new user playlist (optionally pre-adding [initialTrackId]) and returns it. */
    fun createUserPlaylist(rawName: String, initialTrackId: String? = null): Playlist {
        val cleanName = rawName.trim().ifBlank { "Playlist" }
        synchronized(lock) {
            val list = loadUserPlaylistsLocked().toMutableList()
            val existing = list.firstOrNull { it.name.equals(cleanName, ignoreCase = true) }
            if (existing != null) {
                if (initialTrackId != null && initialTrackId !in existing.trackIds) {
                    val idx = list.indexOf(existing)
                    val updated = existing.copy(trackIds = existing.trackIds + initialTrackId)
                    list[idx] = updated
                    saveUserPlaylistsLocked(list)
                    return updated
                }
                return existing
            }
            val id = "user_${UUID.randomUUID().toString().replace("-", "").take(10)}"
            val created = Playlist(
                id = id,
                name = cleanName,
                trackIds = if (initialTrackId != null) listOf(initialTrackId) else emptyList(),
                isUserPlaylist = true,
            )
            list.add(created)
            saveUserPlaylistsLocked(list)
            return created
        }
    }

    /** Renames an existing user playlist (including renaming "Favorites"). */
    fun renameUserPlaylist(playlistId: String, newRawName: String): Playlist? {
        val cleanName = newRawName.trim()
        if (cleanName.isEmpty()) return null
        synchronized(lock) {
            val list = loadUserPlaylistsLocked().toMutableList()
            val idx = list.indexOfFirst { it.id == playlistId }
            if (idx < 0) return null
            val updated = list[idx].copy(name = cleanName)
            list[idx] = updated
            saveUserPlaylistsLocked(list)
            return updated
        }
    }

    /** Deletes a user playlist (if the last playlist is deleted, resets to an empty Favorites playlist). */
    fun deleteUserPlaylist(playlistId: String) {
        synchronized(lock) {
            val list = loadUserPlaylistsLocked().filterNot { it.id == playlistId }.toMutableList()
            if (list.isEmpty()) {
                list.add(defaultFavoritesPlaylist())
            }
            saveUserPlaylistsLocked(list)
        }
    }

    /** Removes [trackId] from the local library index, playlists, user playlists, and RG overrides. */
    fun removeTrack(trackId: String): Track? {
        synchronized(lock) {
            val cur = _library.value
            val target = cur.trackById[trackId] ?: return null
            val remainingTracks = cur.tracks.filterNot { it.id == trackId }
            val remainingPlaylists = cur.playlists.map { pl ->
                pl.copy(trackIds = pl.trackIds.filterNot { it == trackId })
            }
            val userPlaylists = loadUserPlaylistsLocked().map { pl ->
                pl.copy(trackIds = pl.trackIds.filterNot { it == trackId })
            }
            val arr = JSONArray().apply {
                userPlaylists.forEach { put(it.copy(isUserPlaylist = true).toJson()) }
            }
            writeAtomically(userPlaylistsFile, arr.toString(2))

            val overrides = loadRgOverridesLocked().toMutableMap()
            if (overrides.remove(trackId) != null) {
                writeRgOverridesLocked(overrides)
            }

            val snap = LibrarySnapshot(
                tracks = remainingTracks,
                playlists = remainingPlaylists,
                userPlaylists = userPlaylists,
                lastSyncEpochMs = cur.lastSyncEpochMs,
            )
            writeLibraryLocked(snap)
            _library.value = snap
            return target
        }
    }

    fun saveReplayGainOverrides(scanned: Map<String, ReplayGainInfo>) {
        if (scanned.isEmpty()) return
        synchronized(lock) {
            val overrides = loadRgOverridesLocked().toMutableMap()
            for ((trackId, incoming) in scanned) {
                val prev = overrides[trackId]
                overrides[trackId] = incoming.mergeWith(prev)
            }
            writeRgOverridesLocked(overrides)

            val cur = _library.value
            val updatedTracks = cur.tracks.map { t ->
                val rg = scanned[t.id] ?: return@map t
                t.copy(replayGain = rg.mergeWith(t.replayGain))
            }
            val snap = cur.copy(tracks = updatedTracks)
            writeLibraryLocked(snap)
            _library.value = snap
        }
    }

    fun getReplayGainOverrides(): Map<String, ReplayGainInfo> = synchronized(lock) {
        loadRgOverridesLocked()
    }

    private fun defaultFavoritesPlaylist(): Playlist = Playlist(
        id = PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID,
        name = PlayerSettings.DEFAULT_FAVS_PLAYLIST_NAME,
        trackIds = emptyList(),
        isUserPlaylist = true,
    )

    private fun loadUserPlaylistsLocked(): List<Playlist> {
        if (!userPlaylistsFile.isFile) return listOf(defaultFavoritesPlaylist())
        return try {
            val arr = JSONArray(userPlaylistsFile.readText())
            val list = ArrayList<Playlist>(arr.length())
            for (i in 0 until arr.length()) {
                list.add(Playlist.fromJson(arr.getJSONObject(i), forceUser = true))
            }
            if (list.isEmpty()) listOf(defaultFavoritesPlaylist()) else list
        } catch (_: Exception) {
            listOf(defaultFavoritesPlaylist())
        }
    }

    private fun saveUserPlaylistsLocked(playlists: List<Playlist>) {
        val arr = JSONArray().apply {
            playlists.forEach { put(it.copy(isUserPlaylist = true).toJson()) }
        }
        writeAtomically(userPlaylistsFile, arr.toString(2))
        _library.value = _library.value.copy(userPlaylists = playlists)
    }

    private fun loadLibraryLocked(
        overrides: Map<String, ReplayGainInfo>,
        userPlaylists: List<Playlist>,
    ): LibrarySnapshot {
        if (!libraryFile.isFile) return LibrarySnapshot(userPlaylists = userPlaylists)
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
                userPlaylists = userPlaylists,
                lastSyncEpochMs = obj.optLong("last_sync_epoch_ms", 0L),
            )
        } catch (_: Exception) {
            LibrarySnapshot(userPlaylists = userPlaylists)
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
