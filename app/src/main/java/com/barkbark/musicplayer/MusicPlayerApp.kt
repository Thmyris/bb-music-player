package com.barkbark.musicplayer

import android.app.Application
import com.barkbark.musicplayer.data.LibraryStore
import com.barkbark.musicplayer.data.SettingsStore
import com.barkbark.musicplayer.replaygain.ReplayGainCalculator
import com.barkbark.musicplayer.sync.SyncWorker
import com.barkbark.update.UpdateConfig
import com.barkbark.update.UpdateManager
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

class MusicPlayerApp : Application() {

    lateinit var settingsStore: SettingsStore
        private set

    lateinit var libraryStore: LibraryStore
        private set

    lateinit var updateManager: UpdateManager
        private set

    private val _liveReplayGain = MutableStateFlow(
        ReplayGainCalculator.AppliedGain(1.0f, 0.0f, "Off", false),
    )
    val liveReplayGain: StateFlow<ReplayGainCalculator.AppliedGain> = _liveReplayGain.asStateFlow()

    fun updateLiveReplayGain(applied: ReplayGainCalculator.AppliedGain) {
        _liveReplayGain.value = applied
    }

    override fun onCreate() {
        super.onCreate()
        settingsStore = SettingsStore(this)
        libraryStore = LibraryStore(filesDir)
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
