package com.barkbark.musicplayer.data

import com.barkbark.musicplayer.model.Playlist
import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.Track
import com.barkbark.musicplayer.sync.SyncClient
import com.sun.net.httpserver.HttpServer
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.net.InetSocketAddress

class MusicFolderManagerTest {

    @get:Rule
    val tmp = TemporaryFolder()

    @Test
    fun chooseFolderIndexesExistingMusicAndPlaylistsWithoutTouchingOldFolder() {
        val storeRoot = tmp.newFolder("store")
        val oldDir = File(storeRoot, "music").apply { mkdirs() }
        val oldTrackFile = File(oldDir, "old.mp3").apply { writeBytes("OLD-BYTES".toByteArray()) }

        val store = LibraryStore(storeRoot)
        store.saveLibrary(
            tracks = listOf(
                Track(
                    id = "old1",
                    title = "Old Song",
                    artist = "Old Artist",
                    album = "Old Album",
                    relativePath = "old.mp3",
                    localPath = oldTrackFile.absolutePath,
                    size = oldTrackFile.length(),
                    mtime = 1700000000.0,
                ),
            ),
            playlists = emptyList(),
            syncEpochMs = 100L,
        )

        // Prepare a new user-chosen folder already containing 2 songs in an album subfolder + .m3u8 playlist
        val chosenDir = tmp.newFolder("chosen_music")
        val albumDir = File(chosenDir, "Synthwave").apply { mkdirs() }
        val s1 = File(albumDir, "01 - Dawn.flac").apply { writeBytes("FLAC-ONE-DATA".toByteArray()) }
        val s2 = File(albumDir, "02 - Dusk.mp3").apply { writeBytes("MP3-TWO-DATA".toByteArray()) }
        File(chosenDir, "NightDrive.m3u8").writeText("#EXTM3U\nSynthwave/02 - Dusk.mp3\nSynthwave/01 - Dawn.flac\n")

        val chosenBackend = FileDirectoryBackend(chosenDir, isDefault = false)
        val t0 = System.nanoTime()
        val res = MusicFolderManager.chooseFolder(chosenBackend, store)
        val elapsedMs = (System.nanoTime() - t0) / 1_000_000L
        assertTrue("chooseFolder took ${elapsedMs}ms (> 100ms budget)", elapsedMs < 100L)

        assertEquals(2, res.trackCount)
        assertEquals(2, store.current.tracks.size)
        // Old folder's file was NOT deleted when choosing (not moving)
        assertTrue(oldTrackFile.isFile)
        assertTrue(store.current.tracks.any { it.localPath == s1.absolutePath && it.album == "Synthwave" })
        assertTrue(store.current.tracks.any { it.localPath == s2.absolutePath && it.title == "02 - Dusk" })

        val m3uPlaylist = store.current.playlists.firstOrNull { it.name == "NightDrive" }
        assertTrue(m3uPlaylist != null && m3uPlaylist.trackIds.size == 2)
    }

    @Test
    fun moveMusicFolderMovesAllTracksPreservesMetadataAndCleansSource() {
        val storeRoot = tmp.newFolder("store_move")
        val srcDir = File(storeRoot, "music").apply { mkdirs() }
        val destDir = tmp.newFolder("dest_music")

        // Simulate legacy flat-named file in default storage + nested track + extra untracked audio file
        val bytesA = ByteArray(40_000) { (it % 251).toByte() }
        val bytesB = ByteArray(55_000) { ((it * 3) % 251).toByte() }
        val bytesExtra = "EXTRA-UNTRACKED-WAV".toByteArray()

        val srcFileA = File(srcDir, "t1.flac").apply { writeBytes(bytesA) }
        val srcSub = File(srcDir, "Album B").apply { mkdirs() }
        val srcFileB = File(srcSub, "02_SongB.mp3").apply { writeBytes(bytesB) }
        val srcExtra = File(srcSub, "03_Bonus.wav").apply { writeBytes(bytesExtra) }

        val store = LibraryStore(storeRoot)
        store.saveReplayGainOverrides(
            mapOf("t1" to ReplayGainInfo(trackGainDb = -6.4f, trackPeak = 0.92f, source = "scanned-android")),
        )
        store.saveLibrary(
            tracks = listOf(
                Track(
                    id = "t1",
                    title = "First Song",
                    artist = "BarkBark",
                    album = "Album A",
                    relativePath = "Album A/01_SongA.flac",
                    localPath = srcFileA.absolutePath,
                    size = bytesA.size.toLong(),
                    mtime = 1700000100.0,
                ),
                Track(
                    id = "t2",
                    title = "Second Song",
                    artist = "BarkBark",
                    album = "Album B",
                    relativePath = "Album B/02_SongB.mp3",
                    localPath = srcFileB.absolutePath,
                    size = bytesB.size.toLong(),
                    mtime = 1700000200.0,
                ),
            ),
            playlists = listOf(Playlist(id = "pl1", name = "My Favorites", trackIds = listOf("t1", "t2"))),
            syncEpochMs = 555L,
        )

        val srcBackend = FileDirectoryBackend(srcDir, isDefault = true)
        val destBackend = FileDirectoryBackend(destDir, isDefault = false)

        val res = MusicFolderManager.moveMusicFolder(
            sourceBackend = srcBackend,
            destBackend = destBackend,
            libraryStore = store,
        )

        assertEquals(2, res.movedTracks)
        assertEquals(1, res.movedExtraFiles)
        assertEquals((bytesA.size + bytesB.size + bytesExtra.size).toLong(), res.totalBytesMoved)

        // Source audio files and empty subfolder were cleaned up
        assertFalse(srcFileA.exists())
        assertFalse(srcFileB.exists())
        assertFalse(srcExtra.exists())
        assertFalse(srcSub.exists())

        // Destination has clean relative folder hierarchy and exact bytes
        val movedA = File(destDir, "Album A/01_SongA.flac")
        val movedB = File(destDir, "Album B/02_SongB.mp3")
        val movedExtra = File(destDir, "Album B/03_Bonus.wav")
        assertTrue(movedA.isFile)
        assertTrue(movedB.isFile)
        assertTrue(movedExtra.isFile)
        assertArrayEquals(bytesA, movedA.readBytes())
        assertArrayEquals(bytesB, movedB.readBytes())
        assertArrayEquals(bytesExtra, movedExtra.readBytes())

        // LibraryStore points to new paths and preserved playlists + scanned ReplayGain override + extra moved track
        assertEquals(3, store.current.tracks.size)
        val t1After = store.current.trackById["t1"]!!
        assertEquals(movedA.absolutePath, t1After.localPath)
        assertEquals(-6.4f, t1After.replayGain?.trackGainDb!!, 0.01f)
        assertTrue(store.current.playlists.any { it.name == "My Favorites" && it.trackIds == listOf("t1", "t2") })
    }

    @Test
    fun moveMusicFolderRollsBackAndPreservesOriginalFilesOnCancelOrSameFolder() {
        val storeRoot = tmp.newFolder("store_rollback")
        val srcDir = File(storeRoot, "music").apply { mkdirs() }
        val destDir = tmp.newFolder("dest_rollback")

        val f1 = File(srcDir, "a.mp3").apply { writeBytes("TRACK-A-CONTENT".toByteArray()) }
        val f2 = File(srcDir, "b.mp3").apply { writeBytes("TRACK-B-CONTENT".toByteArray()) }

        val store = LibraryStore(storeRoot)
        store.saveLibrary(
            tracks = listOf(
                Track("a", "A", "", "", "a.mp3", f1.absolutePath, f1.length(), 1.0),
                Track("b", "B", "", "", "b.mp3", f2.absolutePath, f2.length(), 2.0),
            ),
            playlists = emptyList(),
            syncEpochMs = 1L,
        )

        val srcBackend = FileDirectoryBackend(srcDir, isDefault = true)
        val destBackend = FileDirectoryBackend(destDir, isDefault = false)

        // 1. Rejects moving to same folder or subfolder
        try {
            MusicFolderManager.moveMusicFolder(srcBackend, srcBackend, store)
            fail("Expected same-folder exception")
        } catch (_: MusicFolderManager.FolderOperationException) {
        }
        try {
            val nested = FileDirectoryBackend(File(srcDir, "nested"), isDefault = false)
            MusicFolderManager.moveMusicFolder(srcBackend, nested, store)
            fail("Expected nested-folder exception")
        } catch (_: MusicFolderManager.FolderOperationException) {
        }

        // 2. Cancel mid-move after first file is copied -> rolls back destination, keeps all source files & paths
        var progressCalls = 0
        try {
            MusicFolderManager.moveMusicFolder(
                sourceBackend = srcBackend,
                destBackend = destBackend,
                libraryStore = store,
                cancelled = { progressCalls >= 2 },
                onProgress = { progressCalls++ },
            )
            fail("Expected cancellation exception")
        } catch (_: MusicFolderManager.FolderOperationException) {
        }

        assertTrue("Original file 1 must remain intact", f1.isFile)
        assertTrue("Original file 2 must remain intact", f2.isFile)
        assertTrue("Partial destination copies must be rolled back", destBackend.listAllFiles().isEmpty())
        assertEquals(f1.absolutePath, store.current.trackById["a"]?.localPath)
        assertEquals(f2.absolutePath, store.current.trackById["b"]?.localPath)
    }

    @Test
    fun syncIntoCustomFolderPreservesPersonalCoverArtAndDeletesOnlyRemovedServerTracks() {
        val customDir = tmp.newFolder("user_chosen_music")
        val personalCover = File(customDir, "cover.jpg").apply { writeBytes("JPEG-BYTES".toByteArray()) }
        val customBackend = FileDirectoryBackend(customDir, isDefault = false)
        val store = LibraryStore(tmp.newFolder("store_sync_custom")) { customBackend }

        var includeTrack2 = true
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/v1/music/manifest") { ex ->
            val tracks = JSONArray().apply {
                put(JSONObject().put("id", "s1").put("title", "S1").put("relative_path", "Rock/s1.mp3").put("size", 6).put("mtime", 10.0))
                if (includeTrack2) {
                    put(JSONObject().put("id", "s2").put("title", "S2").put("relative_path", "Rock/s2.mp3").put("size", 6).put("mtime", 11.0))
                }
            }
            val body = JSONObject().put("tracks", tracks).put("playlists", JSONArray()).toString().toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.createContext("/v1/music/file/") { ex ->
            val bytes = "123456".toByteArray()
            ex.sendResponseHeaders(200, bytes.size.toLong())
            ex.responseBody.use { it.write(bytes) }
        }
        server.start()
        try {
            val url = "http://127.0.0.1:${server.address.port}"
            val client = SyncClient()

            val r1 = client.syncNow(url, "", store, storage = customBackend)
            assertEquals(2, r1.downloaded)
            assertTrue(File(customDir, "Rock/s1.mp3").isFile)
            assertTrue(File(customDir, "Rock/s2.mp3").isFile)
            assertTrue("Personal cover.jpg must not be deleted", personalCover.isFile)

            // Remove s2 on PC server -> re-sync removes Rock/s2.mp3 but still preserves cover.jpg
            includeTrack2 = false
            val r2 = client.syncNow(url, "", store, storage = customBackend)
            assertEquals(0, r2.downloaded)
            assertEquals(1, r2.skippedUpToDate)
            assertEquals(1, r2.deletedOrphans)
            assertTrue(File(customDir, "Rock/s1.mp3").isFile)
            assertFalse(File(customDir, "Rock/s2.mp3").exists())
            assertTrue("Personal cover.jpg must still be untouched", personalCover.isFile)
        } finally {
            server.stop(0)
        }
    }

    @Test
    fun moveMusicFolderRecoversFallbackOnMidMoveIoFailureAndInterruptedJournal() {
        val storeRoot = tmp.newFolder("store_fallback")
        val srcDir = File(storeRoot, "music").apply { mkdirs() }
        val destDir = tmp.newFolder("dest_fallback")

        val f1 = File(srcDir, "track1.mp3").apply { writeBytes("AAA-111".toByteArray()) }
        val f2 = File(srcDir, "track2.mp3").apply { writeBytes("BBB-222".toByteArray()) }
        val preExistingDiff = File(destDir, "track1.mp3").apply { writeBytes("USER-PREEXISTING-DIFFERENT-SIZE".toByteArray()) }

        val store = LibraryStore(storeRoot)
        store.saveLibrary(
            tracks = listOf(
                Track("t1", "T1", "", "", "track1.mp3", f1.absolutePath, f1.length(), 1.0),
                Track("t2", "T2", "", "", "track2.mp3", f2.absolutePath, f2.length(), 2.0),
            ),
            playlists = emptyList(),
            syncEpochMs = 10L,
        )

        val srcBackend = FileDirectoryBackend(srcDir, isDefault = true)
        val realDest = FileDirectoryBackend(destDir, isDefault = false)
        var writes = 0
        val failingDest = object : MusicStorageBackend by realDest {
            override fun writeFile(relativePath: String, writer: (java.io.OutputStream) -> Unit): StoredFile {
                writes++
                if (writes == 2) {
                    throw java.io.IOException("No space left on device")
                }
                return realDest.writeFile(relativePath, writer)
            }
        }

        // 1. Mid-move disk full failure on 2nd file: rolls back 1st copied file, preserves pre-existing dest file & source files
        try {
            MusicFolderManager.moveMusicFolder(
                sourceBackend = srcBackend,
                destBackend = failingDest,
                libraryStore = store,
                sourceUri = "",
                destUri = destDir.absolutePath,
            )
            fail("Expected FolderOperationException on mid-move write failure")
        } catch (e: MusicFolderManager.FolderOperationException) {
            assertTrue(e.message!!.contains("Kept original music folder"))
        }

        assertTrue("Original track1 preserved", f1.isFile)
        assertTrue("Original track2 preserved", f2.isFile)
        assertTrue("Pre-existing different destination file never overwritten or deleted", preExistingDiff.isFile)
        assertEquals("USER-PREEXISTING-DIFFERENT-SIZE", preExistingDiff.readText())
        assertEquals("Only pre-existing file remains in destination", 1, realDest.listAllFiles().size)
        assertEquals(f1.absolutePath, store.current.trackById["t1"]?.localPath)

        // 2. Simulate OS process kill mid-move during COPYING phase -> recoverInterruptedMove cleans partial dest file
        val orphanPartial = File(destDir, "partial_orphan.mp3").apply { writeBytes("PARTIAL".toByteArray()) }
        File(storeRoot, "move_journal.json").writeText(
            JSONObject()
                .put("phase", "COPYING")
                .put("source_uri", "")
                .put("dest_uri", destDir.absolutePath)
                .put("created_dest_locations", JSONArray().put(orphanPartial.absolutePath))
                .put("source_locations", JSONArray().put(f1.absolutePath))
                .toString(),
        )
        val msg = MusicFolderManager.recoverInterruptedMove(
            context = null,
            settingsStore = null,
            libraryStore = store,
        )
        assertTrue(msg != null && msg.contains("Recovered"))
        assertFalse("Partial orphan cleaned on startup recovery", orphanPartial.exists())
        assertTrue("Pre-existing file still untouched", preExistingDiff.isFile)
        assertTrue("Original track1 still untouched", f1.isFile)
        assertFalse("Journal deleted after recovery", File(storeRoot, "move_journal.json").exists())
    }
}
