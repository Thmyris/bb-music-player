package com.barkbark.musicplayer.playback

import android.net.Uri
import androidx.media3.common.MediaItem
import androidx.media3.common.MediaMetadata
import com.barkbark.musicplayer.model.LibrarySnapshot
import com.barkbark.musicplayer.model.Playlist
import com.barkbark.musicplayer.model.Track
import java.io.File

/**
 * Builds the Media3 / Android Auto browse hierarchy and playable [MediaItem] objects
 * from a [LibrarySnapshot].
 */
object MediaTreeBuilder {

    const val ROOT_ID = "bb_root"
    const val NODE_ALL_TRACKS = "bb_all_tracks"
    const val NODE_STARRED_TRACKS = "bb_starred_tracks"
    const val NODE_PLAYLISTS = "bb_playlists"
    const val PLAYLIST_PREFIX = "bb_pl:"

    fun rootItem(): MediaItem = browsableItem(
        id = ROOT_ID,
        title = "BarkBark Music Player",
        mediaType = MediaMetadata.MEDIA_TYPE_FOLDER_MIXED,
    )

    fun getChildren(parentId: String, snapshot: LibrarySnapshot): List<MediaItem> = when {
        parentId == ROOT_ID -> listOf(
            browsableItem(
                id = NODE_ALL_TRACKS,
                title = "All Tracks (${snapshot.tracks.size})",
                mediaType = MediaMetadata.MEDIA_TYPE_FOLDER_MIXED,
            ),
            browsableItem(
                id = NODE_STARRED_TRACKS,
                title = "Starred (${snapshot.starredTrackIds.size})",
                mediaType = MediaMetadata.MEDIA_TYPE_FOLDER_MIXED,
            ),
            browsableItem(
                id = NODE_PLAYLISTS,
                title = "Playlists (${snapshot.allPlaylists.size})",
                mediaType = MediaMetadata.MEDIA_TYPE_FOLDER_PLAYLISTS,
            ),
        )
        parentId == NODE_ALL_TRACKS -> snapshot.tracks.map { trackToMediaItem(it) }
        parentId == NODE_STARRED_TRACKS ->
            snapshot.tracksForPlaylist(LibrarySnapshot.STARRED_TRACKS_PLAYLIST_ID).map { trackToMediaItem(it) }
        parentId == NODE_PLAYLISTS -> snapshot.allPlaylists.map { playlistToBrowsableItem(it) }
        parentId.startsWith(PLAYLIST_PREFIX) -> {
            val plId = parentId.removePrefix(PLAYLIST_PREFIX)
            snapshot.tracksForPlaylist(plId).map { trackToMediaItem(it) }
        }
        else -> emptyList()
    }

    fun getItem(mediaId: String, snapshot: LibrarySnapshot): MediaItem? = when {
        mediaId == ROOT_ID -> rootItem()
        mediaId == NODE_ALL_TRACKS -> browsableItem(
            NODE_ALL_TRACKS,
            "All Tracks",
            MediaMetadata.MEDIA_TYPE_FOLDER_MIXED,
        )
        mediaId == NODE_STARRED_TRACKS -> browsableItem(
            NODE_STARRED_TRACKS,
            "Starred",
            MediaMetadata.MEDIA_TYPE_FOLDER_MIXED,
        )
        mediaId == NODE_PLAYLISTS -> browsableItem(
            NODE_PLAYLISTS,
            "Playlists",
            MediaMetadata.MEDIA_TYPE_FOLDER_PLAYLISTS,
        )
        mediaId.startsWith(PLAYLIST_PREFIX) -> {
            val plId = mediaId.removePrefix(PLAYLIST_PREFIX)
            snapshot.allPlaylists.firstOrNull { it.id == plId }?.let { playlistToBrowsableItem(it) }
        }
        else -> snapshot.trackById[mediaId]?.let { trackToMediaItem(it) }
    }

    fun trackToMediaItem(track: Track): MediaItem {
        val metadata = MediaMetadata.Builder()
            .setTitle(track.title.ifBlank { track.relativePath.substringAfterLast('/') })
            .setArtist(track.artist.ifBlank { null })
            .setAlbumTitle(track.album.ifBlank { null })
            .setIsBrowsable(false)
            .setIsPlayable(true)
            .setMediaType(MediaMetadata.MEDIA_TYPE_MUSIC)
            .build()

        val uri = if (track.localPath.startsWith("content://")) {
            Uri.parse(track.localPath)
        } else {
            Uri.fromFile(File(track.localPath))
        }

        return MediaItem.Builder()
            .setMediaId(track.id)
            .setUri(uri)
            .setMediaMetadata(metadata)
            .build()
    }

    private fun playlistToBrowsableItem(playlist: Playlist): MediaItem = browsableItem(
        id = "$PLAYLIST_PREFIX${playlist.id}",
        title = "${playlist.name} (${playlist.trackIds.size})",
        mediaType = MediaMetadata.MEDIA_TYPE_PLAYLIST,
    )

    private fun browsableItem(id: String, title: String, mediaType: Int): MediaItem {
        val metadata = MediaMetadata.Builder()
            .setTitle(title)
            .setIsBrowsable(true)
            .setIsPlayable(false)
            .setMediaType(mediaType)
            .build()
        return MediaItem.Builder()
            .setMediaId(id)
            .setMediaMetadata(metadata)
            .build()
    }
}
