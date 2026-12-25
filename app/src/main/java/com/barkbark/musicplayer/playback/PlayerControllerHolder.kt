package com.barkbark.musicplayer.playback

import android.content.ComponentName
import android.content.Context
import androidx.media3.common.MediaItem
import androidx.media3.common.Player
import androidx.media3.session.MediaController
import androidx.media3.session.SessionToken
import com.barkbark.musicplayer.MusicPlayerApp
import com.barkbark.musicplayer.model.Track
import com.google.common.util.concurrent.ListenableFuture
import com.google.common.util.concurrent.MoreExecutors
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

/**
 * Manages the UI's [MediaController] binding to [PlaybackService] and publishes reactive [PlaybackUiState].
 */
class PlayerControllerHolder(private val context: Context) {

    private val app = context.applicationContext as MusicPlayerApp
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    private var controllerFuture: ListenableFuture<MediaController>? = null
    private var controller: MediaController? = null
    private var positionJob: Job? = null

    private val _state = MutableStateFlow(PlaybackUiState())
    val state: StateFlow<PlaybackUiState> = _state.asStateFlow()

    private val playerListener = object : Player.Listener {
        override fun onEvents(player: Player, events: Player.Events) {
            refreshState(player)
        }
    }

    fun connect() {
        if (controllerFuture != null) return
        val token = SessionToken(context, ComponentName(context, PlaybackService::class.java))
        val future = MediaController.Builder(context, token).buildAsync()
        controllerFuture = future
        future.addListener(
            {
                val ctrl = try {
                    future.get()
                } catch (_: Exception) {
                    null
                } ?: return@addListener
                controller = ctrl
                ctrl.addListener(playerListener)
                refreshState(ctrl)
                startPositionTicker()
            },
            MoreExecutors.directExecutor(),
        )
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
        val ctrl = controller ?: return
        if (tracks.isEmpty()) return
        app.settingsStore.lastPlaylistId = playlistId
        val items = tracks.map { MediaTreeBuilder.trackToMediaItem(it) }
        ctrl.setMediaItems(items, startIndex.coerceIn(0, items.lastIndex), 0L)
        ctrl.prepare()
        ctrl.play()
    }

    fun togglePlayPause() {
        val ctrl = controller ?: return
        if (ctrl.isPlaying) {
            ctrl.pause()
        } else {
            if (ctrl.mediaItemCount == 0) {
                val snap = app.libraryStore.current
                val plId = app.settingsStore.lastPlaylistId
                val tracks = snap.tracksForPlaylist(plId)
                if (tracks.isNotEmpty()) {
                    val idx = tracks.indexOfFirst { it.id == app.settingsStore.lastTrackId }.coerceAtLeast(0)
                    playTracks(tracks, idx, plId ?: com.barkbark.musicplayer.model.LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID)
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

    fun release() {
        positionJob?.cancel()
        scope.cancel()
        controller?.removeListener(playerListener)
        controllerFuture?.let { MediaController.releaseFuture(it) }
        controllerFuture = null
        controller = null
    }
}
