package com.barkbark.musicplayer.covers

import com.barkbark.musicplayer.model.Track
import com.sun.net.httpserver.HttpServer
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.InetSocketAddress

class AlbumCoverScraperTest {

    private val fakeJpeg: ByteArray = byteArrayOf(
        0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE0.toByte(),
        0x00, 0x10, 'J'.code.toByte(), 'F'.code.toByte(), 'I'.code.toByte(), 'F'.code.toByte(),
        0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
    )

    private fun track(
        id: String = "t1",
        title: String = "",
        artist: String = "",
        album: String = "",
        relPath: String = "music/track.mp3",
    ) = Track(
        id = id,
        title = title,
        artist = artist,
        album = album,
        relativePath = relPath,
        localPath = "/tmp/$id.mp3",
        size = 1024L,
        mtime = 0.0,
    )

    @Test
    fun buildsCleanQueriesAndSplitsYoutubeStyleTitles() {
        val ytTrack = track(
            id = "yt1",
            title = "Daft Punk - Instant Crush (Official Video) [HD] (feat. Julian Casablancas)",
            artist = "",
            album = "Unknown Album",
        )
        val queries = AlbumCoverScraper.buildSearchQueries(ytTrack)
        assertTrue(queries.isNotEmpty())
        assertEquals("song", queries.first().entity)
        assertEquals("Daft Punk Instant Crush", queries.first().term)
        assertEquals("Daft Punk", queries.first().targetArtist)
        assertEquals("Instant Crush", queries.first().targetTitle)
        assertEquals("", queries.first().targetAlbum)
    }

    @Test
    fun prefersAlbumQueryWhenArtistAndRealAlbumExist() {
        val t = track(
            artist = "Pink Floyd",
            album = "The Dark Side of the Moon",
            title = "Time",
        )
        val queries = AlbumCoverScraper.buildSearchQueries(t)
        assertEquals("album", queries.first().entity)
        assertEquals("Pink Floyd The Dark Side of the Moon", queries.first().term)
    }

    @Test
    fun cacheKeySharesAcrossSameAlbumAndNormalizesTurkishLetters() {
        val a1 = track(id = "t1", artist = "Şebnem Ferah", album = "Kadın")
        val a2 = track(id = "t2", artist = "Sebnem Ferah", album = "Kadin")
        val s1 = track(id = "s1", artist = "Solo Artist", album = "pt2")
        val s2 = track(id = "s2", artist = "Solo Artist", album = "pt2")

        assertEquals(AlbumCoverScraper.cacheKeyFor(a1), AlbumCoverScraper.cacheKeyFor(a2))
        assertTrue(AlbumCoverScraper.cacheKeyFor(a1).startsWith("album_"))
        assertNotEquals(AlbumCoverScraper.cacheKeyFor(s1), AlbumCoverScraper.cacheKeyFor(s2))
        assertTrue(AlbumCoverScraper.cacheKeyFor(s1).startsWith("track_"))
    }

    @Test
    fun upgradesItunesArtworkResolutionAndValidatesImageMagic() {
        val upgraded = AlbumCoverScraper.upgradeItunesArtworkUrl(
            "https://is1-ssl.mzstatic.com/image/thumb/Music125/v4/ab/cd/ef/cover.jpg/100x100bb.jpg",
        )
        assertTrue(upgraded.endsWith("/600x600bb.jpg"))
        assertTrue(AlbumCoverScraper.isValidImageBytes(fakeJpeg))
        assertFalse(AlbumCoverScraper.isValidImageBytes("<html>404 Not Found</html>".toByteArray()))
    }

    @Test
    fun scrapesFromItunesAtUpgradedResolution() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val port = server.address.port
        val base = "http://127.0.0.1:$port"
        var requestedArtPath = ""

        server.createContext("/search") { ex ->
            val res = JSONObject().put(
                "results",
                JSONArray().put(
                    JSONObject()
                        .put("artistName", "Daft Punk")
                        .put("collectionName", "Random Access Memories")
                        .put("artworkUrl100", "$base/img/100x100bb.jpg"),
                ),
            )
            val body = res.toString().toByteArray(Charsets.UTF_8)
            ex.responseHeaders.add("Content-Type", "application/json")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.createContext("/img/") { ex ->
            requestedArtPath = ex.requestURI.path
            ex.responseHeaders.add("Content-Type", "image/jpeg")
            ex.sendResponseHeaders(200, fakeJpeg.size.toLong())
            ex.responseBody.use { it.write(fakeJpeg) }
        }
        server.start()
        try {
            val scraper = AlbumCoverScraper(
                itunesBaseUrl = base,
                musicBrainzBaseUrl = base,
                coverArtBaseUrl = base,
            )
            val match = scraper.scrapeCover(
                track(artist = "Daft Punk", album = "Random Access Memories", title = "Instant Crush"),
            )
            assertNotNull(match)
            assertEquals("iTunes", match!!.source)
            assertEquals("/img/600x600bb.jpg", requestedArtPath)
            assertArrayEquals(fakeJpeg, match.imageBytes)
        } finally {
            server.stop(0)
        }
    }

    @Test
    fun rejectsUnrelatedItunesResultAndFallsBackToCoverArtArchiveRedirect() {
        val server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        val port = server.address.port
        val base = "http://127.0.0.1:$port"

        server.createContext("/search") { ex ->
            val res = JSONObject().put(
                "results",
                JSONArray().put(
                    JSONObject()
                        .put("artistName", "Completely Different Band")
                        .put("collectionName", "Wrong Album")
                        .put("artworkUrl100", "$base/wrong/100x100bb.jpg"),
                ),
            )
            val body = res.toString().toByteArray(Charsets.UTF_8)
            ex.responseHeaders.add("Content-Type", "application/json")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.createContext("/ws/2/release/") { ex ->
            val res = JSONObject().put(
                "releases",
                JSONArray().put(
                    JSONObject()
                        .put("id", "mbid-1234")
                        .put("score", 95),
                ),
            )
            val body = res.toString().toByteArray(Charsets.UTF_8)
            ex.responseHeaders.add("Content-Type", "application/json")
            ex.sendResponseHeaders(200, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.createContext("/release/mbid-1234/front-500") { ex ->
            ex.responseHeaders.add("Location", "$base/cdn/cover.jpg")
            ex.sendResponseHeaders(307, -1)
            ex.close()
        }
        server.createContext("/cdn/cover.jpg") { ex ->
            ex.responseHeaders.add("Content-Type", "image/jpeg")
            ex.sendResponseHeaders(200, fakeJpeg.size.toLong())
            ex.responseBody.use { it.write(fakeJpeg) }
        }
        server.start()
        try {
            val scraper = AlbumCoverScraper(
                itunesBaseUrl = base,
                musicBrainzBaseUrl = base,
                coverArtBaseUrl = base,
            )
            val match = scraper.scrapeCover(
                track(artist = "Boards of Canada", album = "Geogaddi", title = "Gyroscope"),
            )
            assertNotNull(match)
            assertEquals("Cover Art Archive", match!!.source)
            assertArrayEquals(fakeJpeg, match.imageBytes)

            // No match from iTunes and MusicBrainz returns empty -> null
            val emptyServer = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
            val emptyBase = "http://127.0.0.1:${emptyServer.address.port}"
            emptyServer.createContext("/") { ex ->
                val body = "{}".toByteArray(Charsets.UTF_8)
                ex.sendResponseHeaders(200, body.size.toLong())
                ex.responseBody.use { it.write(body) }
            }
            emptyServer.start()
            try {
                val missScraper = AlbumCoverScraper(
                    itunesBaseUrl = emptyBase,
                    musicBrainzBaseUrl = emptyBase,
                    coverArtBaseUrl = emptyBase,
                )
                assertNull(missScraper.scrapeCover(track(artist = "Nobody", album = "Nothing", title = "Nope")))
            } finally {
                emptyServer.stop(0)
            }
        } finally {
            server.stop(0)
        }
    }
}
