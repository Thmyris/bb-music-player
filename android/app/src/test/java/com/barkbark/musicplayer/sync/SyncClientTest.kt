package com.barkbark.musicplayer.sync

import com.barkbark.musicplayer.data.LibraryStore
import com.barkbark.musicplayer.model.ReplayGainInfo
import com.sun.net.httpserver.HttpServer
import org.json.JSONArray
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.net.InetSocketAddress
import java.util.concurrent.atomic.AtomicInteger

class SyncClientTest {

    @get:Rule
    val tmp = TemporaryFolder()

    private lateinit var server: HttpServer
    private lateinit var baseUrl: String
    private val token = "secret-tailscale-token"
    private val trackDownloads = AtomicInteger(0)
    private var serveSecondTrack = true

    private val track1Bytes = "FAKE-AUDIO-TRACK-ONE-BYTES".toByteArray()
    private val track2Bytes = "FAKE-AUDIO-TRACK-TWO-LONGER-BYTES".toByteArray()

    @Before
    fun setUp() {
        server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/api/health") { ex ->
            if (ex.requestHeaders.getFirst("X-Sync-Token") != token) {
                ex.sendResponseHeaders(401, -1)
                ex.close()
                return@createContext
            }
            val body = JSONObject().apply {
                put("server", "BarkBark Music Server")
                put("version", "0.10")
                put("track_count", if (serveSecondTrack) 2 else 1)
                put("playlist_count", 1)
                put("scanning_replaygain", false)
                put("rg_scanned_count", 1)
            }.toString().toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }

        server.createContext("/api/manifest") { ex ->
            if (ex.requestHeaders.getFirst("X-Sync-Token") != token) {
                ex.sendResponseHeaders(401, -1)
                ex.close()
                return@createContext
            }
            val tracks = JSONArray().apply {
                put(
                    JSONObject().apply {
                        put("id", "t1")
                        put("title", "Track One")
                        put("artist", "Artist A")
                        put("album", "Album X")
                        put("relative_path", "Album X/track1.mp3")
                        put("size", track1Bytes.size)
                        put("mtime", 1700000000.0)
                        put(
                            "replaygain",
                            JSONObject().apply {
                                put("track_gain_db", -5.2)
                                put("track_peak", 0.95)
                                put("source", "ffmpeg-ebur128")
                            },
                        )
                    },
                )
                if (serveSecondTrack) {
                    put(
                        JSONObject().apply {
                            put("id", "t2")
                            put("title", "Track Two")
                            put("artist", "Artist A")
                            put("album", "Album X")
                            put("relative_path", "Album X/track2.mp3")
                            put("size", track2Bytes.size)
                            put("mtime", 1700000005.0)
                        },
                    )
                }
            }
            val playlists = JSONArray().apply {
                put(
                    JSONObject().apply {
                        put("id", "pl1")
                        put("name", "Favorites")
                        put("track_ids", JSONArray(if (serveSecondTrack) listOf("t1", "t2") else listOf("t1")))
                    },
                )
            }
            val body = JSONObject().apply {
                put("tracks", tracks)
                put("playlists", playlists)
            }.toString().toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }

        server.createContext("/api/file/") { ex ->
            if (ex.requestHeaders.getFirst("X-Sync-Token") != token) {
                ex.sendResponseHeaders(401, -1)
                ex.close()
                return@createContext
            }
            val id = ex.requestURI.path.removePrefix("/api/file/")
            val payload = when (id) {
                "t1" -> track1Bytes
                "t2" -> track2Bytes
                else -> null
            }
            if (payload == null) {
                ex.sendResponseHeaders(404, -1)
                ex.close()
                return@createContext
            }
            trackDownloads.incrementAndGet()
            ex.sendResponseHeaders(200, payload.size.toLong())
            ex.responseBody.use { it.write(payload) }
        }

        server.start()
        baseUrl = "http://127.0.0.1:${server.address.port}"
    }

    @After
    fun tearDown() {
        server.stop(0)
    }

    @Test
    fun syncDownloadsDeltaSkipsUpToDateAndCleansOrphans() {
        val store = LibraryStore(tmp.newFolder("lib"))
        val client = SyncClient()

        // Health check succeeds with valid token
        val health = client.checkHealth(baseUrl, token)
        assertEquals(2, health.trackCount)

        // First sync downloads both tracks
        val r1 = client.syncNow(baseUrl, token, store)
        assertEquals(2, r1.downloaded)
        assertEquals(0, r1.skippedUpToDate)
        assertEquals(2, store.current.tracks.size)
        assertEquals(1, store.current.playlists.size)
        assertEquals(-5.2f, store.current.trackById["t1"]?.replayGain?.trackGainDb!!, 0.01f)

        // Save an on-device RG override for t2 and verify it survives subsequent syncs
        store.saveReplayGainOverrides(mapOf("t2" to ReplayGainInfo(trackGainDb = -3.3f, trackPeak = 0.8f, source = "scanned-android")))

        // Second sync skips both tracks (zero downloads)
        val r2 = client.syncNow(baseUrl, token, store)
        assertEquals(0, r2.downloaded)
        assertEquals(2, r2.skippedUpToDate)
        assertEquals(2, trackDownloads.get())
        assertEquals(-3.3f, store.current.trackById["t2"]?.replayGain?.trackGainDb!!, 0.01f)

        // Remove track 2 on server -> third sync cleans orphan file from disk
        val t2Path = store.current.trackById["t2"]!!.localPath
        assertTrue(File(t2Path).isFile)
        serveSecondTrack = false

        val r3 = client.syncNow(baseUrl, token, store)
        assertEquals(0, r3.downloaded)
        assertEquals(1, r3.deletedOrphans)
        assertEquals(1, store.current.tracks.size)
        assertFalse(File(t2Path).exists())
    }

    @Test(expected = SyncClient.SyncException::class)
    fun rejectsBadAuthToken() {
        SyncClient().checkHealth(baseUrl, "wrong-token")
    }

    @Test
    fun normalizesBareTailscaleHostPort() {
        val client = SyncClient()
        assertEquals("http://100.64.1.2:8765", client.normalizeBaseUrl("100.64.1.2:8765/"))
        assertEquals("https://pc.tailnet.ts.net", client.normalizeBaseUrl("pc.tailnet.ts.net/"))
        assertEquals("https://pc.tailnet.ts.net", client.normalizeBaseUrl("https://pc.tailnet.ts.net/"))
        assertNotNull(SyncClient.safeLocalFileName("abc123", "dir/My Song.FLAC"))
        assertEquals("abc123.flac", SyncClient.safeLocalFileName("abc123", "dir/My Song.FLAC"))
        assertEquals("abc123.audio", SyncClient.safeLocalFileName("abc123", "Albums/2026.01 Live/Track01"))
        val longA = SyncClient.safeLocalFileName("very_long_shared_prefix_0123456789_track_A", "song.mp3")
        val longB = SyncClient.safeLocalFileName("very_long_shared_prefix_0123456789_track_B", "song.mp3")
        assertFalse(longA == longB)
    }

    @Test
    fun syncsDirectlyWithBarkBarkJarvisV1MusicEndpoints() {
        val jarvis = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val audioBytes = "JARVIS-HOSTED-AUDIO-BYTES".toByteArray()
        var scanTriggered = false
        var deletedId: String? = null
        jarvis.createContext("/v1/music/health") { ex ->
            val body = JSONObject().apply {
                put("ok", true)
                put("server", "BarkBark Jarvis")
                put("version", "v0.6")
                put("music_ready", true)
                put("track_count", 1)
                put("playlist_count", 1)
                put("scanning_replaygain", false)
                put("rg_scanned_count", 1)
            }.toString().toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        jarvis.createContext("/v1/music/manifest") { ex ->
            val tracks = JSONArray().apply {
                put(
                    JSONObject().apply {
                        put("id", "j1")
                        put("title", "Jarvis Song")
                        put("artist", "BarkBark")
                        put("album", "Tailnet")
                        put("relative_path", "Tailnet/song.flac")
                        put("size", audioBytes.size)
                        put("mtime", 1700000100.0)
                        put(
                            "replaygain",
                            JSONObject().apply {
                                put("track_gain_db", -4.1)
                                put("track_peak", 0.91)
                                put("source", "flac")
                            },
                        )
                    },
                )
            }
            val playlists = JSONArray().apply {
                put(
                    JSONObject().apply {
                        put("id", "jpl1")
                        put("name", "Tailnet")
                        put("track_ids", JSONArray(listOf("j1")))
                    },
                )
            }
            val body = JSONObject().apply {
                put("tracks", tracks)
                put("playlists", playlists)
            }.toString().toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        jarvis.createContext("/v1/music/file/") { ex ->
            val id = ex.requestURI.path.removePrefix("/v1/music/file/")
            if (id != "j1") {
                ex.sendResponseHeaders(404, -1)
                ex.close()
                return@createContext
            }
            ex.sendResponseHeaders(200, audioBytes.size.toLong())
            ex.responseBody.use { it.write(audioBytes) }
        }
        jarvis.createContext("/v1/music/scan-replaygain") { ex ->
            scanTriggered = true
            val body = JSONObject().put("ok", true).put("status", "ReplayGain scan started").toString().toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        jarvis.createContext("/v1/music/delete/") { ex ->
            val id = ex.requestURI.path.removePrefix("/v1/music/delete/")
            deletedId = id
            val body = JSONObject()
                .put("ok", true)
                .put("deleted_id", id)
                .put("status", "Deleted 'Jarvis Song' from PC pt2 (Sent to Recycle Bin).")
                .toString()
                .toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        jarvis.start()
        try {
            val jarvisUrl = "http://127.0.0.1:${jarvis.address.port}"
            val client = SyncClient()
            val store = LibraryStore(tmp.newFolder("jarvis_lib"))

            val health = client.checkHealth(jarvisUrl, "")
            assertEquals("BarkBark Jarvis", health.serverName)
            assertEquals(1, health.trackCount)

            val res = client.syncNow(jarvisUrl, "", store)
            assertEquals(1, res.downloaded)
            assertEquals(1, store.current.tracks.size)
            assertEquals("Jarvis Song", store.current.trackById["j1"]?.title)
            assertEquals(-4.1f, store.current.trackById["j1"]?.replayGain?.trackGainDb!!, 0.01f)

            val scanMsg = client.triggerRemoteReplayGainScan(jarvisUrl, "")
            assertTrue(scanTriggered)
            assertEquals("ReplayGain scan started", scanMsg)

            store.toggleQuickStar("j1", null)
            assertTrue(store.current.isTrackStarred("j1"))
            val delMsg = client.deleteRemoteTrack(jarvisUrl, "", "j1")
            assertEquals("j1", deletedId)
            assertTrue(delMsg.contains("Recycle Bin"))
            val removed = store.removeTrack("j1")
            assertNotNull(removed)
            assertEquals(0, store.current.tracks.size)
            assertFalse(store.current.isTrackStarred("j1"))
        } finally {
            jarvis.stop(0)
        }
    }

    @Test
    fun surfacesJarvisDisabledErrorClearly() {
        val jarvis = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        jarvis.createContext("/v1/music/health") { ex ->
            val body = JSONObject()
                .put("ok", false)
                .put("error", "File hosting is turned off in BarkBark Jarvis.")
                .toString()
                .toByteArray()
            ex.sendResponseHeaders(503, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        jarvis.start()
        try {
            val jarvisUrl = "http://127.0.0.1:${jarvis.address.port}"
            val err = try {
                SyncClient().checkHealth(jarvisUrl, "")
                null
            } catch (e: SyncClient.SyncException) {
                e.message
            }
            assertEquals("File hosting is turned off in BarkBark Jarvis.", err)
        } finally {
            jarvis.stop(0)
        }
    }

    @Test
    fun syncUpdatesChangedTagsAndReplayGainWithoutRedownloading() {
        var title = "Original Title"
        var artist = "Original Artist"
        var album = "Original Album"
        var trackGain = -4.0
        var downloads = 0

        val srv = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        srv.createContext("/api/manifest") { ex ->
            val tracks = JSONArray().apply {
                put(
                    JSONObject().apply {
                        put("id", "tag1")
                        put("title", title)
                        put("artist", artist)
                        put("album", album)
                        put("relative_path", "tag1.mp3")
                        put("size", track1Bytes.size)
                        put("mtime", 1700000100.0)
                        put("duration_ms", 123000L)
                        put(
                            "replaygain",
                            JSONObject().apply {
                                put("track_gain_db", trackGain)
                                put("track_peak", 0.91)
                                put("source", "ffmpeg-ebur128")
                            },
                        )
                    },
                )
            }
            val body = JSONObject().apply {
                put("tracks", tracks)
                put("playlists", JSONArray())
            }.toString().toByteArray()
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        srv.createContext("/api/file/") { ex ->
            downloads++
            ex.sendResponseHeaders(200, track1Bytes.size.toLong())
            ex.responseBody.use { it.write(track1Bytes) }
        }
        srv.start()
        try {
            val url = "http://127.0.0.1:${srv.address.port}"
            val store = LibraryStore(tmp.newFolder("tag_sync_lib"))
            val client = SyncClient()

            val r1 = client.syncNow(url, "", store)
            assertEquals(1, r1.downloaded)
            assertEquals(0, r1.tagsUpdated)
            assertEquals(1, downloads)

            // Change tags & ReplayGain only (file size and mtime unchanged)
            title = "Updated Title"
            artist = "Updated Artist"
            album = "Updated Album"
            trackGain = -7.5

            val r2 = client.syncNow(url, "", store)
            assertEquals(0, r2.downloaded)
            assertEquals(1, r2.tagsUpdated)
            assertEquals(0, r2.skippedUpToDate)
            assertEquals(1, downloads)

            val updated = store.current.trackById["tag1"]
            assertNotNull(updated)
            assertEquals("Updated Title", updated!!.title)
            assertEquals("Updated Artist", updated.artist)
            assertEquals("Updated Album", updated.album)
            assertEquals(-7.5f, updated.replayGain!!.trackGainDb!!, 0.01f)

            // Subsequent sync with no changes reports up to date
            val r3 = client.syncNow(url, "", store)
            assertEquals(0, r3.downloaded)
            assertEquals(0, r3.tagsUpdated)
            assertEquals(1, r3.skippedUpToDate)
        } finally {
            srv.stop(0)
        }
    }
}
