package com.barkbark.musicplayer.playback

import android.content.ComponentName
import android.content.Context
import androidx.core.content.ContextCompat
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import com.barkbark.musicplayer.MusicPlayerApp
import com.barkbark.musicplayer.model.LibrarySnapshot
import com.barkbark.musicplayer.model.Track
import com.google.common.util.concurrent.ListenableFuture
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

data class PlaybackUiState(
    val connected: Boolean = false,
    val currentTrackId: String? = null,
    val title: String = "",
    val artist: String = "",
    val album: String = "",
    val isPlaying: Boolean = false,
    val positionMs: Long = 0L,
    val durationMs: Long = 0L,
    val shuffleEnabled: Boolean = false,
    val repeatMode: Int = Player.REPEAT_MODE_OFF,
    val queueSize: Int = 0,
    val currentIndex: Int = -1,
)

data class PlaybackResumeSnapshot(
    val trackId: String?,
    val positionMs: Long,
    val wasPlaying: Boolean,
    val playlistId: String?,
)

/**
 * Manages the UI's [MediaController] binding to [PlaybackService] and publishes reactive [PlaybackUiState].
 */
class PlayerControllerHolder(private val context: Context) {

    private val app = context.applicationContext as MusicPlayerApp
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    private var controllerFuture: ListenableFuture<MediaController>? = null
    private var controller: MediaController? = null
    private var positionJob: Job? = null
    private var pendingAction: ((MediaController) -> Unit)? = null

    private val _state = MutableStateFlow(PlaybackUiState())
    val state: StateFlow<PlaybackUiState> = _state.asStateFlow()

    private val playerListener = object : Player.Listener {
        override fun onEvents(player: Player, events: Player.Events) {
            refreshState(player)
        }
    }

    private val controllerListener = object : MediaController.Listener {
        override fun onDisconnected(controller: MediaController) {
            if (this@PlayerControllerHolder.controller === controller) {
                positionJob?.cancel()
                this@PlayerControllerHolder.controller = null
                this@PlayerControllerHolder.controllerFuture = null
                _state.value = _state.value.copy(connected = false, isPlaying = false)
            }
        }
    }

    fun connect() {
        if (controllerFuture != null) return
        val token = SessionToken(context, ComponentName(context, PlaybackService::class.java))
        val future = MediaController.Builder(context, token)
            .setListener(controllerListener)
            .buildAsync()
        controllerFuture = future
        future.addListener(
            {
                if (controllerFuture !== future) {
                    MediaController.releaseFuture(future)
                    return@addListener
                }
                val ctrl = try {
                    future.get()
                } catch (_: Exception) {
                    controllerFuture = null
                    null
                } ?: return@addListener
                controller = ctrl
                ctrl.addListener(playerListener)
                refreshState(ctrl)
                startPositionTicker()
                val action = pendingAction
                pendingAction = null
                action?.invoke(ctrl)
            },
            ContextCompat.getMainExecutor(context),
        )
    }

    fun ensureConnected() {
        val ctrl = controller
        if (ctrl != null && !ctrl.isConnected) {
            positionJob?.cancel()
            controllerFuture?.let { MediaController.releaseFuture(it) }
            controllerFuture = null
            controller = null
        }
        if (controllerFuture == null) {
            connect()
        }
    }

    private fun startPositionTicker() {
        positionJob?.cancel()
        positionJob = scope.launch {
            while (isActive) {
                val ctrl = controller
                if (ctrl != null && ctrl.isPlaying) {
                    _state.value = _state.value.copy(
                        positionMs = ctrl.currentPosition.coerceAtLeast(0L),
                        durationMs = ctrl.duration.coerceAtLeast(0L),
                    )
                }
                delay(400L)
            }
        }
    }

    private fun refreshState(player: Player) {
        val item: MediaItem? = player.currentMediaItem
        val meta = item?.mediaMetadata
        _state.value = PlaybackUiState(
            connected = true,
            currentTrackId = item?.mediaId,
            title = meta?.title?.toString() ?: "",
            artist = meta?.artist?.toString() ?: "",
            album = meta?.albumTitle?.toString() ?: "",
            isPlaying = player.isPlaying,
            positionMs = player.currentPosition.coerceAtLeast(0L),
            durationMs = player.duration.coerceAtLeast(0L),
            shuffleEnabled = player.shuffleModeEnabled,
            repeatMode = player.repeatMode,
            queueSize = player.mediaItemCount,
            currentIndex = player.currentMediaItemIndex,
        )
    }

    fun playTracks(tracks: List<Track>, startIndex: Int, playlistId: String) {
        if (tracks.isEmpty()) return
        app.settingsStore.lastPlaylistId = playlistId
        val items = tracks.map { MediaTreeBuilder.trackToMediaItem(it) }
        val safeIndex = startIndex.coerceIn(0, items.lastIndex)
        val runOnController: (MediaController) -> Unit = { ctrl ->
            ctrl.setMediaItems(items, safeIndex, 0L)
            ctrl.prepare()
            ctrl.play()
        }
        val ctrl = controller?.takeIf { it.isConnected }
        if (ctrl != null) {
            runOnController(ctrl)
        } else {
            pendingAction = runOnController
            ensureConnected()
        }
    }

    fun togglePlayPause() {
        val ctrl = controller?.takeIf { it.isConnected }
        if (ctrl == null) {
            pendingAction = { togglePlayPause() }
            ensureConnected()
            return
        }
        if (ctrl.isPlaying) {
            ctrl.pause()
        } else {
            if (ctrl.mediaItemCount == 0) {
                val snap = app.libraryStore.current
                val plId = app.settingsStore.lastPlaylistId
                val tracks = snap.tracksForPlaylist(plId)
                if (tracks.isNotEmpty()) {
                    val idx = tracks.indexOfFirst { it.id == app.settingsStore.lastTrackId }.coerceAtLeast(0)
                    playTracks(tracks, idx, plId ?: LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID)
                    return
                }
            }
            ctrl.play()
        }
    }

    fun skipNext() {
        controller?.seekToNextMediaItem()
    }

    fun skipPrevious() {
        controller?.seekToPrevious()
    }

    fun seekTo(positionMs: Long) {
        controller?.seekTo(positionMs.coerceAtLeast(0L))
        controller?.let { refreshState(it) }
    }

    fun toggleShuffle() {
        val ctrl = controller ?: return
        ctrl.shuffleModeEnabled = !ctrl.shuffleModeEnabled
    }

    fun cycleRepeatMode() {
        val ctrl = controller ?: return
        ctrl.repeatMode = when (ctrl.repeatMode) {
            Player.REPEAT_MODE_OFF -> Player.REPEAT_MODE_ALL
            Player.REPEAT_MODE_ALL -> Player.REPEAT_MODE_ONE
            else -> Player.REPEAT_MODE_OFF
        }
    }

    /** Removes a deleted track from the active ExoPlayer queue (advancing to the next track or stopping cleanly). */
    fun removeTrackFromQueue(trackId: String) {
        val ctrl = controller?.takeIf { it.isConnected } ?: return
        for (i in (ctrl.mediaItemCount - 1) downTo 0) {
            if (ctrl.getMediaItemAt(i).mediaId == trackId) {
                ctrl.removeMediaItem(i)
            }
        }
        refreshState(ctrl)
    }

    /** Pauses playback and snapshots current track/position before a music folder move or switch. */
    fun pauseForFolderChange(): PlaybackResumeSnapshot {
        val ctrl = controller?.takeIf { it.isConnected }
        val snap = PlaybackResumeSnapshot(
            trackId = ctrl?.currentMediaItem?.mediaId ?: app.settingsStore.lastTrackId,
            positionMs = ctrl?.currentPosition?.coerceAtLeast(0L) ?: 0L,
            wasPlaying = ctrl?.isPlaying == true,
            playlistId = app.settingsStore.lastPlaylistId,
        )
        ctrl?.pause()
        return snap
    }

    /** Rebinds active queue items to their new URIs after moving or switching the music folder. */
    fun reloadAfterFolderChange(resume: PlaybackResumeSnapshot) {
        val ctrl = controller?.takeIf { it.isConnected } ?: return
        val library = app.libraryStore.current
        if (library.tracks.isEmpty()) {
            ctrl.clearMediaItems()
            refreshState(ctrl)
            return
        }
        val tracks = library.tracksForPlaylist(resume.playlistId).ifEmpty { library.tracks }
        val targetIdx = resume.trackId?.let { id -> tracks.indexOfFirst { it.id == id } } ?: -1
        if (targetIdx >= 0) {
            val items = tracks.map { MediaTreeBuilder.trackToMediaItem(it) }
            ctrl.setMediaItems(items, targetIdx, resume.positionMs)
            ctrl.prepare()
            if (resume.wasPlaying) {
                ctrl.play()
            }
        } else if (ctrl.mediaItemCount > 0) {
            ctrl.clearMediaItems()
        }
        refreshState(ctrl)
    }

    fun release() {
        pendingAction = null
        positionJob?.cancel()
        scope.cancel()
        controller?.removeListener(playerListener)
        controllerFuture?.let { MediaController.releaseFuture(it) }
        controllerFuture = null
        controller = null
    }
}
