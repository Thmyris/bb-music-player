package com.barkbark.update

import com.sun.net.httpserver.HttpServer
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import java.io.File
import java.net.InetSocketAddress

/**
 * Unit tests for [GitHubReleases] against an in-process HTTP server on 127.0.0.1.
 * Copy unchanged into app/src/test/java/com/barkbark/update/GitHubReleasesTest.kt.
 */
class GitHubReleasesTest {
    private lateinit var server: HttpServer
    private val apk = ByteArray(5000) { it.toByte() }
    private val routes = mutableMapOf<String, Pair<Int, ByteArray>>()
    private val base get() = "http://127.0.0.1:${server.address.port}"

    @Before
    fun start() {
        server = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        server.createContext("/") { ex ->
            val (code, body) = routes[ex.requestURI.toString()] ?: (404 to "{}".toByteArray())
            ex.sendResponseHeaders(code, body.size.toLong())
            ex.responseBody.use { it.write(body) }
        }
        server.start()
        routes["/repos/o/r/releases/latest"] = 200 to """
            {"tag_name":"v0.12","body":"- **New** thing","html_url":"https://github.com/o/r/releases/v0.12",
             "assets":[{"name":"other.zip","browser_download_url":"$base/x","size":1},
                       {"name":"BBExample.apk","browser_download_url":"$base/dl/BBExample.apk","size":${apk.size}}]}
        """.toByteArray()
        routes["/repos/o/r/releases?per_page=100"] = 200 to """[
            {"tag_name":"v0.12","body":"twelve"},{"tag_name":"v0.11","body":"eleven"},
            {"tag_name":"v0.13","body":"draft","draft":true},{"tag_name":"v0.1","body":"one"}]""".toByteArray()
        routes["/dl/BBExample.apk"] = 200 to apk
    }

    @After
    fun stop() = server.stop(0)

    private fun gh() = GitHubReleases(base, "o/r", "BBExample.apk", "test")

    @Test
    fun findsLatestReleaseAndItsApk() {
        val r = gh().latest()
        assertEquals("v0.12", r.tag)
        assertEquals("- **New** thing", r.notes)
        assertEquals("$base/dl/BBExample.apk", r.apk!!.url)
    }

    @Test
    fun listsNewerReleasesNewestFirstWithoutDrafts() {
        assertEquals(listOf("v0.12" to "twelve", "v0.11" to "eleven"), gh().since("0.1"))
    }

    @Test
    fun downloadsTheApk() {
        val dest = File.createTempFile("bbtest", ".apk")
        try {
            var last = 0f
            gh().download(gh().latest().apk!!, dest, report = { last = it })
            assertTrue(dest.readBytes().contentEquals(apk))
            assertEquals(1f, last)
        } finally {
            dest.delete()
        }
    }

    @Test
    fun explainsMissingRelease() {
        routes.remove("/repos/o/r/releases/latest")
        val e = assertThrows(GitHubReleases.Failure::class.java) { gh().latest() }
        assertTrue(e.message!!.startsWith("No release found."))
    }

    @Test
    fun comparesVersionsNumerically() {
        assertTrue(isNewer("v0.11", "0.1"))
        assertTrue(isNewer("v1.00", "0.99"))
        assertFalse(isNewer("v0.1", "0.1"))
        assertFalse(isNewer("v0.1", "0.11"))
        assertNull(versionTuple("latest"))
    }
}
