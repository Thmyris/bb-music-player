package com.barkbark.musicplayer.data

import android.content.Context
import androidx.core.content.edit
import com.barkbark.musicplayer.model.PlayerSettings
import com.barkbark.musicplayer.model.ReplayGainMode
import com.barkbark.musicplayer.model.ReplayGainSettings
import com.barkbark.musicplayer.model.TrackDelaySettings
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * SharedPreferences-backed reactive store for all player, sync, Bluetooth, and ReplayGain settings.
 */
class SettingsStore(context: Context) {

    private val prefs = context.applicationContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    private val _settings = MutableStateFlow(load())
    val settings: StateFlow<PlayerSettings> = _settings.asStateFlow()

    val current: PlayerSettings
        get() = _settings.value

    private fun load(): PlayerSettings = PlayerSettings(
        serverUrl = prefs.getString(KEY_SERVER_URL, "") ?: "",
        syncToken = prefs.getString(KEY_SYNC_TOKEN, "") ?: "",
        autoSyncEnabled = prefs.getBoolean(KEY_AUTO_SYNC, true),
        syncIntervalHours = prefs.getInt(KEY_SYNC_INTERVAL_HOURS, 6).coerceIn(1, 24),
        wifiOnlySync = prefs.getBoolean(KEY_WIFI_ONLY_SYNC, false),
        bluetoothAutoPlay = prefs.getBoolean(KEY_BT_AUTO_PLAY, true),
        bluetoothDeviceFilter = prefs.getString(KEY_BT_DEVICE_FILTER, "") ?: "",
        appVolume = prefs.getFloat(KEY_APP_VOLUME, 1.0f).coerceIn(0f, 1f),
        replayGain = ReplayGainSettings(
            mode = ReplayGainMode.fromName(prefs.getString(KEY_RG_MODE, ReplayGainMode.TRACK.name)),
            preampWithRgDb = prefs.getFloat(KEY_RG_PREAMP_WITH, 0f).coerceIn(-15f, 15f),
            preampWithoutRgDb = prefs.getFloat(KEY_RG_PREAMP_WITHOUT, 0f).coerceIn(-15f, 15f),
            preventClipping = prefs.getBoolean(KEY_RG_PREVENT_CLIPPING, true),
            scanAlbumGain = prefs.getBoolean(KEY_RG_SCAN_ALBUM_GAIN, false),
        ),
        trackDelay = TrackDelaySettings(
            enabled = prefs.getBoolean(KEY_TD_ENABLED, false),
            delaySeconds = prefs.getInt(KEY_TD_DELAY_SEC, 180),
            randomEnabled = prefs.getBoolean(KEY_TD_RANDOM_ENABLED, false),
            randomMinSeconds = prefs.getInt(KEY_TD_RANDOM_MIN, 60),
            randomMaxSeconds = prefs.getInt(KEY_TD_RANDOM_MAX, 180),
        ).normalized(),
        musicFolderUri = prefs.getString(KEY_MUSIC_FOLDER_URI, "") ?: "",
        lastStarPlaylistId = (prefs.getString(KEY_LAST_STAR_PLAYLIST_ID, PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID) ?: "")
            .ifBlank { PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID },
        swipeArtworkToSkip = prefs.getBoolean(KEY_SWIPE_ARTWORK, true),
        scrapeAlbumCovers = prefs.getBoolean(KEY_SCRAPE_COVERS, false),
    )

    fun update(transform: (PlayerSettings) -> PlayerSettings) {
        val raw = transform(_settings.value)
        val td = raw.trackDelay.normalized()
        val next = raw.copy(trackDelay = td)
        _settings.value = next
        prefs.edit {
            putString(KEY_SERVER_URL, next.serverUrl.trim())
            putString(KEY_SYNC_TOKEN, next.syncToken.trim())
            putBoolean(KEY_AUTO_SYNC, next.autoSyncEnabled)
            putInt(KEY_SYNC_INTERVAL_HOURS, next.syncIntervalHours.coerceIn(1, 24))
            putBoolean(KEY_WIFI_ONLY_SYNC, next.wifiOnlySync)
            putBoolean(KEY_BT_AUTO_PLAY, next.bluetoothAutoPlay)
            putString(KEY_BT_DEVICE_FILTER, next.bluetoothDeviceFilter.trim())
            putFloat(KEY_APP_VOLUME, next.appVolume.coerceIn(0f, 1f))
            putString(KEY_RG_MODE, next.replayGain.mode.name)
            putFloat(KEY_RG_PREAMP_WITH, next.replayGain.preampWithRgDb.coerceIn(-15f, 15f))
            putFloat(KEY_RG_PREAMP_WITHOUT, next.replayGain.preampWithoutRgDb.coerceIn(-15f, 15f))
            putBoolean(KEY_RG_PREVENT_CLIPPING, next.replayGain.preventClipping)
            putBoolean(KEY_RG_SCAN_ALBUM_GAIN, next.replayGain.scanAlbumGain)
            putBoolean(KEY_TD_ENABLED, td.enabled)
            putInt(KEY_TD_DELAY_SEC, td.delaySeconds)
            putBoolean(KEY_TD_RANDOM_ENABLED, td.randomEnabled)
            putInt(KEY_TD_RANDOM_MIN, td.randomMinSeconds)
            putInt(KEY_TD_RANDOM_MAX, td.randomMaxSeconds)
            putString(KEY_MUSIC_FOLDER_URI, next.musicFolderUri.trim())
            putString(
                KEY_LAST_STAR_PLAYLIST_ID,
                next.lastStarPlaylistId.trim().ifBlank { PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID },
            )
            putBoolean(KEY_SWIPE_ARTWORK, next.swipeArtworkToSkip)
            putBoolean(KEY_SCRAPE_COVERS, next.scrapeAlbumCovers)
        }
    }

    var lastTrackId: String?
        get() = prefs.getString(KEY_LAST_TRACK_ID, null)
        set(value) = prefs.edit { putString(KEY_LAST_TRACK_ID, value) }

    var lastPlaylistId: String?
        get() = prefs.getString(KEY_LAST_PLAYLIST_ID, null)
        set(value) = prefs.edit { putString(KEY_LAST_PLAYLIST_ID, value) }

    var shuffleEnabled: Boolean
        get() = prefs.getBoolean(KEY_SHUFFLE, false)
        set(value) = prefs.edit { putBoolean(KEY_SHUFFLE, value) }

    var repeatMode: Int
        get() = prefs.getInt(KEY_REPEAT_MODE, 0)
        set(value) = prefs.edit { putInt(KEY_REPEAT_MODE, value) }

    companion object {
        private const val PREFS_NAME = "bb_music_settings"
        private const val KEY_SERVER_URL = "server_url"
        private const val KEY_SYNC_TOKEN = "sync_token"
        private const val KEY_AUTO_SYNC = "auto_sync"
        private const val KEY_SYNC_INTERVAL_HOURS = "sync_interval_hours"
        private const val KEY_WIFI_ONLY_SYNC = "wifi_only_sync"
        private const val KEY_BT_AUTO_PLAY = "bt_auto_play"
        private const val KEY_BT_DEVICE_FILTER = "bt_device_filter"
        private const val KEY_APP_VOLUME = "app_volume"
        private const val KEY_RG_MODE = "rg_mode"
        private const val KEY_RG_PREAMP_WITH = "rg_preamp_with"
        private const val KEY_RG_PREAMP_WITHOUT = "rg_preamp_without"
        private const val KEY_RG_PREVENT_CLIPPING = "rg_prevent_clipping"
        private const val KEY_LAST_TRACK_ID = "last_track_id"
        private const val KEY_LAST_PLAYLIST_ID = "last_playlist_id"
        private const val KEY_SHUFFLE = "shuffle"
        private const val KEY_REPEAT_MODE = "repeat_mode"
        private const val KEY_MUSIC_FOLDER_URI = "music_folder_uri"
        private const val KEY_RG_SCAN_ALBUM_GAIN = "rg_scan_album_gain"
        private const val KEY_LAST_STAR_PLAYLIST_ID = "last_star_playlist_id"
        private const val KEY_TD_ENABLED = "td_enabled"
        private const val KEY_TD_DELAY_SEC = "td_delay_sec"
        private const val KEY_TD_RANDOM_ENABLED = "td_random_enabled"
        private const val KEY_TD_RANDOM_MIN = "td_random_min"
        private const val KEY_TD_RANDOM_MAX = "td_random_max"
        private const val KEY_SWIPE_ARTWORK = "swipe_artwork_to_skip"
        private const val KEY_SCRAPE_COVERS = "scrape_album_covers"
    }
}
