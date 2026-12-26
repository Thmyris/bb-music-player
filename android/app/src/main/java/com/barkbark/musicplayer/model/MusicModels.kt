package com.barkbark.musicplayer.model

import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.max
import kotlin.random.Random

enum class ReplayGainMode(val label: String) {
    OFF("Off"),
    TRACK("Track"),
    ALBUM("Album"),
    AUTO("Auto (Album / Track on shuffle)");

    companion object {
        fun fromName(name: String?): ReplayGainMode =
            entries.firstOrNull { it.name.equals(name, ignoreCase = true) } ?: TRACK
    }
}

data class ReplayGainInfo(
    val trackGainDb: Float? = null,
    val trackPeak: Float? = null,
    val albumGainDb: Float? = null,
    val albumPeak: Float? = null,
    val source: String = "tag",
) {
    fun hasAnyGain(): Boolean = trackGainDb != null || albumGainDb != null

    fun mergeWith(fallback: ReplayGainInfo?): ReplayGainInfo {
        if (fallback == null) return this
        return ReplayGainInfo(
            trackGainDb = trackGainDb ?: fallback.trackGainDb,
            trackPeak = trackPeak ?: fallback.trackPeak,
            albumGainDb = albumGainDb ?: fallback.albumGainDb,
            albumPeak = albumPeak ?: fallback.albumPeak,
            source = if (hasAnyGain()) source else fallback.source,
        )
    }

    fun toJson(): JSONObject = JSONObject().apply {
        trackGainDb?.let { put("track_gain_db", it.toDouble()) }
        trackPeak?.let { put("track_peak", it.toDouble()) }
        albumGainDb?.let { put("album_gain_db", it.toDouble()) }
        albumPeak?.let { put("album_peak", it.toDouble()) }
        put("source", source)
    }

    companion object {
        fun fromJson(obj: JSONObject?): ReplayGainInfo? {
            if (obj == null) return null
            val tg = if (obj.has("track_gain_db") && !obj.isNull("track_gain_db")) obj.optDouble("track_gain_db").toFloat() else null
            val tp = if (obj.has("track_peak") && !obj.isNull("track_peak")) obj.optDouble("track_peak").toFloat() else null
            val ag = if (obj.has("album_gain_db") && !obj.isNull("album_gain_db")) obj.optDouble("album_gain_db").toFloat() else null
            val ap = if (obj.has("album_peak") && !obj.isNull("album_peak")) obj.optDouble("album_peak").toFloat() else null
            if (tg == null && tp == null && ag == null && ap == null) return null
            return ReplayGainInfo(
                trackGainDb = tg,
                trackPeak = tp,
                albumGainDb = ag,
                albumPeak = ap,
                source = obj.optString("source", "manifest"),
            )
        }
    }
}

data class ReplayGainSettings(
    val mode: ReplayGainMode = ReplayGainMode.TRACK,
    val preampWithRgDb: Float = 0f,
    val preampWithoutRgDb: Float = 0f,
    val preventClipping: Boolean = true,
    val scanAlbumGain: Boolean = false,
)

data class TrackDelaySettings(
    val enabled: Boolean = false,
    val delaySeconds: Int = 180,
    val randomEnabled: Boolean = false,
    val randomMinSeconds: Int = 60,
    val randomMaxSeconds: Int = 180,
) {
    fun normalized(): TrackDelaySettings {
        val d = clampSeconds(delaySeconds)
        var mn = clampSeconds(randomMinSeconds)
        var mx = clampSeconds(randomMaxSeconds)
        if (mn > mx) {
            val tmp = mn
            mn = mx
            mx = tmp
        }
        return copy(
            delaySeconds = d,
            randomMinSeconds = mn,
            randomMaxSeconds = mx,
        )
    }

    fun pickDelaySeconds(rng: Random = Random.Default): Int {
        val n = normalized()
        if (!n.enabled) return 0
        if (!n.randomEnabled) return n.delaySeconds
        if (n.randomMaxSeconds <= n.randomMinSeconds) return n.randomMinSeconds
        return rng.nextInt(n.randomMinSeconds, n.randomMaxSeconds + 1)
    }

    fun summary(): String {
        val n = normalized()
        return when {
            !n.enabled -> "Off"
            n.randomEnabled -> "Random ${formatSeconds(n.randomMinSeconds)} \u2013 ${formatSeconds(n.randomMaxSeconds)}"
            else -> "${formatSeconds(n.delaySeconds)} between tracks"
        }
    }

    fun shortLabel(): String {
        val n = normalized()
        return when {
            !n.enabled -> "Delay: Off"
            n.randomEnabled -> "Delay: ${formatSeconds(n.randomMinSeconds)}\u2013${formatSeconds(n.randomMaxSeconds)}"
            else -> "Delay: ${formatSeconds(n.delaySeconds)}"
        }
    }

    companion object {
        const val MAX_SECONDS = 3600
        val PRESET_SECONDS = listOf(15, 180, 600, 900)

        fun clampSeconds(value: Int): Int = value.coerceIn(0, MAX_SECONDS)

        fun formatSeconds(seconds: Int): String {
            val s = max(0, seconds)
            if (s < 60) return "${s}s"
            val m = s / 60
            val rest = s % 60
            return if (rest > 0) "${m}m ${rest}s" else "${m}m"
        }

        fun formatCountdown(remainingSeconds: Int): String {
            val s = max(0, remainingSeconds)
            val h = s / 3600
            val m = (s % 3600) / 60
            val sec = s % 60
            return if (h > 0) "%d:%02d:%02d".format(h, m, sec) else "%d:%02d".format(m, sec)
        }
    }
}

data class TrackDelayState(
    val active: Boolean = false,
    val remainingSeconds: Int = 0,
    val totalSeconds: Int = 0,
)

data class PlayerSettings(
    val serverUrl: String = "",
    val syncToken: String = "",
    val autoSyncEnabled: Boolean = true,
    val syncIntervalHours: Int = 6,
    val wifiOnlySync: Boolean = false,
    val bluetoothAutoPlay: Boolean = true,
    val bluetoothDeviceFilter: String = "",
    val appVolume: Float = 1.0f,
    val replayGain: ReplayGainSettings = ReplayGainSettings(),
    val trackDelay: TrackDelaySettings = TrackDelaySettings(),
    val musicFolderUri: String = "",
    val lastStarPlaylistId: String = DEFAULT_FAVS_PLAYLIST_ID,
    val swipeArtworkToSkip: Boolean = true,
    val scrapeAlbumCovers: Boolean = false,
) {
    companion object {
        const val DEFAULT_FAVS_PLAYLIST_ID = "user_favs"
        const val DEFAULT_FAVS_PLAYLIST_NAME = "Favorites"
    }
}

data class Track(
    val id: String,
    val title: String,
    val artist: String,
    val album: String,
    val relativePath: String,
    val localPath: String,
    val size: Long,
    val mtime: Double,
    val durationMs: Long = 0L,
    val replayGain: ReplayGainInfo? = null,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("title", title)
        put("artist", artist)
        put("album", album)
        put("relative_path", relativePath)
        put("local_path", localPath)
        put("size", size)
        put("mtime", mtime)
        put("duration_ms", durationMs)
        replayGain?.let { put("replaygain", it.toJson()) }
    }

    companion object {
        fun fromJson(obj: JSONObject): Track = Track(
            id = obj.getString("id"),
            title = obj.optString("title", ""),
            artist = obj.optString("artist", ""),
            album = obj.optString("album", ""),
            relativePath = obj.optString("relative_path", ""),
            localPath = obj.optString("local_path", ""),
            size = obj.optLong("size", 0L),
            mtime = obj.optDouble("mtime", 0.0),
            durationMs = obj.optLong("duration_ms", 0L),
            replayGain = ReplayGainInfo.fromJson(obj.optJSONObject("replaygain")),
        )
    }
}

data class Playlist(
    val id: String,
    val name: String,
    val trackIds: List<String>,
    val isUserPlaylist: Boolean = false,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("id", id)
        put("name", name)
        put("track_ids", JSONArray(trackIds))
        if (isUserPlaylist) put("is_user", true)
    }

    companion object {
        fun fromJson(obj: JSONObject, forceUser: Boolean = false): Playlist {
            val arr = obj.optJSONArray("track_ids") ?: JSONArray()
            val ids = List(arr.length()) { arr.getString(it) }
            return Playlist(
                id = obj.getString("id"),
                name = obj.optString("name", "Playlist"),
                trackIds = ids,
                isUserPlaylist = forceUser || obj.optBoolean("is_user", false),
            )
        }
    }
}

data class LibrarySnapshot(
    val tracks: List<Track> = emptyList(),
    val playlists: List<Playlist> = emptyList(),
    val userPlaylists: List<Playlist> = emptyList(),
    val lastSyncEpochMs: Long = 0L,
) {
    val trackById: Map<String, Track> = tracks.associateBy { it.id }

    val starredTrackIds: Set<String> = buildSet {
        for (pl in userPlaylists) {
            for (tid in pl.trackIds) {
                if (tid in trackById) add(tid)
            }
        }
    }

    val allPlaylists: List<Playlist> = userPlaylists.map { pl ->
        pl.copy(trackIds = pl.trackIds.filter { it in trackById })
    } + playlists

    fun isTrackStarred(trackId: String): Boolean = trackId in starredTrackIds

    fun userPlaylistIdsContaining(trackId: String): Set<String> =
        userPlaylists.filter { trackId in it.trackIds }.mapTo(LinkedHashSet()) { it.id }

    fun tracksForPlaylist(playlistId: String?): List<Track> {
        if (playlistId == null || playlistId == ALL_TRACKS_PLAYLIST_ID) return tracks
        if (playlistId == STARRED_TRACKS_PLAYLIST_ID) {
            return tracks.filter { it.id in starredTrackIds }
        }
        val userPl = userPlaylists.firstOrNull { it.id == playlistId }
        if (userPl != null) {
            return userPl.trackIds.mapNotNull { trackById[it] }
        }
        val pl = playlists.firstOrNull { it.id == playlistId } ?: return tracks
        return pl.trackIds.mapNotNull { trackById[it] }
    }

    companion object {
        const val ALL_TRACKS_PLAYLIST_ID = "__all__"
        const val STARRED_TRACKS_PLAYLIST_ID = "__starred__"
    }
}
