package com.barkbark.musicplayer.ui

import android.Manifest
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.widget.Toast
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.detectHorizontalDragGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.NavigationBar
import androidx.compose.material3.NavigationBarItem
import androidx.compose.material3.NavigationBarItemDefaults
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.media3.common.Player
import com.barkbark.musicplayer.MusicPlayerApp
import com.barkbark.musicplayer.covers.CoverArtStore
import com.barkbark.musicplayer.data.MusicFolderManager
import com.barkbark.musicplayer.model.LibrarySnapshot
import com.barkbark.musicplayer.model.PlayerSettings
import com.barkbark.musicplayer.model.Playlist
import com.barkbark.musicplayer.model.ReplayGainMode
import com.barkbark.musicplayer.model.Track
import com.barkbark.musicplayer.model.TrackDelaySettings
import com.barkbark.musicplayer.model.TrackDelayState
import com.barkbark.musicplayer.playback.PlaybackUiState
import com.barkbark.musicplayer.playback.PlayerControllerHolder
import com.barkbark.musicplayer.replaygain.AndroidReplayGainScanner
import com.barkbark.musicplayer.replaygain.ReplayGainCalculator
import com.barkbark.musicplayer.sync.SyncClient
import com.barkbark.musicplayer.sync.SyncWorker
import com.barkbark.musicplayer.ui.theme.BarkBarkColors
import com.barkbark.update.GitHubTokenSection
import com.barkbark.update.UpdateDialogs
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToInt

private enum class Tab(val label: String) {
    PLAYER("Player"),
    LIBRARY("Library"),
    SETTINGS("Settings"),
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun BarkBarkMusicRoot(
    app: MusicPlayerApp,
    controller: PlayerControllerHolder,
    onRequestBluetoothPermission: () -> Unit,
    onPickMusicFolder: ((Uri?) -> Unit) -> Unit,
) {
    val context = LocalContext.current
    val settings by app.settingsStore.settings.collectAsStateWithLifecycle()
    val library by app.libraryStore.library.collectAsStateWithLifecycle()
    val playback by controller.state.collectAsStateWithLifecycle()
    val liveRg by app.liveReplayGain.collectAsStateWithLifecycle()
    val liveDelay by app.liveTrackDelay.collectAsStateWithLifecycle()
    val coverRevision by app.coverArtStore.revision.collectAsStateWithLifecycle()

    var selectedTab by remember { mutableIntStateOf(0) }
    var selectedPlaylistId by remember { mutableStateOf(LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID) }
    var pickerTrackId by remember { mutableStateOf<String?>(null) }
    var renamingPlaylist by remember { mutableStateOf<Playlist?>(null) }
    var creatingPlaylistForTrackId by remember { mutableStateOf<String?>(null) }
    var showCreatePlaylistDialog by remember { mutableStateOf(false) }
    var showDelayDialog by remember { mutableStateOf(false) }

    LaunchedEffect(library) {
        val validSpecial = selectedPlaylistId == LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID ||
            selectedPlaylistId == LibrarySnapshot.STARRED_TRACKS_PLAYLIST_ID
        if (!validSpecial && library.allPlaylists.none { it.id == selectedPlaylistId }) {
            selectedPlaylistId = LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID
        }
    }

    val scope = rememberCoroutineScope()
    var syncBusy by remember { mutableStateOf(false) }
    var syncStatus by remember { mutableStateOf<String?>(null) }
    var syncFraction by remember { mutableFloatStateOf(0f) }

    var scanJob by remember { mutableStateOf<Job?>(null) }
    var scanStatus by remember { mutableStateOf<String?>(null) }
    var scanFraction by remember { mutableFloatStateOf(0f) }

    var coverJob by remember { mutableStateOf<Job?>(null) }
    var coverStatus by remember { mutableStateOf<String?>(null) }
    var coverFraction by remember { mutableFloatStateOf(0f) }

    var folderBusy by remember { mutableStateOf(false) }
    var folderStatus by remember { mutableStateOf<String?>(null) }
    var folderFraction by remember { mutableFloatStateOf(-1f) }

    var pendingDeleteTrackId by remember { mutableStateOf<String?>(null) }
    var deleteBusy by remember { mutableStateOf(false) }
    var deleteStatus by remember { mutableStateOf<String?>(null) }
    var showChangeFolderDialog by remember { mutableStateOf(false) }

    fun confirmDeleteTrackOnJarvis(track: Track) {
        if (deleteBusy || syncBusy || folderBusy) return
        val cfg = app.settingsStore.current
        if (cfg.serverUrl.isBlank()) {
            val msg = "Set your BarkBark Jarvis Tailscale address in Settings first."
            deleteStatus = msg
            Toast.makeText(context, msg, Toast.LENGTH_SHORT).show()
            pendingDeleteTrackId = null
            return
        }
        deleteBusy = true
        deleteStatus = "Asking Jarvis to delete '${track.title}' from PC music folder\u2026"
        scope.launch {
            try {
                val remoteMsg = app.storageMutex.withLock {
                    withContext(Dispatchers.IO) {
                        val msg = SyncClient().deleteRemoteTrack(
                            serverUrl = cfg.serverUrl,
                            token = cfg.syncToken,
                            trackId = track.id,
                        )
                        // Also remove local synced copy & index so the phone matches immediately
                        val removed = app.libraryStore.removeTrack(track.id) ?: track
                        runCatching { app.currentMusicStorage().delete(removed.localPath) }
                        msg
                    }
                }
                controller.removeTrackFromQueue(track.id)
                pendingDeleteTrackId = null
                deleteStatus = remoteMsg
                Toast.makeText(context, remoteMsg, Toast.LENGTH_SHORT).show()
            } catch (e: Exception) {
                val err = "Jarvis delete failed: ${e.message}"
                deleteStatus = err
                Toast.makeText(context, err, Toast.LENGTH_LONG).show()
            } finally {
                deleteBusy = false
            }
        }
    }

    fun handleQuickStarTap(trackId: String) {
        val preferredId = app.settingsStore.current.lastStarPlaylistId
        val res = app.libraryStore.toggleQuickStar(trackId, preferredId)
        if (res.added) {
            app.settingsStore.update { it.copy(lastStarPlaylistId = res.playlist.id) }
            Toast.makeText(
                context,
                "Added to ${res.playlist.name} (hold star to pick playlist)",
                Toast.LENGTH_SHORT,
            ).show()
        } else {
            Toast.makeText(context, "Removed from ${res.playlist.name}", Toast.LENGTH_SHORT).show()
        }
    }

    fun runSync() {
        if (syncBusy || folderBusy) return
        val cfg = app.settingsStore.current
        if (cfg.serverUrl.isBlank()) {
            syncStatus = "Set your PC Tailscale Server URL in Settings first."
            return
        }
        syncBusy = true
        syncFraction = 0f
        syncStatus = "Connecting to PC server\u2026"
        scope.launch {
            try {
                val res = app.storageMutex.withLock {
                    withContext(Dispatchers.IO) {
                        SyncClient().syncNow(
                            serverUrl = cfg.serverUrl,
                            token = cfg.syncToken,
                            libraryStore = app.libraryStore,
                            storage = app.currentMusicStorage(),
                            context = app,
                            onProgress = { p ->
                                val frac = if (p.totalToDownload > 0) {
                                    p.completedFiles.toFloat() / p.totalToDownload
                                } else 1f
                                val msg = if (p.currentFileName.isNotBlank()) {
                                    "Downloading ${p.completedFiles + 1}/${p.totalToDownload}: ${p.currentFileName}"
                                } else {
                                    "Finishing sync\u2026"
                                }
                                scope.launch(Dispatchers.Main.immediate) {
                                    syncFraction = frac
                                    syncStatus = msg
                                }
                            },
                        )
                    }
                }
                val destLabel = app.currentMusicStorage().displayPath
                val summaryParts = buildList {
                    add("${res.downloaded} new")
                    if (res.tagsUpdated > 0) add("${res.tagsUpdated} tags updated")
                    add("${res.skippedUpToDate} up to date")
                }.joinToString(", ")
                syncStatus = "Synced ${res.totalTracks} tracks ($summaryParts) \u2192 $destLabel"
            } catch (e: Exception) {
                syncStatus = "Sync failed: ${e.message}"
            } finally {
                syncBusy = false
            }
        }
    }

    fun runDeviceReplayGainScan(forceRescan: Boolean) {
        if (scanJob?.isActive == true || folderBusy) return
        val tracks = app.libraryStore.current.tracks
        if (tracks.isEmpty()) {
            scanStatus = "No synced tracks to scan."
            return
        }
        val albumScan = app.settingsStore.current.replayGain.scanAlbumGain
        val modeLabel = if (albumScan) "Track + Album" else "Track"
        scanFraction = 0f
        scanStatus = "Scanning ReplayGain ($modeLabel)\u2026"
        scanJob = scope.launch {
            try {
                val scanned = AndroidReplayGainScanner.scanTracks(
                    tracks = tracks,
                    forceRescan = forceRescan,
                    scanAlbumGain = albumScan,
                    context = app,
                    onProgress = { p ->
                        val frac = if (p.total > 0) p.completed.toFloat() / p.total else 1f
                        val msg = if (p.currentTrackTitle.isNotBlank()) {
                            "Scanning ${p.completed + 1}/${p.total}: ${p.currentTrackTitle}"
                        } else {
                            "Saving ReplayGain results\u2026"
                        }
                        scope.launch(Dispatchers.Main.immediate) {
                            scanFraction = frac
                            scanStatus = msg
                        }
                    },
                )
                withContext(Dispatchers.IO) {
                    app.libraryStore.saveReplayGainOverrides(scanned)
                }
                scanStatus = if (scanned.isEmpty()) {
                    "All tracks already have $modeLabel ReplayGain."
                } else {
                    "Scanned $modeLabel ReplayGain for ${scanned.size} track(s)."
                }
            } catch (_: CancellationException) {
                scanStatus = "Scan cancelled."
            } catch (e: Exception) {
                scanStatus = "Scan stopped: ${e.message ?: "error"}"
            } finally {
                scanJob = null
            }
        }
    }

    fun runCoverScrape(forceRescan: Boolean) {
        if (coverJob?.isActive == true || folderBusy) return
        val tracks = app.libraryStore.current.tracks
        if (tracks.isEmpty()) {
            coverStatus = "No synced tracks to fetch covers for."
            return
        }
        coverFraction = 0f
        coverStatus = "Searching for album covers\u2026"
        coverJob = scope.launch {
            try {
                val res = withContext(Dispatchers.IO) {
                    app.coverArtStore.scrapeLibrary(
                        context = app,
                        tracks = tracks,
                        forceRescan = forceRescan,
                        onProgress = { p ->
                            val frac = if (p.total > 0) p.completed.toFloat() / p.total else 1f
                            val msg = if (p.currentLabel.isNotBlank()) {
                                "Fetching ${p.completed + 1}/${p.total}: ${p.currentLabel}"
                            } else {
                                "Finishing\u2026"
                            }
                            scope.launch(Dispatchers.Main.immediate) {
                                coverFraction = frac
                                coverStatus = msg
                            }
                        },
                    )
                }
                val parts = buildList {
                    add("${res.fetched} fetched")
                    if (res.skippedCached > 0) add("${res.skippedCached} cached")
                    if (res.skippedEmbedded > 0) add("${res.skippedEmbedded} embedded")
                    if (res.notFound > 0) add("${res.notFound} not found")
                }.joinToString(", ")
                coverStatus = "Done: $parts."
            } catch (_: CancellationException) {
                coverStatus = "Cover fetch cancelled."
            } catch (e: Exception) {
                coverStatus = "Cover fetch stopped: ${e.message ?: "error"}"
            } finally {
                coverJob = null
            }
        }
    }

    fun runClearCoverCache() {
        if (coverJob?.isActive == true) return
        scope.launch {
            val stats = withContext(Dispatchers.IO) { app.coverArtStore.clearCache() }
            coverStatus = if (stats.fileCount > 0) {
                "Cleared ${stats.fileCount} cached cover(s) (${formatBytes(stats.totalBytes)})."
            } else {
                "Cover cache is already empty."
            }
        }
    }

    fun runChooseMusicFolder(targetUriString: String) {
        if (folderBusy || syncBusy || scanJob?.isActive == true) return
        val trimmed = targetUriString.trim()
        if (trimmed == app.settingsStore.current.musicFolderUri.trim()) {
            folderStatus = "Already using this folder."
            return
        }
        val resume = controller.pauseForFolderChange()
        folderBusy = true
        folderFraction = -1f
        folderStatus = "Loading music folder\u2026"
        scope.launch {
            try {
                val res = app.storageMutex.withLock {
                    withContext(Dispatchers.IO) {
                        val backend = MusicFolderManager.backendFor(app, trimmed)
                        val chosen = MusicFolderManager.chooseFolder(
                            newBackend = backend,
                            libraryStore = app.libraryStore,
                            context = app,
                        )
                        app.settingsStore.update { it.copy(musicFolderUri = trimmed) }
                        chosen
                    }
                }
                controller.reloadAfterFolderChange(resume)
                folderStatus = "Music folder set to ${res.displayPath} (${res.trackCount} track(s))."
            } catch (e: Exception) {
                controller.reloadAfterFolderChange(resume)
                folderStatus = "Could not switch folder: ${e.message}"
            } finally {
                folderBusy = false
            }
        }
    }

    fun runMoveMusicFolder(targetUriString: String) {
        if (folderBusy || syncBusy || scanJob?.isActive == true) return
        val trimmed = targetUriString.trim()
        val prevUri = app.settingsStore.current.musicFolderUri.trim()
        if (trimmed == prevUri) {
            folderStatus = "Music folder is already at that location."
            return
        }
        val resume = controller.pauseForFolderChange()
        folderBusy = true
        folderFraction = 0f
        folderStatus = "Preparing to move music\u2026"
        scope.launch {
            try {
                val res = app.storageMutex.withLock {
                    withContext(Dispatchers.IO) {
                        val srcBackend = app.currentMusicStorage()
                        val dstBackend = MusicFolderManager.backendFor(app, trimmed)
                        MusicFolderManager.moveMusicFolder(
                            sourceBackend = srcBackend,
                            destBackend = dstBackend,
                            libraryStore = app.libraryStore,
                            context = app,
                            sourceUri = prevUri,
                            destUri = trimmed,
                            settingsStore = app.settingsStore,
                            onProgress = { p ->
                                val frac = if (p.totalFiles > 0) p.completedFiles.toFloat() / p.totalFiles else 1f
                                val msg = if (p.currentFileName.isNotBlank()) {
                                    "Moving ${p.completedFiles + 1}/${p.totalFiles}: ${p.currentFileName}"
                                } else {
                                    "Finishing move\u2026"
                                }
                                scope.launch(Dispatchers.Main.immediate) {
                                    folderFraction = frac
                                    folderStatus = msg
                                }
                            },
                        )
                    }
                }
                controller.reloadAfterFolderChange(resume)
                val count = res.movedTracks + res.movedExtraFiles
                folderStatus = if (count > 0) {
                    "Moved $count file(s) (${formatBytes(res.totalBytesMoved)}) to ${res.displayPath}."
                } else {
                    "Music folder moved to ${res.displayPath}."
                }
            } catch (e: Exception) {
                controller.reloadAfterFolderChange(resume)
                folderStatus = e.message ?: "Move failed (kept current music folder)."
            } finally {
                folderBusy = false
            }
        }
    }

    UpdateDialogs(app.updateManager)

    // Long-press Star -> YouTube-style "Save track to..." playlist picker dialog
    val activePickerTrack = pickerTrackId?.let { library.trackById[it] }
    if (activePickerTrack != null) {
        StarPlaylistPickerDialog(
            track = activePickerTrack,
            userPlaylists = library.userPlaylists,
            lastUsedPlaylistId = settings.lastStarPlaylistId,
            onTogglePlaylist = { pl, checked ->
                app.libraryStore.setTrackInUserPlaylist(activePickerTrack.id, pl.id, checked)
                if (checked) {
                    app.settingsStore.update { it.copy(lastStarPlaylistId = pl.id) }
                }
            },
            onRenamePlaylist = { pl -> renamingPlaylist = pl },
            onNewPlaylist = {
                creatingPlaylistForTrackId = activePickerTrack.id
                showCreatePlaylistDialog = true
            },
            onDismiss = { pickerTrackId = null },
        )
    }

    if (showCreatePlaylistDialog) {
        PlaylistNameDialog(
            title = "New Playlist",
            initialName = "",
            confirmLabel = "Create",
            onConfirm = { newName ->
                val created = app.libraryStore.createUserPlaylist(newName, creatingPlaylistForTrackId)
                app.settingsStore.update { it.copy(lastStarPlaylistId = created.id) }
                showCreatePlaylistDialog = false
                creatingPlaylistForTrackId = null
            },
            onDismiss = {
                showCreatePlaylistDialog = false
                creatingPlaylistForTrackId = null
            },
        )
    }

    val targetRename = renamingPlaylist
    if (targetRename != null) {
        PlaylistNameDialog(
            title = "Rename Playlist",
            initialName = targetRename.name,
            confirmLabel = "Save",
            allowDelete = library.userPlaylists.size > 1,
            onDelete = {
                app.libraryStore.deleteUserPlaylist(targetRename.id)
                if (settings.lastStarPlaylistId == targetRename.id) {
                    val fallbackId = app.libraryStore.current.userPlaylists.firstOrNull()?.id
                        ?: PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID
                    app.settingsStore.update { it.copy(lastStarPlaylistId = fallbackId) }
                }
                renamingPlaylist = null
            },
            onConfirm = { newName ->
                app.libraryStore.renameUserPlaylist(targetRename.id, newName)
                renamingPlaylist = null
            },
            onDismiss = { renamingPlaylist = null },
        )
    }

    val targetDeleteTrack = pendingDeleteTrackId?.let { library.trackById[it] }
    if (targetDeleteTrack != null) {
        JarvisDeleteConfirmDialog(
            track = targetDeleteTrack,
            busy = deleteBusy,
            onConfirmYes = { confirmDeleteTrackOnJarvis(targetDeleteTrack) },
            onDismissNo = {
                if (!deleteBusy) pendingDeleteTrackId = null
            },
        )
    }

    if (showDelayDialog) {
        TrackDelayDialog(
            settings = settings.trackDelay,
            liveDelay = liveDelay,
            onUpdate = { next -> app.settingsStore.update { it.copy(trackDelay = next) } },
            onPlayNow = { app.onPlayNowTrackDelay?.invoke() ?: controller.togglePlayPause() },
            onCancelWait = { app.onCancelTrackDelay?.invoke() },
            onDismiss = { showDelayDialog = false },
        )
    }

    if (showChangeFolderDialog) {
        val currentBackend = MusicFolderManager.backendFor(context, settings.musicFolderUri)
        val defaultBackend = MusicFolderManager.backendFor(context, "")
        ChangeMusicFolderDialog(
            currentDisplayPath = currentBackend.displayPath,
            isUsingPrivateStorage = currentBackend.isDefault,
            privateStoragePath = defaultBackend.rootIdentifier.removePrefix("file:"),
            trackCount = library.tracks.size,
            onMoveToPickedFolder = {
                showChangeFolderDialog = false
                onPickMusicFolder { uri ->
                    if (uri != null) runMoveMusicFolder(uri.toString())
                }
            },
            onSwitchToPickedFolder = {
                showChangeFolderDialog = false
                onPickMusicFolder { uri ->
                    if (uri != null) runChooseMusicFolder(uri.toString())
                }
            },
            onMoveToPrivateStorage = {
                showChangeFolderDialog = false
                runMoveMusicFolder("")
            },
            onSwitchToPrivateStorage = {
                showChangeFolderDialog = false
                runChooseMusicFolder("")
            },
            onDismiss = { showChangeFolderDialog = false },
        )
    }

    Scaffold(
        containerColor = BarkBarkColors.Background,
        topBar = {
            TopAppBar(
                title = {
                    Text(
                        text = "BarkBark Music Player",
                        color = BarkBarkColors.TextHeading,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                },
                colors = TopAppBarDefaults.topAppBarColors(
                    containerColor = BarkBarkColors.Surface,
                    titleContentColor = BarkBarkColors.TextHeading,
                ),
            )
        },
        bottomBar = {
            NavigationBar(
                containerColor = BarkBarkColors.Surface,
                tonalElevation = 0.dp,
            ) {
                Tab.entries.forEachIndexed { idx, tab ->
                    val icon = when (tab) {
                        Tab.PLAYER -> AppIcons.MusicNote
                        Tab.LIBRARY -> AppIcons.LibraryMusic
                        Tab.SETTINGS -> AppIcons.Settings
                    }
                    NavigationBarItem(
                        selected = selectedTab == idx,
                        onClick = { selectedTab = idx },
                        icon = { Icon(icon, contentDescription = tab.label) },
                        label = { Text(tab.label) },
                        colors = NavigationBarItemDefaults.colors(
                            selectedIconColor = BarkBarkColors.Accent,
                            selectedTextColor = BarkBarkColors.Accent,
                            indicatorColor = BarkBarkColors.AccentDim,
                            unselectedIconColor = BarkBarkColors.TextMuted,
                            unselectedTextColor = BarkBarkColors.TextMuted,
                        ),
                    )
                }
            }
        },
    ) { padding ->
        Box(
            modifier = Modifier
                .fillMaxSize()
                .padding(padding),
        ) {
            val currentFolderLabel = remember(settings.musicFolderUri) {
                MusicFolderManager.backendFor(context, settings.musicFolderUri).displayPath
            }
            when (Tab.entries[selectedTab]) {
                Tab.PLAYER -> PlayerTab(
                    playback = playback,
                    currentTrack = playback.currentTrackId?.let { library.trackById[it] },
                    coverArtStore = app.coverArtStore,
                    coverRevision = coverRevision,
                    settings = settings,
                    liveRg = liveRg,
                    liveDelay = liveDelay,
                    trackCount = library.tracks.size,
                    isCurrentStarred = playback.currentTrackId?.let { library.isTrackStarred(it) } == true,
                    deleteStatus = deleteStatus,
                    onTapStar = {
                        playback.currentTrackId?.let { handleQuickStarTap(it) }
                    },
                    onLongPressStar = {
                        playback.currentTrackId?.let { pickerTrackId = it }
                    },
                    onRequestDeleteFromJarvis = {
                        playback.currentTrackId?.let {
                            deleteStatus = null
                            pendingDeleteTrackId = it
                        }
                    },
                    onOpenDelayDialog = { showDelayDialog = true },
                    onPlayPendingNow = { app.onPlayNowTrackDelay?.invoke() ?: controller.togglePlayPause() },
                    onCancelPendingDelay = { app.onCancelTrackDelay?.invoke() },
                    onTogglePlayPause = controller::togglePlayPause,
                    onSkipNext = controller::skipNext,
                    onSkipPrevious = controller::skipPrevious,
                    onSeekTo = controller::seekTo,
                    onToggleShuffle = controller::toggleShuffle,
                    onCycleRepeat = controller::cycleRepeatMode,
                    onVolumeChange = { vol ->
                        app.settingsStore.update { it.copy(appVolume = vol) }
                    },
                    onOpenLibrary = { selectedTab = Tab.LIBRARY.ordinal },
                )

                Tab.LIBRARY -> LibraryTab(
                    library = library,
                    selectedPlaylistId = selectedPlaylistId,
                    currentTrackId = playback.currentTrackId,
                    currentFolderDisplay = currentFolderLabel,
                    syncBusy = syncBusy || folderBusy,
                    syncFraction = syncFraction,
                    syncStatus = syncStatus,
                    scanBusy = scanJob?.isActive == true,
                    scanFraction = scanFraction,
                    scanStatus = scanStatus,
                    onSelectPlaylist = { selectedPlaylistId = it },
                    onRenameUserPlaylist = { renamingPlaylist = it },
                    onNewUserPlaylist = {
                        creatingPlaylistForTrackId = null
                        showCreatePlaylistDialog = true
                    },
                    onTapStar = ::handleQuickStarTap,
                    onLongPressStar = { pickerTrackId = it },
                    onPlayTrack = { tracks, index, plId ->
                        controller.playTracks(tracks, index, plId)
                        selectedTab = Tab.PLAYER.ordinal
                    },
                    onSyncNow = ::runSync,
                    onScanMissing = { runDeviceReplayGainScan(forceRescan = false) },
                    onCancelScan = { scanJob?.cancel() },
                )

                Tab.SETTINGS -> SettingsTab(
                    app = app,
                    settings = settings,
                    syncBusy = syncBusy,
                    syncStatus = syncStatus,
                    scanBusy = scanJob?.isActive == true,
                    scanStatus = scanStatus,
                    coverBusy = coverJob?.isActive == true,
                    coverFraction = coverFraction,
                    coverStatus = coverStatus,
                    coverRevision = coverRevision,
                    folderBusy = folderBusy,
                    folderFraction = folderFraction,
                    folderStatus = folderStatus,
                    onOpenChangeFolder = { showChangeFolderDialog = true },
                    onSyncNow = ::runSync,
                    onScanDevice = ::runDeviceReplayGainScan,
                    onCancelScan = { scanJob?.cancel() },
                    onScrapeCovers = ::runCoverScrape,
                    onCancelCoverScrape = { coverJob?.cancel() },
                    onClearCoverCache = ::runClearCoverCache,
                    onRequestBluetoothPermission = onRequestBluetoothPermission,
                )
            }
        }
    }
}

@Composable
private fun StarButton(
    starred: Boolean,
    enabled: Boolean = true,
    contentDescription: String = if (starred) "Unstar track (hold for playlists)" else "Star track (hold for playlists)",
    onTap: () -> Unit,
    onLongPress: () -> Unit,
) {
    @OptIn(ExperimentalFoundationApi::class)
    Box(
        modifier = Modifier
            .size(40.dp)
            .clip(CircleShape)
            .semantics { this.contentDescription = contentDescription }
            .then(
                if (enabled) {
                    Modifier.combinedClickable(
                        role = Role.Button,
                        onClick = onTap,
                        onLongClick = onLongPress,
                    )
                } else {
                    Modifier
                },
            ),
        contentAlignment = Alignment.Center,
    ) {
        Icon(
            imageVector = if (starred) AppIcons.StarFilled else AppIcons.StarOutline,
            contentDescription = null,
            tint = when {
                !enabled -> BarkBarkColors.TextMuted.copy(alpha = 0.4f)
                starred -> BarkBarkColors.Warning
                else -> BarkBarkColors.TextMuted
            },
            modifier = Modifier.size(24.dp),
        )
    }
}

@Composable
private fun StarPlaylistPickerDialog(
    track: Track,
    userPlaylists: List<Playlist>,
    lastUsedPlaylistId: String,
    onTogglePlaylist: (Playlist, Boolean) -> Unit,
    onRenamePlaylist: (Playlist) -> Unit,
    onNewPlaylist: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = BarkBarkColors.Surface,
        titleContentColor = BarkBarkColors.TextHeading,
        textContentColor = BarkBarkColors.TextPrimary,
        title = {
            Column {
                Text("Save to playlist", fontWeight = FontWeight.SemiBold)
                Text(
                    text = track.title.ifBlank { track.relativePath.substringAfterLast('/') },
                    style = MaterialTheme.typography.bodySmall,
                    color = BarkBarkColors.TextMuted,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        },
        text = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                userPlaylists.forEach { pl ->
                    val checked = track.id in pl.trackIds
                    val isDefaultTarget = pl.id == lastUsedPlaylistId
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .clip(RoundedCornerShape(8.dp))
                            .clickable { onTogglePlaylist(pl, !checked) }
                            .padding(vertical = 4.dp, horizontal = 4.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Checkbox(
                            checked = checked,
                            onCheckedChange = { onTogglePlaylist(pl, it) },
                        )
                        Column(Modifier.weight(1f).padding(horizontal = 6.dp)) {
                            Text(
                                text = pl.name,
                                style = MaterialTheme.typography.bodyMedium,
                                color = BarkBarkColors.TextHeading,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                            if (isDefaultTarget) {
                                Text(
                                    text = "Default on tap",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = BarkBarkColors.Accent,
                                )
                            }
                        }
                        IconButton(
                            onClick = { onRenamePlaylist(pl) },
                            modifier = Modifier.size(34.dp),
                        ) {
                            Icon(
                                imageVector = AppIcons.Edit,
                                contentDescription = "Rename ${pl.name}",
                                tint = BarkBarkColors.TextMuted,
                                modifier = Modifier.size(18.dp),
                            )
                        }
                    }
                }
                HorizontalDivider(color = BarkBarkColors.Border, modifier = Modifier.padding(vertical = 4.dp))
                TextButton(
                    onClick = onNewPlaylist,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Icon(AppIcons.Add, contentDescription = null, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("New playlist")
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) { Text("Done") }
        },
    )
}

@Composable
private fun ChangeMusicFolderDialog(
    currentDisplayPath: String,
    isUsingPrivateStorage: Boolean,
    privateStoragePath: String,
    trackCount: Int,
    onMoveToPickedFolder: () -> Unit,
    onSwitchToPickedFolder: () -> Unit,
    onMoveToPrivateStorage: () -> Unit,
    onSwitchToPrivateStorage: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = BarkBarkColors.Surface,
        titleContentColor = BarkBarkColors.TextHeading,
        textContentColor = BarkBarkColors.TextPrimary,
        title = { Text("Change Music Folder", fontWeight = FontWeight.SemiBold) },
        text = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Text(
                    text = "Current: $currentDisplayPath ($trackCount track${if (trackCount == 1) "" else "s"})",
                    style = MaterialTheme.typography.bodySmall,
                    color = BarkBarkColors.TextMuted,
                )

                FolderOptionCard(
                    title = "Move current music to a folder\u2026",
                    subtitle = "Pick a phone/SD folder and move your $trackCount song(s) there.",
                    primary = true,
                    onClick = onMoveToPickedFolder,
                )

                FolderOptionCard(
                    title = "Open another folder (don't move files)\u2026",
                    subtitle = "Pick a folder that already has music; leaves current files where they are.",
                    onClick = onSwitchToPickedFolder,
                )

                if (!isUsingPrivateStorage) {
                    HorizontalDivider(color = BarkBarkColors.Border)
                    Text(
                        text = "Built-in private app storage (hidden from phone file managers):",
                        style = MaterialTheme.typography.labelSmall,
                        color = BarkBarkColors.TextMuted,
                    )
                    FolderOptionCard(
                        title = "Move current music into private app storage",
                        subtitle = "Moves your $trackCount song(s) out of the visible folder back inside the app ($privateStoragePath).",
                        onClick = onMoveToPrivateStorage,
                    )
                    FolderOptionCard(
                        title = "Switch to private app storage (don't move files)",
                        subtitle = "Leaves your songs untouched in the current folder and points the app back to private app storage.",
                        onClick = onSwitchToPrivateStorage,
                    )
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) { Text("Cancel") }
        },
    )
}

@Composable
private fun FolderOptionCard(
    title: String,
    subtitle: String,
    primary: Boolean = false,
    onClick: () -> Unit,
) {
    Surface(
        color = if (primary) BarkBarkColors.AccentDim.copy(alpha = 0.5f) else BarkBarkColors.SurfaceElevated,
        shape = RoundedCornerShape(10.dp),
        modifier = Modifier
            .fillMaxWidth()
            .border(
                width = 1.dp,
                color = if (primary) BarkBarkColors.Accent else BarkBarkColors.Border,
                shape = RoundedCornerShape(10.dp),
            )
            .clip(RoundedCornerShape(10.dp))
            .clickable(onClick = onClick),
    ) {
        Column(
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
            verticalArrangement = Arrangement.spacedBy(3.dp),
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyMedium,
                color = BarkBarkColors.TextHeading,
                fontWeight = FontWeight.SemiBold,
            )
            Text(
                text = subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = BarkBarkColors.TextMuted,
            )
        }
    }
}

@Composable
private fun JarvisDeleteConfirmDialog(
    track: Track,
    busy: Boolean,
    onConfirmYes: () -> Unit,
    onDismissNo: () -> Unit,
) {
    var remainingTenths by remember(track.id) { mutableIntStateOf(30) }
    LaunchedEffect(track.id) {
        remainingTenths = 30
        while (remainingTenths > 0) {
            delay(100L)
            remainingTenths--
        }
    }
    val cooldownReady = remainingTenths <= 0
    val displayTitle = track.title.ifBlank { track.relativePath.substringAfterLast('/') }
    val secondsCeil = (remainingTenths + 9) / 10

    AlertDialog(
        onDismissRequest = { if (!busy) onDismissNo() },
        containerColor = BarkBarkColors.Surface,
        titleContentColor = BarkBarkColors.TextHeading,
        textContentColor = BarkBarkColors.TextPrimary,
        title = {
            Text("Delete from PC (pt2)?", fontWeight = FontWeight.SemiBold)
        },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    text = displayTitle,
                    style = MaterialTheme.typography.bodyLarge,
                    color = BarkBarkColors.TextHeading,
                    fontWeight = FontWeight.Medium,
                )
                Text(
                    text = "Asks BarkBark Jarvis to remove this track from your PC music folder (Recycle Bin) and phone, and marks it for removal from the online YouTube playlist.",
                    style = MaterialTheme.typography.bodySmall,
                    color = BarkBarkColors.TextMuted,
                )
            }
        },
        confirmButton = {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                OutlinedButton(
                    onClick = onDismissNo,
                    enabled = !busy,
                ) {
                    Text("No")
                }
                Button(
                    onClick = onConfirmYes,
                    enabled = cooldownReady && !busy,
                    modifier = Modifier.width(116.dp),
                    contentPadding = PaddingValues(horizontal = 12.dp, vertical = 10.dp),
                    colors = ButtonDefaults.buttonColors(
                        containerColor = BarkBarkColors.Error,
                        contentColor = Color.White,
                    ),
                ) {
                    val label = when {
                        busy -> "Deleting\u2026"
                        !cooldownReady -> "Yes (${secondsCeil}s)"
                        else -> "Yes"
                    }
                    Text(
                        text = label,
                        maxLines = 1,
                        textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                    )
                }
            }
        },
    )
}

@Composable
private fun PlaylistNameDialog(
    title: String,
    initialName: String,
    confirmLabel: String,
    allowDelete: Boolean = false,
    onDelete: (() -> Unit)? = null,
    onConfirm: (String) -> Unit,
    onDismiss: () -> Unit,
) {
    var name by remember(initialName) { mutableStateOf(initialName) }
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = BarkBarkColors.Surface,
        titleContentColor = BarkBarkColors.TextHeading,
        textContentColor = BarkBarkColors.TextPrimary,
        title = { Text(title, fontWeight = FontWeight.SemiBold) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                OutlinedTextField(
                    value = name,
                    onValueChange = { name = it },
                    label = { Text("Playlist name") },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )
                if (allowDelete && onDelete != null) {
                    TextButton(onClick = onDelete) {
                        Text("Delete playlist", color = BarkBarkColors.Error)
                    }
                }
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("Cancel") }
        },
        confirmButton = {
            Button(
                onClick = { if (name.trim().isNotEmpty()) onConfirm(name.trim()) },
                enabled = name.trim().isNotEmpty(),
                colors = ButtonDefaults.buttonColors(containerColor = BarkBarkColors.Accent),
            ) {
                Text(confirmLabel)
            }
        },
    )
}

@Composable
private fun PlayerTab(
    playback: PlaybackUiState,
    currentTrack: Track?,
    coverArtStore: CoverArtStore,
    coverRevision: Int,
    settings: PlayerSettings,
    liveRg: ReplayGainCalculator.AppliedGain,
    liveDelay: TrackDelayState,
    trackCount: Int,
    isCurrentStarred: Boolean,
    deleteStatus: String?,
    onTapStar: () -> Unit,
    onLongPressStar: () -> Unit,
    onRequestDeleteFromJarvis: () -> Unit,
    onOpenDelayDialog: () -> Unit,
    onPlayPendingNow: () -> Unit,
    onCancelPendingDelay: () -> Unit,
    onTogglePlayPause: () -> Unit,
    onSkipNext: () -> Unit,
    onSkipPrevious: () -> Unit,
    onSeekTo: (Long) -> Unit,
    onToggleShuffle: () -> Unit,
    onCycleRepeat: () -> Unit,
    onVolumeChange: (Float) -> Unit,
    onOpenLibrary: () -> Unit,
) {
    var draggingSeek by remember { mutableStateOf(false) }
    var dragPositionMs by remember { mutableFloatStateOf(0f) }
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val density = LocalDensity.current
    val swipeOffsetX = remember { Animatable(0f) }
    val swipeThresholdPx = remember(density) { with(density) { 64.dp.toPx() } }
    val maxDragPx = remember(density) { with(density) { 160.dp.toPx() } }

    var coverBitmap by remember { mutableStateOf<ImageBitmap?>(null) }
    LaunchedEffect(currentTrack?.id, settings.scrapeAlbumCovers, coverRevision) {
        val track = currentTrack
        if (track == null) {
            coverBitmap = null
            return@LaunchedEffect
        }
        val loaded = withContext(Dispatchers.IO) {
            coverArtStore.getOrFetchCover(
                context = context,
                track = track,
                allowInternet = settings.scrapeAlbumCovers,
            )
        }
        coverBitmap = loaded?.asImageBitmap()
    }

    val hasCurrentTrack = !playback.currentTrackId.isNullOrBlank()
    val swipeEnabled = settings.swipeArtworkToSkip && hasCurrentTrack

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 24.dp, vertical = 16.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        // Scrollable/flexible top section: artwork, title, status, and RG pill.
        // Because this takes weight(1f), long titles or status messages never shift the pinned controls below.
        Column(
            modifier = Modifier
                .weight(1f)
                .fillMaxWidth()
                .verticalScroll(rememberScrollState()),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(14.dp, Alignment.CenterVertically),
        ) {
            // Artwork card with optional horizontal swipe to skip prev/next
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .height(196.dp),
                contentAlignment = Alignment.Center,
            ) {
                if (swipeEnabled && abs(swipeOffsetX.value) > 8f) {
                    val progress = (abs(swipeOffsetX.value) / swipeThresholdPx).coerceIn(0f, 1f)
                    val draggingLeft = swipeOffsetX.value < 0f
                    Box(
                        modifier = Modifier
                            .size(192.dp)
                            .align(Alignment.Center),
                    ) {
                        Icon(
                            imageVector = if (draggingLeft) AppIcons.SkipNext else AppIcons.SkipPrevious,
                            contentDescription = null,
                            tint = BarkBarkColors.Accent.copy(alpha = 0.25f + 0.75f * progress),
                            modifier = Modifier
                                .size(38.dp)
                                .align(if (draggingLeft) Alignment.CenterEnd else Alignment.CenterStart)
                                .padding(horizontal = 4.dp),
                        )
                    }
                }

                Box(
                    modifier = Modifier
                        .size(192.dp)
                        .graphicsLayer {
                            translationX = if (swipeEnabled) swipeOffsetX.value else 0f
                            rotationZ = if (swipeEnabled) (swipeOffsetX.value / maxDragPx) * 6f else 0f
                            alpha = if (swipeEnabled) {
                                1f - (abs(swipeOffsetX.value) / (maxDragPx * 2.5f)).coerceIn(0f, 0.35f)
                            } else {
                                1f
                            }
                        }
                        .clip(RoundedCornerShape(20.dp))
                        .background(BarkBarkColors.Surface)
                        .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(20.dp))
                        .then(
                            if (swipeEnabled) {
                                Modifier.pointerInput(playback.currentTrackId, settings.swipeArtworkToSkip) {
                                    detectHorizontalDragGestures(
                                        onHorizontalDrag = { change, dragAmount ->
                                            change.consume()
                                            val next = (swipeOffsetX.value + dragAmount).coerceIn(-maxDragPx, maxDragPx)
                                            scope.launch { swipeOffsetX.snapTo(next) }
                                        },
                                        onDragEnd = {
                                            val offset = swipeOffsetX.value
                                            scope.launch {
                                                when {
                                                    offset <= -swipeThresholdPx -> {
                                                        swipeOffsetX.animateTo(-maxDragPx * 0.9f, tween(90))
                                                        onSkipNext()
                                                        swipeOffsetX.snapTo(maxDragPx * 0.6f)
                                                        swipeOffsetX.animateTo(
                                                            0f,
                                                            spring(stiffness = Spring.StiffnessMediumLow),
                                                        )
                                                    }
                                                    offset >= swipeThresholdPx -> {
                                                        swipeOffsetX.animateTo(maxDragPx * 0.9f, tween(90))
                                                        onSkipPrevious()
                                                        swipeOffsetX.snapTo(-maxDragPx * 0.6f)
                                                        swipeOffsetX.animateTo(
                                                            0f,
                                                            spring(stiffness = Spring.StiffnessMediumLow),
                                                        )
                                                    }
                                                    else -> {
                                                        swipeOffsetX.animateTo(
                                                            0f,
                                                            spring(stiffness = Spring.StiffnessMedium),
                                                        )
                                                    }
                                                }
                                            }
                                        },
                                        onDragCancel = {
                                            scope.launch {
                                                swipeOffsetX.animateTo(
                                                    0f,
                                                    spring(stiffness = Spring.StiffnessMedium),
                                                )
                                            }
                                        },
                                    )
                                }
                            } else {
                                Modifier
                            },
                        ),
                    contentAlignment = Alignment.Center,
                ) {
                    val art = coverBitmap
                    if (art != null) {
                        Image(
                            bitmap = art,
                            contentDescription = "Album cover",
                            contentScale = ContentScale.Crop,
                            modifier = Modifier.fillMaxSize(),
                        )
                    } else {
                        Icon(
                            imageVector = AppIcons.MusicNote,
                            contentDescription = null,
                            tint = BarkBarkColors.Accent,
                            modifier = Modifier.size(84.dp),
                        )
                    }
                }
            }

            // Track info + Jarvis Delete button (left) & Star button (right)
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.Center,
            ) {
                IconButton(
                    onClick = onRequestDeleteFromJarvis,
                    enabled = hasCurrentTrack,
                    modifier = Modifier.size(40.dp),
                ) {
                    Icon(
                        imageVector = AppIcons.Delete,
                        contentDescription = "Delete track from PC pt2",
                        tint = if (hasCurrentTrack) {
                            BarkBarkColors.Error.copy(alpha = 0.85f)
                        } else {
                            BarkBarkColors.TextMuted.copy(alpha = 0.35f)
                        },
                        modifier = Modifier.size(22.dp),
                    )
                }
                Column(
                    modifier = Modifier.weight(1f),
                    horizontalAlignment = Alignment.CenterHorizontally,
                ) {
                    Text(
                        text = playback.title.ifBlank {
                            if (trackCount == 0) "No music synced yet" else "Ready to play"
                        },
                        style = MaterialTheme.typography.titleLarge,
                        color = BarkBarkColors.TextHeading,
                        fontWeight = FontWeight.Bold,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                    )
                    if (playback.artist.isNotBlank() || playback.album.isNotBlank()) {
                        Spacer(Modifier.height(4.dp))
                        val subtitle = listOf(playback.artist, playback.album)
                            .filter { it.isNotBlank() }
                            .joinToString(" \u2022 ")
                        Text(
                            text = subtitle,
                            style = MaterialTheme.typography.bodyMedium,
                            color = BarkBarkColors.TextMuted,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                        )
                    }
                }
                StarButton(
                    starred = isCurrentStarred,
                    enabled = hasCurrentTrack,
                    onTap = onTapStar,
                    onLongPress = onLongPressStar,
                )
            }
            if (!deleteStatus.isNullOrBlank()) {
                Text(
                    text = deleteStatus,
                    style = MaterialTheme.typography.bodySmall,
                    color = BarkBarkColors.TextMuted,
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                    textAlign = androidx.compose.ui.text.style.TextAlign.Center,
                )
            }

            // Live ReplayGain & Track Delay pills
            Row(
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Surface(
                    color = BarkBarkColors.Surface,
                    shape = RoundedCornerShape(999.dp),
                    modifier = Modifier.border(1.dp, BarkBarkColors.Border, RoundedCornerShape(999.dp)),
                ) {
                    val rgText = if (settings.replayGain.mode == ReplayGainMode.OFF) {
                        "ReplayGain: Off"
                    } else {
                        val sign = if (liveRg.effectiveGainDb >= 0f) "+" else ""
                        val clip = if (liveRg.clippedPrevented) " \u2022 Clip guard" else ""
                        "RG ${liveRg.sourceLabel}: $sign${String.format(Locale.US, "%.1f", liveRg.effectiveGainDb)} dB$clip"
                    }
                    Text(
                        text = rgText,
                        style = MaterialTheme.typography.labelMedium,
                        color = if (settings.replayGain.mode == ReplayGainMode.OFF) {
                            BarkBarkColors.TextMuted
                        } else {
                            BarkBarkColors.Accent
                        },
                        modifier = Modifier.padding(horizontal = 14.dp, vertical = 6.dp),
                    )
                }
                Surface(
                    color = if (liveDelay.active) BarkBarkColors.AccentDim.copy(alpha = 0.7f) else BarkBarkColors.Surface,
                    shape = RoundedCornerShape(999.dp),
                    modifier = Modifier
                        .border(
                            1.dp,
                            if (liveDelay.active || settings.trackDelay.enabled) BarkBarkColors.Accent else BarkBarkColors.Border,
                            RoundedCornerShape(999.dp),
                        )
                        .clip(RoundedCornerShape(999.dp))
                        .clickable(onClick = onOpenDelayDialog),
                ) {
                    val delayText = if (liveDelay.active) {
                        "Next in ${TrackDelaySettings.formatCountdown(liveDelay.remainingSeconds)}"
                    } else {
                        settings.trackDelay.shortLabel()
                    }
                    Text(
                        text = delayText,
                        style = MaterialTheme.typography.labelMedium,
                        color = if (liveDelay.active || settings.trackDelay.enabled) {
                            BarkBarkColors.Accent
                        } else {
                            BarkBarkColors.TextMuted
                        },
                        modifier = Modifier.padding(horizontal = 14.dp, vertical = 6.dp),
                    )
                }
            }

            if (liveDelay.active) {
                Surface(
                    color = BarkBarkColors.Surface,
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier
                        .fillMaxWidth()
                        .border(1.dp, BarkBarkColors.Accent, RoundedCornerShape(12.dp)),
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 14.dp, vertical = 10.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Column(Modifier.weight(1f)) {
                            Text(
                                text = "Paused after track",
                                style = MaterialTheme.typography.labelSmall,
                                color = BarkBarkColors.TextMuted,
                            )
                            Text(
                                text = "Next track in ${TrackDelaySettings.formatCountdown(liveDelay.remainingSeconds)}",
                                style = MaterialTheme.typography.bodyMedium,
                                color = BarkBarkColors.Accent,
                                fontWeight = FontWeight.SemiBold,
                            )
                        }
                        Button(
                            onClick = onPlayPendingNow,
                            colors = ButtonDefaults.buttonColors(containerColor = BarkBarkColors.Accent),
                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
                        ) {
                            Text("Play Now")
                        }
                        OutlinedButton(
                            onClick = onCancelPendingDelay,
                            contentPadding = PaddingValues(horizontal = 10.dp, vertical = 6.dp),
                        ) {
                            Text("Stop")
                        }
                    }
                }
            }

            if (trackCount == 0) {
                OutlinedButton(onClick = onOpenLibrary) {
                    Text("Go to Library / Sync")
                }
            }
        }

        // Pinned bottom controls: seek bar, transport buttons, and volume slider stay at fixed positions.
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(top = 12.dp),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            // Seek bar
            Column(Modifier.fillMaxWidth()) {
                val hasDuration = playback.durationMs > 0L
                val duration = playback.durationMs.coerceAtLeast(1L)
                val displayPos = if (draggingSeek && hasDuration) dragPositionMs.toLong() else playback.positionMs
                Slider(
                    value = displayPos.coerceIn(0L, duration).toFloat(),
                    enabled = hasDuration,
                    onValueChange = {
                        draggingSeek = true
                        dragPositionMs = it
                    },
                    onValueChangeFinished = {
                        if (hasDuration) {
                            onSeekTo(dragPositionMs.toLong())
                        }
                        draggingSeek = false
                    },
                    valueRange = 0f..duration.toFloat(),
                    colors = SliderDefaults.colors(
                        thumbColor = BarkBarkColors.Accent,
                        activeTrackColor = BarkBarkColors.Accent,
                        inactiveTrackColor = BarkBarkColors.Border,
                    ),
                )
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    Text(formatDuration(displayPos), style = MaterialTheme.typography.labelSmall, color = BarkBarkColors.TextMuted)
                    Text(formatDuration(playback.durationMs), style = MaterialTheme.typography.labelSmall, color = BarkBarkColors.TextMuted)
                }
            }

            // Main transport controls (Shuffle, Prev, Play/Pause, Next, Repeat)
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceEvenly,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                IconButton(onClick = onToggleShuffle) {
                    Icon(
                        imageVector = AppIcons.Shuffle,
                        contentDescription = "Shuffle",
                        tint = if (playback.shuffleEnabled) BarkBarkColors.Accent else BarkBarkColors.TextMuted,
                    )
                }
                IconButton(onClick = onSkipPrevious, modifier = Modifier.size(48.dp)) {
                    Icon(
                        imageVector = AppIcons.SkipPrevious,
                        contentDescription = "Previous",
                        tint = BarkBarkColors.TextHeading,
                        modifier = Modifier.size(34.dp),
                    )
                }
                Box(
                    modifier = Modifier
                        .size(68.dp)
                        .clip(CircleShape)
                        .background(BarkBarkColors.Accent)
                        .clickable(onClick = onTogglePlayPause),
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(
                        imageVector = if (playback.isPlaying) AppIcons.Pause else AppIcons.Play,
                        contentDescription = if (playback.isPlaying) "Pause" else "Play",
                        tint = Color.White,
                        modifier = Modifier.size(38.dp),
                    )
                }
                IconButton(onClick = onSkipNext, modifier = Modifier.size(48.dp)) {
                    Icon(
                        imageVector = AppIcons.SkipNext,
                        contentDescription = "Next",
                        tint = BarkBarkColors.TextHeading,
                        modifier = Modifier.size(34.dp),
                    )
                }
                IconButton(onClick = onCycleRepeat) {
                    val isRepeatOne = playback.repeatMode == Player.REPEAT_MODE_ONE
                    val isRepeatOn = playback.repeatMode != Player.REPEAT_MODE_OFF
                    Icon(
                        imageVector = if (isRepeatOne) AppIcons.RepeatOne else AppIcons.Repeat,
                        contentDescription = "Repeat",
                        tint = if (isRepeatOn) BarkBarkColors.Accent else BarkBarkColors.TextMuted,
                    )
                }
            }

            // Independent In-App Volume Slider
            Surface(
                color = BarkBarkColors.Surface,
                shape = RoundedCornerShape(14.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(14.dp)),
            ) {
                Column(Modifier.padding(horizontal = 14.dp, vertical = 10.dp)) {
                    Row(
                        Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Icon(
                                imageVector = AppIcons.VolumeUp,
                                contentDescription = "App volume",
                                tint = BarkBarkColors.TextPrimary,
                                modifier = Modifier.size(18.dp),
                            )
                            Spacer(Modifier.width(8.dp))
                            Text("App Volume", style = MaterialTheme.typography.labelLarge, color = BarkBarkColors.TextPrimary)
                        }
                        Text(
                            text = "${(settings.appVolume * 100).roundToInt()}%",
                            style = MaterialTheme.typography.labelLarge,
                            color = BarkBarkColors.Accent,
                        )
                    }
                    Slider(
                        value = settings.appVolume,
                        onValueChange = onVolumeChange,
                        valueRange = 0f..1f,
                        colors = SliderDefaults.colors(
                            thumbColor = BarkBarkColors.Accent,
                            activeTrackColor = BarkBarkColors.Accent,
                            inactiveTrackColor = BarkBarkColors.Border,
                        ),
                    )
                }
            }
        }
    }
}

@Composable
private fun LibraryTab(
    library: LibrarySnapshot,
    selectedPlaylistId: String,
    currentTrackId: String?,
    currentFolderDisplay: String,
    syncBusy: Boolean,
    syncFraction: Float,
    syncStatus: String?,
    scanBusy: Boolean,
    scanFraction: Float,
    scanStatus: String?,
    onSelectPlaylist: (String) -> Unit,
    onRenameUserPlaylist: (Playlist) -> Unit,
    onNewUserPlaylist: () -> Unit,
    onTapStar: (String) -> Unit,
    onLongPressStar: (String) -> Unit,
    onPlayTrack: (List<Track>, Int, String) -> Unit,
    onSyncNow: () -> Unit,
    onScanMissing: () -> Unit,
    onCancelScan: () -> Unit,
) {
    val visibleTracks = remember(library, selectedPlaylistId) {
        library.tracksForPlaylist(selectedPlaylistId)
    }
    val selectedUserPlaylist = remember(library, selectedPlaylistId) {
        library.userPlaylists.firstOrNull { it.id == selectedPlaylistId }
    }

    Column(Modifier.fillMaxSize()) {
        // Action bar
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 10.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Button(
                onClick = onSyncNow,
                enabled = !syncBusy,
                colors = ButtonDefaults.buttonColors(containerColor = BarkBarkColors.Accent),
                contentPadding = PaddingValues(horizontal = 14.dp, vertical = 8.dp),
            ) {
                Icon(AppIcons.Sync, contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(6.dp))
                Text(if (syncBusy) "Syncing\u2026" else "Sync PC")
            }
            if (scanBusy) {
                OutlinedButton(onClick = onCancelScan) { Text("Cancel Scan") }
            } else {
                OutlinedButton(onClick = onScanMissing, enabled = library.tracks.isNotEmpty()) {
                    Text("Scan RG")
                }
            }
            if (selectedUserPlaylist != null) {
                IconButton(
                    onClick = { onRenameUserPlaylist(selectedUserPlaylist) },
                    modifier = Modifier.size(36.dp),
                ) {
                    Icon(
                        imageVector = AppIcons.Edit,
                        contentDescription = "Rename ${selectedUserPlaylist.name}",
                        tint = BarkBarkColors.Accent,
                        modifier = Modifier.size(18.dp),
                    )
                }
            }
            Spacer(Modifier.weight(1f))
            Text(
                text = "${visibleTracks.size} tracks",
                style = MaterialTheme.typography.labelMedium,
                color = BarkBarkColors.TextMuted,
            )
        }

        // Visible download / music folder location line so the user always sees where tracks live
        Text(
            text = "Folder: $currentFolderDisplay",
            style = MaterialTheme.typography.labelSmall,
            color = BarkBarkColors.TextMuted,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = 14.dp, vertical = 2.dp),
        )

        if (syncBusy || syncStatus != null) {
            Column(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 4.dp)) {
                if (syncBusy) {
                    LinearProgressIndicator(
                        progress = { syncFraction },
                        modifier = Modifier.fillMaxWidth(),
                        color = BarkBarkColors.Accent,
                    )
                    Spacer(Modifier.height(4.dp))
                }
                syncStatus?.let {
                    Text(it, style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
                }
            }
        }

        if (scanBusy || scanStatus != null) {
            Column(Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 4.dp)) {
                if (scanBusy) {
                    LinearProgressIndicator(
                        progress = { scanFraction },
                        modifier = Modifier.fillMaxWidth(),
                        color = BarkBarkColors.Accent,
                    )
                    Spacer(Modifier.height(4.dp))
                }
                scanStatus?.let {
                    Text(it, style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
                }
            }
        }

        // Playlist filter chips: All, ★ Starred, User playlists (Favorites/renamed/...), + Playlist, Synced playlists
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState())
                .padding(horizontal = 14.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            FilterChip(
                selected = selectedPlaylistId == LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID,
                onClick = { onSelectPlaylist(LibrarySnapshot.ALL_TRACKS_PLAYLIST_ID) },
                label = { Text("All (${library.tracks.size})") },
                colors = FilterChipDefaults.filterChipColors(
                    selectedContainerColor = BarkBarkColors.AccentDim,
                    selectedLabelColor = BarkBarkColors.TextHeading,
                ),
            )
            FilterChip(
                selected = selectedPlaylistId == LibrarySnapshot.STARRED_TRACKS_PLAYLIST_ID,
                onClick = { onSelectPlaylist(LibrarySnapshot.STARRED_TRACKS_PLAYLIST_ID) },
                leadingIcon = {
                    Icon(
                        imageVector = AppIcons.StarFilled,
                        contentDescription = null,
                        tint = BarkBarkColors.Warning,
                        modifier = Modifier.size(16.dp),
                    )
                },
                label = { Text("Starred (${library.starredTrackIds.size})") },
                colors = FilterChipDefaults.filterChipColors(
                    selectedContainerColor = BarkBarkColors.AccentDim,
                    selectedLabelColor = BarkBarkColors.TextHeading,
                ),
            )
            library.allPlaylists.forEach { pl ->
                FilterChip(
                    selected = selectedPlaylistId == pl.id,
                    onClick = { onSelectPlaylist(pl.id) },
                    label = { Text("${pl.name} (${pl.trackIds.size})") },
                    colors = FilterChipDefaults.filterChipColors(
                        selectedContainerColor = BarkBarkColors.AccentDim,
                        selectedLabelColor = BarkBarkColors.TextHeading,
                    ),
                )
            }
            FilterChip(
                selected = false,
                onClick = onNewUserPlaylist,
                leadingIcon = {
                    Icon(
                        imageVector = AppIcons.Add,
                        contentDescription = "New playlist",
                        modifier = Modifier.size(16.dp),
                    )
                },
                label = { Text("New") },
            )
        }

        HorizontalDivider(color = BarkBarkColors.Border)

        if (visibleTracks.isEmpty()) {
            Box(Modifier.fillMaxSize().padding(24.dp), contentAlignment = Alignment.Center) {
                val emptyText = when {
                    library.tracks.isEmpty() ->
                        "No synced tracks yet.\nConfigure your BarkBark Jarvis Tailscale address in Settings and tap Sync PC."
                    selectedPlaylistId == LibrarySnapshot.STARRED_TRACKS_PLAYLIST_ID ->
                        "No starred tracks yet.\nTap the star next to any track to save it, or hold the star to pick or rename a playlist."
                    selectedUserPlaylist != null ->
                        "No tracks in '${selectedUserPlaylist.name}' yet.\nTap or hold the star button on any track to add songs here."
                    else -> "No tracks in this playlist."
                }
                Text(
                    text = emptyText,
                    style = MaterialTheme.typography.bodyMedium,
                    color = BarkBarkColors.TextMuted,
                )
            }
        } else {
            LazyColumn(
                modifier = Modifier.fillMaxSize(),
                contentPadding = PaddingValues(vertical = 4.dp),
            ) {
                itemsIndexed(visibleTracks, key = { _, t -> t.id }) { idx, track ->
                    val isCurrent = track.id == currentTrackId
                    val isStarred = library.isTrackStarred(track.id)
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(if (isCurrent) BarkBarkColors.AccentDim.copy(alpha = 0.4f) else Color.Transparent)
                            .clickable { onPlayTrack(visibleTracks, idx, selectedPlaylistId) }
                            .padding(start = 16.dp, end = 8.dp, top = 8.dp, bottom = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Column(Modifier.weight(1f)) {
                            Text(
                                text = track.title.ifBlank { track.relativePath.substringAfterLast('/') },
                                style = MaterialTheme.typography.bodyLarge,
                                color = if (isCurrent) BarkBarkColors.Accent else BarkBarkColors.TextHeading,
                                fontWeight = if (isCurrent) FontWeight.SemiBold else FontWeight.Normal,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                            val sub = listOf(track.artist, track.album).filter { it.isNotBlank() }.joinToString(" \u2022 ")
                            if (sub.isNotBlank()) {
                                Text(
                                    text = sub,
                                    style = MaterialTheme.typography.bodySmall,
                                    color = BarkBarkColors.TextMuted,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                        }
                        Spacer(Modifier.width(8.dp))
                        val rgVal = track.replayGain?.trackGainDb
                        Text(
                            text = if (rgVal != null) {
                                val sign = if (rgVal >= 0f) "+" else ""
                                "$sign${String.format(Locale.US, "%.1f", rgVal)} dB"
                            } else {
                                "No RG"
                            },
                            style = MaterialTheme.typography.labelSmall,
                            color = if (rgVal != null) BarkBarkColors.TextMuted else BarkBarkColors.Warning,
                        )
                        Spacer(Modifier.width(2.dp))
                        StarButton(
                            starred = isStarred,
                            contentDescription = "Star ${track.title.ifBlank { track.id }}",
                            onTap = { onTapStar(track.id) },
                            onLongPress = { onLongPressStar(track.id) },
                        )
                    }
                    HorizontalDivider(color = BarkBarkColors.Border.copy(alpha = 0.5f))
                }
            }
        }
    }
}

@Composable
private fun SettingsTab(
    app: MusicPlayerApp,
    settings: PlayerSettings,
    syncBusy: Boolean,
    syncStatus: String?,
    scanBusy: Boolean,
    scanStatus: String?,
    coverBusy: Boolean,
    coverFraction: Float,
    coverStatus: String?,
    coverRevision: Int,
    folderBusy: Boolean,
    folderFraction: Float,
    folderStatus: String?,
    onOpenChangeFolder: () -> Unit,
    onSyncNow: () -> Unit,
    onScanDevice: (Boolean) -> Unit,
    onCancelScan: () -> Unit,
    onScrapeCovers: (Boolean) -> Unit,
    onCancelCoverScrape: () -> Unit,
    onClearCoverCache: () -> Unit,
    onRequestBluetoothPermission: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val library by app.libraryStore.library.collectAsStateWithLifecycle()
    val liveDelay by app.liveTrackDelay.collectAsStateWithLifecycle()

    val currentBackend = remember(settings.musicFolderUri) {
        MusicFolderManager.backendFor(context, settings.musicFolderUri)
    }
    val totalLibraryBytes = remember(library.tracks) {
        library.tracks.sumOf { it.size.coerceAtLeast(0L) }
    }
    val anyBusy = syncBusy || scanBusy || folderBusy

    var serverUrl by remember(settings.serverUrl) { mutableStateOf(settings.serverUrl) }
    var syncToken by remember(settings.syncToken) { mutableStateOf(settings.syncToken) }
    var btFilter by remember(settings.bluetoothDeviceFilter) { mutableStateOf(settings.bluetoothDeviceFilter) }
    var serverMessage by remember { mutableStateOf<String?>(null) }

    val needsBtPermission = Build.VERSION.SDK_INT >= Build.VERSION_CODES.S &&
        ContextCompat.checkSelfPermission(context, Manifest.permission.BLUETOOTH_CONNECT) !=
        PackageManager.PERMISSION_GRANTED

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(18.dp),
    ) {
        // 0. Music Folder (one clear "Change Music Folder…" button opening an explicit action dialog)
        SettingsCard("Music Folder") {
            Text(
                text = currentBackend.displayPath,
                style = MaterialTheme.typography.bodyMedium,
                color = BarkBarkColors.TextHeading,
                fontWeight = FontWeight.Medium,
            )
            Text(
                text = if (currentBackend.isDefault) {
                    "Hidden private app storage (invisible in phone file managers). Tap below to move your songs to a visible folder like Music/BarkBark."
                } else {
                    "Visible custom folder on your phone. Synced songs save directly here."
                },
                style = MaterialTheme.typography.bodySmall,
                color = BarkBarkColors.TextMuted,
            )
            Text(
                text = "${library.tracks.size} track(s) \u2022 ${formatBytes(totalLibraryBytes)}",
                style = MaterialTheme.typography.bodySmall,
                color = BarkBarkColors.TextMuted,
            )
            Button(
                onClick = onOpenChangeFolder,
                enabled = !anyBusy,
                colors = ButtonDefaults.buttonColors(containerColor = BarkBarkColors.Accent),
            ) {
                Text("Change Music Folder\u2026")
            }
            if (folderBusy) {
                if (folderFraction in 0f..1f) {
                    LinearProgressIndicator(
                        progress = { folderFraction },
                        modifier = Modifier.fillMaxWidth(),
                        color = BarkBarkColors.Accent,
                    )
                } else {
                    LinearProgressIndicator(
                        modifier = Modifier.fillMaxWidth(),
                        color = BarkBarkColors.Accent,
                    )
                }
            }
            folderStatus?.let {
                Text(it, style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
            }
        }

        // 1. BarkBark Jarvis / PC Sync Server (Tailscale / LAN)
        SettingsCard("BarkBark Jarvis / PC Sync Server") {
            Text(
                text = "Enter your BarkBark Jarvis Tailscale address (no token needed), or a standalone PC server like 100.x.y.z:8765.",
                style = MaterialTheme.typography.bodySmall,
                color = BarkBarkColors.TextMuted,
            )
            OutlinedTextField(
                value = serverUrl,
                onValueChange = {
                    serverUrl = it
                    app.settingsStore.update { s -> s.copy(serverUrl = it.trim()) }
                },
                label = { Text("Server address (e.g. pc-name.tailnet.ts.net)") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
            OutlinedTextField(
                value = syncToken,
                onValueChange = {
                    syncToken = it
                    app.settingsStore.update { s -> s.copy(syncToken = it.trim()) }
                },
                label = { Text("Sync token (standalone server only)") },
                singleLine = true,
                visualTransformation = PasswordVisualTransformation(),
                modifier = Modifier.fillMaxWidth(),
            )
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(
                    onClick = {
                        app.settingsStore.update {
                            it.copy(serverUrl = serverUrl.trim(), syncToken = syncToken.trim())
                        }
                        SyncWorker.schedule(context, app.settingsStore.current)
                        serverMessage = "Saved server settings."
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = BarkBarkColors.Accent),
                ) { Text("Save") }

                OutlinedButton(onClick = {
                    val u = serverUrl.trim()
                    val t = syncToken.trim()
                    serverMessage = "Testing connection\u2026"
                    scope.launch {
                        serverMessage = try {
                            val h = withContext(Dispatchers.IO) { SyncClient().checkHealth(u, t) }
                            "Connected to ${h.serverName}: ${h.trackCount} tracks, ${h.playlistCount} playlists (${h.rgScannedCount} RG)."
                        } catch (e: Exception) {
                            "Failed: ${e.message}"
                        }
                    }
                }) { Text("Test") }

                OutlinedButton(
                    onClick = {
                        app.settingsStore.update {
                            it.copy(serverUrl = serverUrl.trim(), syncToken = syncToken.trim())
                        }
                        SyncWorker.schedule(context, app.settingsStore.current)
                        onSyncNow()
                    },
                    enabled = !syncBusy,
                ) {
                    Text("Sync Now")
                }
            }

            OutlinedButton(onClick = {
                val u = serverUrl.trim()
                val t = syncToken.trim()
                val albumScan = settings.replayGain.scanAlbumGain
                serverMessage = "Starting PC ReplayGain ${if (albumScan) "album" else "track"} scan\u2026"
                scope.launch {
                    serverMessage = try {
                        withContext(Dispatchers.IO) {
                            SyncClient().triggerRemoteReplayGainScan(u, t, albumScan = albumScan)
                        }
                    } catch (e: Exception) {
                        "PC scan failed: ${e.message}"
                    }
                }
            }) { Text("Scan ReplayGain on PC Server") }

            serverMessage?.let {
                Text(it, style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
            }
            syncStatus?.let {
                Text(it, style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
            }
            if (library.lastSyncEpochMs > 0L) {
                val fmt = remember { SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.getDefault()) }
                Text(
                    text = "Last sync: ${fmt.format(Date(library.lastSyncEpochMs))}",
                    style = MaterialTheme.typography.bodySmall,
                    color = BarkBarkColors.TextMuted,
                )
            }

            SwitchRow(
                label = "Passive background sync",
                checked = settings.autoSyncEnabled,
                onCheckedChange = { on ->
                    app.settingsStore.update { it.copy(autoSyncEnabled = on) }
                    SyncWorker.schedule(context, app.settingsStore.current)
                },
            )
            SwitchRow(
                label = "Sync on Wi-Fi only",
                checked = settings.wifiOnlySync,
                onCheckedChange = { on ->
                    app.settingsStore.update { it.copy(wifiOnlySync = on) }
                    SyncWorker.schedule(context, app.settingsStore.current)
                },
            )
            Row(
                Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text("Every:", style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
                listOf(1, 3, 6, 12).forEach { hrs ->
                    FilterChip(
                        selected = settings.syncIntervalHours == hrs,
                        onClick = {
                            app.settingsStore.update { it.copy(syncIntervalHours = hrs) }
                            SyncWorker.schedule(context, app.settingsStore.current)
                        },
                        label = { Text("${hrs}h") },
                    )
                }
            }
        }

        // 2. ReplayGain (collapsible)
        var rgExpanded by remember { mutableStateOf(false) }
        var showAutoHelp by remember { mutableStateOf(false) }
        val modeSummary = when (settings.replayGain.mode) {
            ReplayGainMode.OFF -> "Off"
            ReplayGainMode.TRACK -> "Track"
            ReplayGainMode.ALBUM -> "Album"
            ReplayGainMode.AUTO -> "Auto"
        }
        CollapsibleSettingsCard(
            title = "ReplayGain",
            summary = modeSummary,
            expanded = rgExpanded,
            onToggle = { rgExpanded = !rgExpanded },
        ) {
            Row(
                Modifier
                    .fillMaxWidth()
                    .horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                ReplayGainMode.entries.forEach { mode ->
                    val chipLabel = when (mode) {
                        ReplayGainMode.OFF -> "Off"
                        ReplayGainMode.TRACK -> "Track (recommended)"
                        ReplayGainMode.ALBUM -> "Album"
                        ReplayGainMode.AUTO -> "Auto"
                    }
                    FilterChip(
                        selected = settings.replayGain.mode == mode,
                        onClick = {
                            app.settingsStore.update { it.copy(replayGain = it.replayGain.copy(mode = mode)) }
                        },
                        label = { Text(chipLabel) },
                    )
                }
                Box(
                    modifier = Modifier
                        .size(28.dp)
                        .clip(CircleShape)
                        .background(
                            if (showAutoHelp) BarkBarkColors.Accent.copy(alpha = 0.2f)
                            else BarkBarkColors.Background,
                        )
                        .border(
                            1.dp,
                            if (showAutoHelp) BarkBarkColors.Accent else BarkBarkColors.Border,
                            CircleShape,
                        )
                        .clickable { showAutoHelp = !showAutoHelp },
                    contentAlignment = Alignment.Center,
                ) {
                    Text(
                        text = "?",
                        style = MaterialTheme.typography.labelMedium,
                        fontWeight = FontWeight.Bold,
                        color = if (showAutoHelp) BarkBarkColors.Accent else BarkBarkColors.TextMuted,
                    )
                }
            }

            if (showAutoHelp) {
                Surface(
                    color = BarkBarkColors.Background,
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier
                        .fillMaxWidth()
                        .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(10.dp)),
                ) {
                    Text(
                        text = "Auto uses Album gain when playing in order and switches to Track gain when Shuffle is on (falling back to whichever tag the file has).",
                        style = MaterialTheme.typography.bodySmall,
                        color = BarkBarkColors.TextMuted,
                        modifier = Modifier.padding(10.dp),
                    )
                }
            }

            DbSliderRow(
                label = "Preamp (with RG)",
                valueDb = settings.replayGain.preampWithRgDb,
                onChange = { v ->
                    app.settingsStore.update { it.copy(replayGain = it.replayGain.copy(preampWithRgDb = v)) }
                },
            )
            DbSliderRow(
                label = "Preamp (without RG)",
                valueDb = settings.replayGain.preampWithoutRgDb,
                onChange = { v ->
                    app.settingsStore.update { it.copy(replayGain = it.replayGain.copy(preampWithoutRgDb = v)) }
                },
            )
            SwitchRow(
                label = "Prevent clipping (peak limit)",
                checked = settings.replayGain.preventClipping,
                onCheckedChange = { on ->
                    app.settingsStore.update { it.copy(replayGain = it.replayGain.copy(preventClipping = on)) }
                },
            )
            HorizontalDivider(color = BarkBarkColors.Border)

            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(
                    text = "ReplayGain works by looking at the tags inside file metadata. If you want it to work, you have to scan for the type you want to use and apply the tags.",
                    style = MaterialTheme.typography.bodySmall,
                    color = BarkBarkColors.TextPrimary,
                )
                Text(
                    text = "Note: It will take a long time on mobile phones, so tagging on PC is recommended.",
                    style = MaterialTheme.typography.bodySmall,
                    color = BarkBarkColors.TextMuted,
                )
            }

            // Grouped Scan section with a clean segmented toggle + equal-width action buttons
            Surface(
                color = BarkBarkColors.Background,
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(12.dp)),
            ) {
                Column(
                    modifier = Modifier.padding(12.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        Text(
                            text = "Scan type:",
                            style = MaterialTheme.typography.labelLarge,
                            color = BarkBarkColors.TextPrimary,
                        )
                        Row(
                            modifier = Modifier
                                .weight(1f)
                                .clip(RoundedCornerShape(10.dp))
                                .background(BarkBarkColors.Surface)
                                .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(10.dp))
                                .padding(3.dp),
                        ) {
                            val trackSelected = !settings.replayGain.scanAlbumGain
                            Box(
                                modifier = Modifier
                                    .weight(1f)
                                    .clip(RoundedCornerShape(8.dp))
                                    .background(if (trackSelected) BarkBarkColors.Accent else Color.Transparent)
                                    .clickable {
                                        app.settingsStore.update {
                                            it.copy(replayGain = it.replayGain.copy(scanAlbumGain = false))
                                        }
                                    }
                                    .padding(vertical = 8.dp),
                                contentAlignment = Alignment.Center,
                            ) {
                                Text(
                                    text = "Track scan",
                                    style = MaterialTheme.typography.labelMedium,
                                    fontWeight = if (trackSelected) FontWeight.SemiBold else FontWeight.Normal,
                                    color = if (trackSelected) Color.White else BarkBarkColors.TextMuted,
                                )
                            }
                            Box(
                                modifier = Modifier
                                    .weight(1f)
                                    .clip(RoundedCornerShape(8.dp))
                                    .background(if (!trackSelected) BarkBarkColors.Accent else Color.Transparent)
                                    .clickable {
                                        app.settingsStore.update {
                                            it.copy(replayGain = it.replayGain.copy(scanAlbumGain = true))
                                        }
                                    }
                                    .padding(vertical = 8.dp),
                                contentAlignment = Alignment.Center,
                            ) {
                                Text(
                                    text = "Album scan",
                                    style = MaterialTheme.typography.labelMedium,
                                    fontWeight = if (!trackSelected) FontWeight.SemiBold else FontWeight.Normal,
                                    color = if (!trackSelected) Color.White else BarkBarkColors.TextMuted,
                                )
                            }
                        }
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        if (scanBusy) {
                            OutlinedButton(
                                onClick = onCancelScan,
                                modifier = Modifier.fillMaxWidth(),
                            ) { Text("Cancel Scan") }
                        } else {
                            Button(
                                onClick = { onScanDevice(false) },
                                modifier = Modifier.weight(1f),
                                colors = ButtonDefaults.buttonColors(containerColor = BarkBarkColors.Accent),
                            ) { Text("Scan Missing") }
                            OutlinedButton(
                                onClick = { onScanDevice(true) },
                                modifier = Modifier.weight(1f),
                            ) { Text("Rescan All") }
                        }
                    }

                    scanStatus?.let {
                        Text(it, style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
                    }
                }
            }
        }

        // 2b. Pause after track (collapsible)
        var delayExpanded by remember { mutableStateOf(false) }
        CollapsibleSettingsCard(
            title = "Pause after track",
            summary = if (liveDelay.active) {
                "Next in ${TrackDelaySettings.formatCountdown(liveDelay.remainingSeconds)}"
            } else {
                settings.trackDelay.summary()
            },
            expanded = delayExpanded,
            onToggle = { delayExpanded = !delayExpanded },
        ) {
            TrackDelayControls(
                settings = settings.trackDelay,
                liveDelay = liveDelay,
                onUpdate = { next -> app.settingsStore.update { it.copy(trackDelay = next) } },
                onPlayNow = { app.onPlayNowTrackDelay?.invoke() },
                onCancelWait = { app.onCancelTrackDelay?.invoke() },
            )
        }

        // 2c. Album Covers (collapsible)
        var coversExpanded by remember { mutableStateOf(false) }
        val coverStats = remember(coverRevision, coverBusy) { app.coverArtStore.getCacheStats() }
        val coversSummary = buildList {
            if (settings.swipeArtworkToSkip) add("Swipe on")
            if (settings.scrapeAlbumCovers) add("Web on") else add("Web off")
        }.joinToString(" \u2022 ")
        CollapsibleSettingsCard(
            title = "Album Covers",
            summary = coversSummary,
            expanded = coversExpanded,
            onToggle = { coversExpanded = !coversExpanded },
        ) {
            SwitchRow(
                label = "Swipe album cover to change track",
                checked = settings.swipeArtworkToSkip,
                onCheckedChange = { on ->
                    app.settingsStore.update { it.copy(swipeArtworkToSkip = on) }
                },
            )
            SwitchRow(
                label = "Scrape album covers from the internet",
                checked = settings.scrapeAlbumCovers,
                onCheckedChange = { on ->
                    app.settingsStore.update { it.copy(scrapeAlbumCovers = on) }
                },
            )
            Text(
                text = "Uses embedded file artwork first. When enabled, missing covers are looked up via iTunes Search and MusicBrainz Cover Art Archive (no API key) and cached privately inside the app.",
                style = MaterialTheme.typography.bodySmall,
                color = BarkBarkColors.TextMuted,
            )
            Surface(
                color = BarkBarkColors.Background,
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(12.dp)),
            ) {
                Column(
                    modifier = Modifier.padding(12.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Text(
                        text = "Cached covers: ${coverStats.fileCount} (${formatBytes(coverStats.totalBytes)})",
                        style = MaterialTheme.typography.bodySmall,
                        color = BarkBarkColors.TextPrimary,
                    )
                    if (coverBusy) {
                        LinearProgressIndicator(
                            progress = { coverFraction.coerceIn(0f, 1f) },
                            modifier = Modifier.fillMaxWidth(),
                            color = BarkBarkColors.Accent,
                        )
                        OutlinedButton(
                            onClick = onCancelCoverScrape,
                            modifier = Modifier.fillMaxWidth(),
                        ) { Text("Cancel Fetch") }
                    } else {
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            Button(
                                onClick = { onScrapeCovers(false) },
                                enabled = library.tracks.isNotEmpty() && !folderBusy,
                                modifier = Modifier.weight(1f),
                                colors = ButtonDefaults.buttonColors(containerColor = BarkBarkColors.Accent),
                            ) { Text("Fetch Missing") }
                            OutlinedButton(
                                onClick = { onScrapeCovers(true) },
                                enabled = library.tracks.isNotEmpty() && !folderBusy,
                                modifier = Modifier.weight(1f),
                            ) { Text("Rescrape All") }
                        }
                        if (coverStats.fileCount > 0) {
                            TextButton(
                                onClick = onClearCoverCache,
                                contentPadding = PaddingValues(horizontal = 4.dp, vertical = 2.dp),
                            ) {
                                Text("Clear cached covers", color = BarkBarkColors.TextMuted)
                            }
                        }
                    }
                    coverStatus?.let {
                        Text(it, style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
                    }
                }
            }
        }

        // 3. Bluetooth Auto-Play
        SettingsCard("Bluetooth Auto-Play") {
            SwitchRow(
                label = "Auto-play when Bluetooth audio connects",
                checked = settings.bluetoothAutoPlay,
                onCheckedChange = { on ->
                    app.settingsStore.update { it.copy(bluetoothAutoPlay = on) }
                },
            )
            if (needsBtPermission) {
                OutlinedButton(onClick = onRequestBluetoothPermission) {
                    Text("Grant Bluetooth Permission")
                }
            }
            OutlinedTextField(
                value = btFilter,
                onValueChange = {
                    btFilter = it
                    app.settingsStore.update { s -> s.copy(bluetoothDeviceFilter = it) }
                },
                label = { Text("Device name filter (optional, comma-separated)") },
                placeholder = { Text("Leave blank for any audio device") },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
        }

        // 4. BarkBark Self-Updater (GitHub Releases + private-repo token UI)
        SettingsCard("Updates") {
            Row(
                Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(
                    text = "Version v${app.updateManager.currentVersion}",
                    style = MaterialTheme.typography.bodyMedium,
                    color = BarkBarkColors.TextPrimary,
                )
                OutlinedButton(onClick = { app.updateManager.checkNow() }) {
                    Text("Check for updates")
                }
            }
            HorizontalDivider(color = BarkBarkColors.Border)
            GitHubTokenSection(app.updateManager)
        }
    }
}

@Composable
private fun CollapsibleSettingsCard(
    title: String,
    summary: String? = null,
    expanded: Boolean,
    onToggle: () -> Unit,
    content: @Composable () -> Unit,
) {
    Surface(
        color = BarkBarkColors.Surface,
        shape = RoundedCornerShape(14.dp),
        modifier = Modifier
            .fillMaxWidth()
            .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(14.dp)),
    ) {
        Column(
            modifier = Modifier.padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable(onClick = onToggle)
                    .padding(vertical = 2.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Text(
                    text = title,
                    style = MaterialTheme.typography.titleMedium,
                    color = BarkBarkColors.TextHeading,
                    fontWeight = FontWeight.SemiBold,
                )
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    if (!expanded && !summary.isNullOrBlank()) {
                        Text(
                            text = summary,
                            style = MaterialTheme.typography.bodySmall,
                            color = BarkBarkColors.TextMuted,
                        )
                    }
                    Text(
                        text = if (expanded) "\u25B4" else "\u25BE",
                        style = MaterialTheme.typography.titleMedium,
                        color = BarkBarkColors.TextMuted,
                    )
                }
            }
            if (expanded) {
                content()
            }
        }
    }
}

@Composable
private fun SettingsCard(
    title: String,
    content: @Composable () -> Unit,
) {
    Surface(
        color = BarkBarkColors.Surface,
        shape = RoundedCornerShape(14.dp),
        modifier = Modifier
            .fillMaxWidth()
            .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(14.dp)),
    ) {
        Column(
            modifier = Modifier.padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.titleMedium,
                color = BarkBarkColors.TextHeading,
                fontWeight = FontWeight.SemiBold,
            )
            content()
        }
    }
}

@Composable
private fun SwitchRow(
    label: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable { onCheckedChange(!checked) }
            .padding(vertical = 2.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.bodyMedium,
            color = BarkBarkColors.TextPrimary,
            modifier = Modifier.weight(1f).padding(end = 12.dp),
        )
        Switch(checked = checked, onCheckedChange = onCheckedChange)
    }
}

@Composable
private fun DbSliderRow(
    label: String,
    valueDb: Float,
    onChange: (Float) -> Unit,
) {
    Column(Modifier.fillMaxWidth()) {
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
            Text(label, style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextPrimary)
            val sign = if (valueDb >= 0f) "+" else ""
            Text(
                text = "$sign${String.format(Locale.US, "%.1f", valueDb)} dB",
                style = MaterialTheme.typography.labelMedium,
                color = BarkBarkColors.Accent,
            )
        }
        Slider(
            value = valueDb,
            onValueChange = { onChange((it * 2f).roundToInt() / 2f) },
            valueRange = -15f..15f,
            colors = SliderDefaults.colors(
                thumbColor = BarkBarkColors.Accent,
                activeTrackColor = BarkBarkColors.Accent,
                inactiveTrackColor = BarkBarkColors.Border,
            ),
        )
    }
}

@Composable
private fun TrackDelayDialog(
    settings: TrackDelaySettings,
    liveDelay: TrackDelayState,
    onUpdate: (TrackDelaySettings) -> Unit,
    onPlayNow: () -> Unit,
    onCancelWait: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = BarkBarkColors.Surface,
        titleContentColor = BarkBarkColors.TextHeading,
        textContentColor = BarkBarkColors.TextPrimary,
        title = {
            Column {
                Text("Pause after track", fontWeight = FontWeight.SemiBold)
                Text(
                    text = settings.summary(),
                    style = MaterialTheme.typography.bodySmall,
                    color = if (settings.enabled) BarkBarkColors.Accent else BarkBarkColors.TextMuted,
                )
            }
        },
        text = {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                TrackDelayControls(
                    settings = settings,
                    liveDelay = liveDelay,
                    onUpdate = onUpdate,
                    onPlayNow = onPlayNow,
                    onCancelWait = onCancelWait,
                )
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) { Text("Close") }
        },
    )
}

@Composable
private fun TrackDelayControls(
    settings: TrackDelaySettings,
    liveDelay: TrackDelayState,
    onUpdate: (TrackDelaySettings) -> Unit,
    onPlayNow: () -> Unit,
    onCancelWait: () -> Unit,
) {
    var fixedText by remember(settings.delaySeconds) { mutableStateOf(settings.delaySeconds.toString()) }
    var minText by remember(settings.randomMinSeconds) { mutableStateOf(settings.randomMinSeconds.toString()) }
    var maxText by remember(settings.randomMaxSeconds) { mutableStateOf(settings.randomMaxSeconds.toString()) }

    SwitchRow(
        label = "Pause after each track",
        checked = settings.enabled,
        onCheckedChange = { on -> onUpdate(settings.copy(enabled = on)) },
    )

    if (liveDelay.active) {
        Surface(
            color = BarkBarkColors.Background,
            shape = RoundedCornerShape(10.dp),
            modifier = Modifier
                .fillMaxWidth()
                .border(1.dp, BarkBarkColors.Accent, RoundedCornerShape(10.dp)),
        ) {
            Row(
                modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Text(
                    text = "Next in ${TrackDelaySettings.formatCountdown(liveDelay.remainingSeconds)}",
                    style = MaterialTheme.typography.bodyMedium,
                    color = BarkBarkColors.Accent,
                    fontWeight = FontWeight.SemiBold,
                    modifier = Modifier.weight(1f),
                )
                Button(
                    onClick = onPlayNow,
                    colors = ButtonDefaults.buttonColors(containerColor = BarkBarkColors.Accent),
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp),
                ) { Text("Play Now") }
                OutlinedButton(
                    onClick = onCancelWait,
                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 4.dp),
                ) { Text("Stop") }
            }
        }
    }

    // Fixed delay card
    Surface(
        color = BarkBarkColors.Background,
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier
            .fillMaxWidth()
            .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(12.dp)),
    ) {
        Column(
            modifier = Modifier.padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text(
                text = "Fixed delay",
                style = MaterialTheme.typography.labelLarge,
                color = if (!settings.randomEnabled) BarkBarkColors.TextHeading else BarkBarkColors.TextMuted,
            )
            OutlinedTextField(
                value = fixedText,
                onValueChange = { raw ->
                    val digits = raw.filter { it.isDigit() }
                    fixedText = digits
                    digits.toIntOrNull()?.let { v ->
                        onUpdate(settings.copy(delaySeconds = TrackDelaySettings.clampSeconds(v)))
                    }
                },
                enabled = !settings.randomEnabled,
                singleLine = true,
                label = { Text("Seconds (0–3600)") },
                keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                modifier = Modifier.fillMaxWidth(),
            )
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                TrackDelaySettings.PRESET_SECONDS.forEach { sec ->
                    val active = settings.delaySeconds == sec && !settings.randomEnabled
                    Box(
                        modifier = Modifier
                            .weight(1f)
                            .clip(RoundedCornerShape(999.dp))
                            .background(
                                when {
                                    active -> BarkBarkColors.Accent
                                    settings.randomEnabled -> BarkBarkColors.Surface.copy(alpha = 0.5f)
                                    else -> BarkBarkColors.Surface
                                },
                            )
                            .border(
                                1.dp,
                                if (active) BarkBarkColors.Accent else BarkBarkColors.Border,
                                RoundedCornerShape(999.dp),
                            )
                            .then(
                                if (!settings.randomEnabled) {
                                    Modifier.clickable {
                                        fixedText = sec.toString()
                                        onUpdate(settings.copy(delaySeconds = sec))
                                    }
                                } else {
                                    Modifier
                                },
                            )
                            .padding(vertical = 8.dp),
                        contentAlignment = Alignment.Center,
                    ) {
                        Text(
                            text = TrackDelaySettings.formatSeconds(sec),
                            style = MaterialTheme.typography.labelMedium,
                            fontWeight = FontWeight.SemiBold,
                            color = when {
                                active -> Color.White
                                settings.randomEnabled -> BarkBarkColors.TextMuted.copy(alpha = 0.5f)
                                else -> BarkBarkColors.TextHeading
                            },
                        )
                    }
                }
            }
        }
    }

    // Random delay card
    Surface(
        color = BarkBarkColors.Background,
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier
            .fillMaxWidth()
            .border(1.dp, BarkBarkColors.Border, RoundedCornerShape(12.dp)),
    ) {
        Column(
            modifier = Modifier.padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Column(Modifier.weight(1f)) {
                    Text(
                        text = "Random delay",
                        style = MaterialTheme.typography.labelLarge,
                        color = BarkBarkColors.TextHeading,
                    )
                    Text(
                        text = "New pick for every track",
                        style = MaterialTheme.typography.bodySmall,
                        color = BarkBarkColors.TextMuted,
                    )
                }
                Switch(
                    checked = settings.randomEnabled,
                    onCheckedChange = { on -> onUpdate(settings.copy(randomEnabled = on)) },
                )
            }
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                OutlinedTextField(
                    value = minText,
                    onValueChange = { raw ->
                        val digits = raw.filter { it.isDigit() }
                        minText = digits
                        val mn = digits.toIntOrNull() ?: return@OutlinedTextField
                        val mx = maxText.toIntOrNull() ?: settings.randomMaxSeconds
                        if (mn <= mx) {
                            onUpdate(settings.copy(randomMinSeconds = TrackDelaySettings.clampSeconds(mn)))
                        }
                    },
                    enabled = settings.randomEnabled,
                    singleLine = true,
                    label = { Text("Min (s)") },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    modifier = Modifier.weight(1f),
                )
                Text("to", style = MaterialTheme.typography.bodySmall, color = BarkBarkColors.TextMuted)
                OutlinedTextField(
                    value = maxText,
                    onValueChange = { raw ->
                        val digits = raw.filter { it.isDigit() }
                        maxText = digits
                        val mx = digits.toIntOrNull() ?: return@OutlinedTextField
                        val mn = minText.toIntOrNull() ?: settings.randomMinSeconds
                        if (mx >= mn) {
                            onUpdate(settings.copy(randomMaxSeconds = TrackDelaySettings.clampSeconds(mx)))
                        }
                    },
                    enabled = settings.randomEnabled,
                    singleLine = true,
                    label = { Text("Max (s)") },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    modifier = Modifier.weight(1f),
                )
            }
        }
    }

    Text(
        text = "Changes save automatically.",
        style = MaterialTheme.typography.bodySmall,
        color = BarkBarkColors.TextMuted,
    )
}

private fun formatDuration(ms: Long): String {
    if (ms <= 0L) return "0:00"
    val totalSec = ms / 1000L
    val min = totalSec / 60L
    val sec = totalSec % 60L
    return "%d:%02d".format(min, sec)
}

private fun formatBytes(bytes: Long): String {
    if (bytes < 1024L) return "$bytes B"
    val kb = bytes / 1024.0
    if (kb < 1024.0) return String.format(Locale.US, "%.1f KB", kb)
    val mb = kb / 1024.0
    if (mb < 1024.0) return String.format(Locale.US, "%.1f MB", mb)
    val gb = mb / 1024.0
    return String.format(Locale.US, "%.2f GB", gb)
}
