package com.barkbark.musicplayer.data

import com.barkbark.musicplayer.model.LibrarySnapshot
import com.barkbark.musicplayer.model.PlayerSettings
import com.barkbark.musicplayer.model.Playlist
import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.Track
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File

class StarAndUserPlaylistsTest {

    @get:Rule
    val tmp = TemporaryFolder()

    @Test
    fun quickStarDefaultsToFavoritesRemembersLatestPlaylistSupportsRenameAndStarredFilter() {
        val storeRoot = tmp.newFolder("star_store")
        val musicDir = File(storeRoot, "music").apply { mkdirs() }
        val f1 = File(musicDir, "t1.mp3").apply { writeBytes("111".toByteArray()) }
        val f2 = File(musicDir, "t2.mp3").apply { writeBytes("222".toByteArray()) }
        val f3 = File(musicDir, "t3.mp3").apply { writeBytes("333".toByteArray()) }

        val store = LibraryStore(storeRoot)
        store.saveLibrary(
            tracks = listOf(
                Track("t1", "Song One", "Artist", "Album", "t1.mp3", f1.absolutePath, 3L, 1.0),
                Track("t2", "Song Two", "Artist", "Album", "t2.mp3", f2.absolutePath, 3L, 2.0),
                Track("t3", "Song Three", "Artist", "Album", "t3.mp3", f3.absolutePath, 3L, 3.0),
            ),
            playlists = listOf(Playlist("pc_pl", "PC Chill", listOf("t1", "t3"))),
            syncEpochMs = 100L,
        )

        // Default user playlist is Favorites
        assertEquals(1, store.current.userPlaylists.size)
        assertEquals(PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID, store.current.userPlaylists[0].id)
        assertEquals("Favorites", store.current.userPlaylists[0].name)

        // 1. Tapping star on t1 adds to Favorites by default (fast < 100ms reaction)
        var lastUsedPlaylistId = PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID
        val t0 = System.nanoTime()
        val res1 = store.toggleQuickStar("t1", lastUsedPlaylistId)
        val elapsedMs = (System.nanoTime() - t0) / 1_000_000L
        assertTrue("toggleQuickStar took ${elapsedMs}ms (> 100ms)", elapsedMs < 100L)

        assertTrue(res1.added)
        assertEquals("Favorites", res1.playlist.name)
        assertTrue(store.current.isTrackStarred("t1"))
        assertEquals(listOf("t1"), store.current.tracksForPlaylist(LibrarySnapshot.STARRED_TRACKS_PLAYLIST_ID).map { it.id })

        // 2. Rename Favorites -> "Gym Mix", create second playlist "Late Night" via hold-picker, and make it latest used
        val renamed = store.renameUserPlaylist(PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID, "Gym Mix")
        assertEquals("Gym Mix", renamed?.name)

        val lateNight = store.createUserPlaylist("Late Night", initialTrackId = "t2")
        lastUsedPlaylistId = lateNight.id
        assertTrue(store.current.isTrackStarred("t2"))

        // 3. Next quick star tap on t3 automatically adds to latest used playlist ("Late Night") like YouTube
        val res3 = store.toggleQuickStar("t3", lastUsedPlaylistId)
        assertTrue(res3.added)
        assertEquals(lateNight.id, res3.playlist.id)
        assertEquals(listOf("t2", "t3"), store.current.tracksForPlaylist(lateNight.id).map { it.id })
        assertEquals(listOf("t1"), store.current.tracksForPlaylist(PlayerSettings.DEFAULT_FAVS_PLAYLIST_ID).map { it.id })

        // 4. Starred filter shows union of all starred tracks across user playlists (t1, t2, t3)
        assertEquals(
            listOf("t1", "t2", "t3"),
            store.current.tracksForPlaylist(LibrarySnapshot.STARRED_TRACKS_PLAYLIST_ID).map { it.id },
        )

        // 5. Tapping star on an already-starred track (t2) unstars it cleanly
        val unstar2 = store.toggleQuickStar("t2", lastUsedPlaylistId)
        assertFalse(unstar2.added)
        assertFalse(store.current.isTrackStarred("t2"))
        assertEquals(listOf("t3"), store.current.tracksForPlaylist(lateNight.id).map { it.id })

        // 6. Persists across fresh LibraryStore reload and PC re-syncs
        val reloaded = LibraryStore(storeRoot)
        assertEquals(listOf("Gym Mix", "Late Night"), reloaded.current.userPlaylists.map { it.name })
        assertEquals(
            listOf("t1", "t3"),
            reloaded.current.tracksForPlaylist(LibrarySnapshot.STARRED_TRACKS_PLAYLIST_ID).map { it.id },
        )

        // 7. Track-only ReplayGain override merge preserves any existing albumGainDb
        reloaded.saveReplayGainOverrides(
            mapOf("t1" to ReplayGainInfo(trackGainDb = -5.0f, trackPeak = 0.8f, albumGainDb = -3.5f, albumPeak = 0.9f)),
        )
        reloaded.saveReplayGainOverrides(
            mapOf("t1" to ReplayGainInfo(trackGainDb = -6.2f, trackPeak = 0.85f, albumGainDb = null, albumPeak = null)),
        )
        val rgAfter = reloaded.current.trackById["t1"]?.replayGain!!
        assertEquals(-6.2f, rgAfter.trackGainDb!!, 0.01f)
        assertEquals(-3.5f, rgAfter.albumGainDb!!, 0.01f)
    }
}
