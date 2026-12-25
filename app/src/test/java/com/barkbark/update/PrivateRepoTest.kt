package com.barkbark.update

import com.sun.net.httpserver.HttpExchange
import com.sun.net.httpserver.HttpServer
import org.junit.After
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.fail
import org.junit.Before
import org.junit.Test
import java.io.File
import java.net.InetSocketAddress
import java.nio.file.Files

/**
 * Private-repository updates: a stand-in for GitHub's API requiring a Bearer token, and a stand-in
 * for GitHub's signed file host that refuses requests carrying an Authorization header.
 * Copy unchanged into app/src/test/java/com/barkbark/update/PrivateRepoTest.kt.
 */
class PrivateRepoTest {
    private lateinit var api: HttpServer
    private lateinit var files: HttpServer
    private val repo = "o/r"
    private val apkName = "BBExample.apk"
    private val token = "github_pat_test123"
    private val apk = ByteArray(5000) { (it * 7).toByte() }
    private val apiBase get() = "http://127.0.0.1:${api.address.port}"
    private val fileBase get() = "http://127.0.0.1:${files.address.port}"
    private val seenAuth = mutableListOf<String?>()

    private fun send(ex: HttpExchange, code: Int, body: ByteArray) {
        ex.sendResponseHeaders(code, body.size.toLong().takeIf { it > 0 } ?: -1)
        ex.responseBody.use { it.write(body) }
    }

    @Before
    fun start() {
        api = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        files = HttpServer.create(InetSocketAddress("127.0.0.1", 0), 0)
        api.createContext("/") { ex ->
            val auth = ex.requestHeaders.getFirst("Authorization")
            seenAuth.add(auth)
            val path = ex.requestURI.toString()
            when {
                auth == null -> send(ex, 404, """{"message":"Not Found"}""".toByteArray())
                auth != "Bearer $token" -> send(ex, 401, """{"message":"Bad credentials"}""".toByteArray())
                path == "/repos/$repo/releases/latest" -> send(ex, 200, """
                    {"tag_name":"v0.17","body":"- notes","draft":false,"prerelease":false,"html_url":"x",
                     "assets":[{"name":"$apkName","size":${apk.size},
                       "browser_download_url":"https://github.com/$repo/releases/download/v0.17/$apkName",
                       "url":"$apiBase/repos/$repo/releases/assets/42"}]}
                """.trimIndent().toByteArray())
                path == "/repos/$repo/releases/assets/42" &&
                    ex.requestHeaders.getFirst("Accept") == "application/octet-stream" -> {
                    ex.responseHeaders.add("Location", "$fileBase/signed/$apkName?sig=abc")
                    send(ex, 302, ByteArray(0))
                }
                else -> send(ex, 404, ByteArray(0))
            }
        }
        files.createContext("/") { ex ->
            if (ex.requestHeaders.getFirst("Authorization") != null) {
                send(ex, 400, "Only one auth mechanism allowed".toByteArray())
            } else if (ex.requestURI.toString() == "/signed/$apkName?sig=abc") {
                send(ex, 200, apk)
            } else {
                send(ex, 403, ByteArray(0))
            }
        }
        api.start()
        files.start()
    }

    @After
    fun stop() {
        api.stop(0)
        files.stop(0)
    }

    private fun failsWith(message: String, block: () -> Unit) {
        try {
            block()
            fail("expected: $message")
        } catch (e: GitHubReleases.Failure) {
            assertEquals(message, e.message)
        }
    }

    @Test
    fun withTheTokenItFindsAndDownloadsTheApk() {
        val gh = GitHubReleases(apiBase, repo, apkName, "test", token)
        val r = gh.latest()
        assertEquals("v0.17", r.tag)
        assertEquals("Bearer $token", seenAuth.last())
        val dest = File(Files.createTempDirectory("upd").toFile(), apkName)
        gh.download(r.apk!!, dest)
        assertArrayEquals(apk, dest.readBytes())
        dest.parentFile!!.deleteRecursively()
    }

    @Test
    fun withoutATokenItSaysToAddOne() {
        failsWith("No release found. If the app's GitHub repository is private, add a GitHub token in Settings.") {
            GitHubReleases(apiBase, repo, apkName, "test").latest()
        }
        assertNull(seenAuth.last())
    }

    @Test
    fun aWrongTokenSaysSo() {
        failsWith(GitHubReleases.BAD_TOKEN) { GitHubReleases(apiBase, repo, apkName, "test", "nope").latest() }
    }

    @Test
    fun blankTokenCountsAsNone() {
        failsWith("No release found. If the app's GitHub repository is private, add a GitHub token in Settings.") {
            GitHubReleases(apiBase, repo, apkName, "test", "  ").latest()
        }
    }
}
