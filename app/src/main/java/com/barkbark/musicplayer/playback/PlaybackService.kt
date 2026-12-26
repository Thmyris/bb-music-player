package com.barkbark.musicplayer.playback

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.os.SystemClock
import androidx.annotation.OptIn
import androidx.core.app.NotificationCompat
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.audio.DefaultAudioSink
import androidx.media3.session.DefaultMediaNotificationProvider
import androidx.media3.session.LibraryResult
import androidx.media3.session.MediaLibraryService
import androidx.media3.session.MediaSession
import com.barkbark.musicplayer.MainActivity
import com.barkbark.musicplayer.MusicPlayerApp
import com.barkbark.musicplayer.R
import com.barkbark.musicplayer.model.LibrarySnapshot
import com.barkbark.musicplayer.model.TrackDelayState
import com.barkbark.musicplayer.replaygain.ReplayGainAudioProcessor
import com.barkbark.musicplayer.replaygain.ReplayGainCalculator
import com.google.common.collect.ImmutableList
import com.google.common.util.concurrent.Futures
import com.google.common.util.concurrent.ListenableFuture
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlin.math.ceil

/**
 * Background playback service powering:
 * - ExoPlayer with real-time [ReplayGainAudioProcessor] and independent in-app volume slider
 * - Android MediaStyle notification + lockscreen controls
 * - Android Auto browse & playback via [MediaLibrarySession]
 * - Bluetooth auto-play trigger via [ACTION_AUTOPLAY_BLUETOOTH]
 */
@OptIn(UnstableApi::class)
class PlaybackService : MediaLibraryService() {

    private lateinit var app: MusicPlayerApp
    private lateinit var player: ExoPlayer
    private lateinit var replayGainProcessor: ReplayGainAudioProcessor
    private var mediaLibrarySession: MediaLibrarySession? = null
    private val serviceScope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var trackDelayJob: Job? = null

    override fun onCreate() {
        super.onCreate()
        app = application as MusicPlayerApp
        replayGainProcessor = ReplayGainAudioProcessor()

        val renderersFactory = object : DefaultRenderersFactory(this) {
            override fun buildAudioSink(
                context: Context,
                enableFloatOutput: Boolean,
                enableAudioTrackPlaybackParams: Boolean,
            ): AudioSink = DefaultAudioSink.Builder(context)
                .setEnableFloatOutput(enableFloatOutput)
                .setEnableAudioTrackPlaybackParams(enableAudioTrackPlaybackParams)
                .setAudioProcessors(arrayOf(replayGainProcessor))
                .build()
        }

        val audioAttributes = AudioAttributes.Builder()
            .setUsage(C.USAGE_MEDIA)
            .setContentType(C.AUDIO_CONTENT_TYPE_MUSIC)
            .build()

        player = ExoPlayer.Builder(this, renderersFactory)
            .setAudioAttributes(audioAttributes, /* handleAudioFocus= */ true)
            .setHandleAudioBecomingNoisy(true)
            .setWakeMode(C.WAKE_MODE_LOCAL)
            .build()

        // Restore saved playback preferences
        val settings = app.settingsStore.current
        player.volume = ReplayGainCalculator.perceptualVolume(settings.appVolume)
        player.shuffleModeEnabled = app.settingsStore.shuffleEnabled
        player.repeatMode = app.settingsStore.repeatMode.coerceIn(
            Player.REPEAT_MODE_OFF,
            Player.REPEAT_MODE_ALL,
        )
        player.pauseAtEndOfMediaItems = settings.trackDelay.enabled

        app.onCancelTrackDelay = { cancelTrackDelay() }
        app.onPlayNowTrackDelay = { playPendingTrackNow() }

        player.addListener(object : Player.Listener {
            override fun onMediaItemTransition(mediaItem: MediaItem?, reason: Int) {
                mediaItem?.mediaId?.takeIf { it.isNotBlank() }?.let {
                    app.settingsStore.lastTrackId = it
                }
                if (reason == Player.MEDIA_ITEM_TRANSITION_REASON_SEEK ||
                    reason == Player.MEDIA_ITEM_TRANSITION_REASON_PLAYLIST_CHANGED
                ) {
                    cancelTrackDelay()
                }
                applyReplayGainForCurrentTrack()
            }

            override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
                if (playWhenReady) {
                    cancelTrackDelay()
                } else if (reason == Player.PLAY_WHEN_READY_CHANGE_REASON_END_OF_MEDIA_ITEM) {
                    handleEndOfMediaItemPause()
                }
            }

            override fun onShuffleModeEnabledChanged(shuffleModeEnabled: Boolean) {
                app.settingsStore.shuffleEnabled = shuffleModeEnabled
                applyReplayGainForCurrentTrack()
            }

            override fun onRepeatModeChanged(repeatMode: Int) {
                app.settingsStore.repeatMode = repeatMode
            }
        })

        // Configure standard Android MediaStyle notification with custom icon & tap-to-open
        val notificationProvider = DefaultMediaNotificationProvider.Builder(this)
            .setChannelId(CHANNEL_ID)
            .setChannelName(R.string.app_name)
            .build()
            .apply {
                setSmallIcon(R.drawable.ic_notification)
            }
        setMediaNotificationProvider(notificationProvider)

        val openAppIntent = PendingIntent.getActivity(
            this,
            0,
            Intent(this, MainActivity::class.java).apply {
                flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )

        mediaLibrarySession = MediaLibrarySession.Builder(this, player, LibraryCallback())
            .setSessionActivity(openAppIntent)
            .build()

        // Reactively apply settings changes (volume slider, ReplayGain, and pause-after-track)
        serviceScope.launch {
            app.settingsStore.settings.collect { next ->
                player.volume = ReplayGainCalculator.perceptualVolume(next.appVolume)
                player.pauseAtEndOfMediaItems = next.trackDelay.enabled
                if (!next.trackDelay.enabled && trackDelayJob?.isActive == true) {
                    cancelTrackDelay()
                }
                applyReplayGainForCurrentTrack()
            }
        }

        // Reactively notify Android Auto & update RG whenever library syncs or scans finish
        serviceScope.launch {
            app.libraryStore.library.collect {
                applyReplayGainForCurrentTrack()
                mediaLibrarySession?.notifyChildrenChanged(MediaTreeBuilder.ROOT_ID, 3, null)
                mediaLibrarySession?.notifyChildrenChanged(MediaTreeBuilder.NODE_ALL_TRACKS, it.tracks.size, null)
                mediaLibrarySession?.notifyChildrenChanged(MediaTreeBuilder.NODE_STARRED_TRACKS, it.starredTrackIds.size, null)
                mediaLibrarySession?.notifyChildrenChanged(MediaTreeBuilder.NODE_PLAYLISTS, it.allPlaylists.size, null)
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val result = super.onStartCommand(intent, flags, startId)
        if (intent?.action == ACTION_AUTOPLAY_BLUETOOTH) {
            handleBluetoothAutoPlay()
        }
        return result
    }

    private fun handleBluetoothAutoPlay() {
        val snapshot = app.libraryStore.current
        if (snapshot.tracks.isEmpty()) {
            // Satisfy Android's 5-second startForegroundService contract before stopping when library is empty.
            val nm = getSystemService(NotificationManager::class.java)
            nm?.createNotificationChannel(
                NotificationChannel(CHANNEL_ID, getString(R.string.app_name), NotificationManager.IMPORTANCE_LOW),
            )
            val fallback = NotificationCompat.Builder(this, CHANNEL_ID)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(getString(R.string.app_name))
                .setOngoing(false)
                .build()
            runCatching {
                startForeground(FALLBACK_NOTIFICATION_ID, fallback)
                stopForeground(STOP_FOREGROUND_REMOVE)
            }
            if (!player.playWhenReady && player.mediaItemCount == 0) {
                stopSelf()
            }
            return
        }

        if (player.mediaItemCount == 0) {
            val playlistId = app.settingsStore.lastPlaylistId ?: LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID
            val tracks = snapshot.tracksForPlaylist(playlistId).ifEmpty { snapshot.tracks }
            val items = tracks.map { MediaTreeBuilder.trackToMediaItem(it) }
            val lastId = app.settingsStore.lastTrackId
            val startIndex = tracks.indexOfFirst { it.id == lastId }.coerceAtLeast(0)
            player.setMediaItems(items, startIndex, 0L)
            player.prepare()
        }
        applyReplayGainForCurrentTrack()
        player.play()
    }

    private fun applyReplayGainForCurrentTrack() {
        val trackId = player.currentMediaItem?.mediaId
        val track = trackId?.let { app.libraryStore.current.trackById[it] }
        val rgSettings = app.settingsStore.current.replayGain
        val applied = ReplayGainCalculator.compute(
            info = track?.replayGain,
            settings = rgSettings,
            shuffleEnabled = player.shuffleModeEnabled,
        )
        replayGainProcessor.setLinearMultiplier(applied.linearMultiplier)
        app.updateLiveReplayGain(applied)
    }

    override fun onGetSession(controllerInfo: MediaSession.ControllerInfo): MediaLibrarySession? =
        mediaLibrarySession

    override fun onTaskRemoved(rootIntent: Intent?) {
        if (!player.playWhenReady || player.mediaItemCount == 0 || player.playbackState == Player.STATE_ENDED) {
            stopSelf()
        }
    }

    private fun handleEndOfMediaItemPause() {
        val td = app.settingsStore.current.trackDelay
        if (!td.enabled || player.currentMediaItem == null || player.playbackState == Player.STATE_ENDED) {
            cancelTrackDelay()
            return
        }
        val waitSec = td.pickDelaySeconds()
        if (waitSec <= 0) {
            cancelTrackDelay()
            player.play()
            return
        }
        trackDelayJob?.cancel()
        val endMs = SystemClock.elapsedRealtime() + waitSec * 1000L
        app.updateLiveTrackDelay(TrackDelayState(active = true, remainingSeconds = waitSec, totalSeconds = waitSec))
        trackDelayJob = serviceScope.launch {
            while (isActive) {
                val remMs = endMs - SystemClock.elapsedRealtime()
                if (remMs <= 0L) {
                    app.updateLiveTrackDelay(TrackDelayState())
                    trackDelayJob = null
                    player.play()
                    return@launch
                }
                val remSec = ceil(remMs / 1000.0).toInt().coerceAtLeast(1)
                app.updateLiveTrackDelay(
                    TrackDelayState(active = true, remainingSeconds = remSec, totalSeconds = waitSec),
                )
                delay(250L)
            }
        }
    }

    private fun cancelTrackDelay() {
        trackDelayJob?.cancel()
        trackDelayJob = null
        if (app.liveTrackDelay.value.active) {
            app.updateLiveTrackDelay(TrackDelayState())
        }
    }

    private fun playPendingTrackNow() {
        if (trackDelayJob?.isActive != true) return
        cancelTrackDelay()
        if (player.currentMediaItem != null) {
            player.play()
        }
    }

    override fun onDestroy() {
        cancelTrackDelay()
        app.onCancelTrackDelay = null
        app.onPlayNowTrackDelay = null
        serviceScope.cancel()
        mediaLibrarySession?.release()
        mediaLibrarySession = null
        if (::player.isInitialized) {
            player.release()
        }
        super.onDestroy()
    }

    private inner class LibraryCallback : MediaLibrarySession.Callback {

        override fun onGetLibraryRoot(
            session: MediaLibrarySession,
            browser: MediaSession.ControllerInfo,
            params: LibraryParams?,
        ): ListenableFuture<LibraryResult<MediaItem>> =
            Futures.immediateFuture(LibraryResult.ofItem(MediaTreeBuilder.rootItem(), params))

        override fun onGetChildren(
            session: MediaLibrarySession,
            browser: MediaSession.ControllerInfo,
            parentId: String,
            page: Int,
            pageSize: Int,
            params: LibraryParams?,
        ): ListenableFuture<LibraryResult<ImmutableList<MediaItem>>> {
            val all = MediaTreeBuilder.getChildren(parentId, app.libraryStore.current)
            val slice = when {
                page < 0 || pageSize <= 0 -> all
                pageSize == Int.MAX_VALUE -> if (page == 0) all else emptyList()
                else -> {
                    val from = (page.toLong() * pageSize.toLong()).coerceIn(0L, all.size.toLong()).toInt()
                    val to = ((page.toLong() + 1L) * pageSize.toLong()).coerceIn(from.toLong(), all.size.toLong()).toInt()
                    all.subList(from, to)
                }
            }
            return Futures.immediateFuture(LibraryResult.ofItemList(ImmutableList.copyOf(slice), params))
        }

        override fun onGetItem(
            session: MediaLibrarySession,
            browser: MediaSession.ControllerInfo,
            mediaId: String,
        ): ListenableFuture<LibraryResult<MediaItem>> {
            val item = MediaTreeBuilder.getItem(mediaId, app.libraryStore.current)
            return if (item != null) {
                Futures.immediateFuture(LibraryResult.ofItem(item, null))
            } else {
                Futures.immediateFuture(LibraryResult.ofError(LibraryResult.RESULT_ERROR_BAD_VALUE))
            }
        }

        override fun onAddMediaItems(
            mediaSession: MediaSession,
            controller: MediaSession.ControllerInfo,
            mediaItems: MutableList<MediaItem>,
        ): ListenableFuture<MutableList<MediaItem>> {
            val snap = app.libraryStore.current
            val resolved = mediaItems.map { item ->
                if (item.localConfiguration != null) {
                    item
                } else {
                    snap.trackById[item.mediaId]?.let { MediaTreeBuilder.trackToMediaItem(it) } ?: item
                }
            }.toMutableList()
            return Futures.immediateFuture(resolved)
        }

        override fun onSetMediaItems(
            mediaSession: MediaSession,
            controller: MediaSession.ControllerInfo,
            mediaItems: MutableList<MediaItem>,
            startIndex: Int,
            startPositionMs: Long,
        ): ListenableFuture<MediaSession.MediaItemsWithStartPosition> {
            val snap = app.libraryStore.current
            // When Android Auto taps a single track from browse tree, expand to full queue so Next/Prev work.
            if (mediaItems.size == 1 && mediaItems[0].localConfiguration == null) {
                val tappedId = mediaItems[0].mediaId
                val matchingPlaylist = snap.allPlaylists.firstOrNull { tappedId in it.trackIds }
                val queueTracks = if (matchingPlaylist != null) {
                    app.settingsStore.lastPlaylistId = matchingPlaylist.id
                    snap.tracksForPlaylist(matchingPlaylist.id)
                } else {
                    app.settingsStore.lastPlaylistId = LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID
                    snap.tracks
                }
                val idx = queueTracks.indexOfFirst { it.id == tappedId }
                if (idx >= 0) {
                    val items = queueTracks.map { MediaTreeBuilder.trackToMediaItem(it) }
                    return Futures.immediateFuture(
                        MediaSession.MediaItemsWithStartPosition(items, idx, startPositionMs),
                    )
                }
            }
            val resolved = mediaItems.map { item ->
                if (item.localConfiguration != null) {
                    item
                } else {
                    snap.trackById[item.mediaId]?.let { MediaTreeBuilder.trackToMediaItem(it) } ?: item
                }
            }
            return Futures.immediateFuture(
                MediaSession.MediaItemsWithStartPosition(resolved, startIndex.coerceAtLeast(0), startPositionMs),
            )
        }
    }

    companion object {
        const val CHANNEL_ID = "bb_music_playback"
        const val ACTION_AUTOPLAY_BLUETOOTH = "com.barkbark.musicplayer.ACTION_AUTOPLAY_BLUETOOTH"
        private const val FALLBACK_NOTIFICATION_ID = 2002
    }
}
