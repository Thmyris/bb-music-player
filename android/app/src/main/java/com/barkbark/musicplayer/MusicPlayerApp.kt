package com.barkbark.musicplayer

import android.app.Application
import com.barkbark.musicplayer.covers.CoverArtStore
import com.barkbark.musicplayer.data.LibraryStore
import com.barkbark.musicplayer.data.MusicFolderManager
import com.barkbark.musicplayer.data.MusicStorageBackend
import com.barkbark.musicplayer.data.SettingsStore
import com.barkbark.musicplayer.model.TrackDelayState
import com.barkbark.musicplayer.replaygain.ReplayGainCalculator
import com.barkbark.musicplayer.sync.SyncWorker
import com.barkbark.update.UpdateConfig
import com.barkbark.update.UpdateManager
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex

class MusicPlayerApp : Application() {

    lateinit var settingsStore: SettingsStore
        private set

    lateinit var libraryStore: LibraryStore
        private set

    lateinit var coverArtStore: CoverArtStore
        private set

    lateinit var updateManager: UpdateManager
        private set

    /** Coordinates manual sync, background WorkManager sync, and music folder choose/move operations. */
    val storageMutex = Mutex()

    private val _liveReplayGain = MutableStateFlow(
        ReplayGainCalculator.AppliedGain(1.0f, 0.0f, "Off", false),
    )
    val liveReplayGain: StateFlow<ReplayGainCalculator.AppliedGain> = _liveReplayGain.asStateFlow()

    fun updateLiveReplayGain(applied: ReplayGainCalculator.AppliedGain) {
        _liveReplayGain.value = applied
    }

    private val _liveTrackDelay = MutableStateFlow(TrackDelayState())
    val liveTrackDelay: StateFlow<TrackDelayState> = _liveTrackDelay.asStateFlow()

    @Volatile
    var onCancelTrackDelay: (() -> Unit)? = null

    @Volatile
    var onPlayNowTrackDelay: (() -> Unit)? = null

    fun updateLiveTrackDelay(state: TrackDelayState) {
        _liveTrackDelay.value = state
    }

    fun currentMusicStorage(): MusicStorageBackend =
        MusicFolderManager.backendFor(this, settingsStore.current.musicFolderUri)

    fun defaultMusicStorage(): MusicStorageBackend =
        MusicFolderManager.backendFor(this, "")

    override fun onCreate() {
        super.onCreate()
        settingsStore = SettingsStore(this)
        libraryStore = LibraryStore(filesDir) { currentMusicStorage() }
        coverArtStore = CoverArtStore(filesDir)
        runCatching {
            MusicFolderManager.recoverInterruptedMove(
                context = this,
                settingsStore = settingsStore,
                libraryStore = libraryStore,
            )
        }
        updateManager = UpdateManager(
            context = this,
            config = UpdateConfig(
                name = "BarkBark Music Player",
                repo = "Thmyris/bb-music-player",
                short = "BBMusicPlayer",
            ),
        )
        SyncWorker.schedule(this, settingsStore.current)
    }
}
