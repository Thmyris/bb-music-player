package com.barkbark.musicplayer.covers

import com.barkbark.musicplayer.model.Track
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.net.HttpURLConnection
import java.net.URL
import java.net.URLEncoder
import java.security.MessageDigest
import java.text.Normalizer
import java.util.Locale

/**
 * Pure-JVM internet album cover scraper using public no-API-key services:
 * 1. iTunes Search API (fast, covers albums and individual tracks/singles)
 * 2. MusicBrainz Release Search + Cover Art Archive (fallback)
 *
 * Uses only `java.net.HttpURLConnection` and `org.json` so it runs cleanly in JVM unit tests
 * and adds zero external dependencies to the APK.
 */
class AlbumCoverScraper(
    private val itunesBaseUrl: String = DEFAULT_ITUNES_BASE,
    private val musicBrainzBaseUrl: String = DEFAULT_MUSICBRAINZ_BASE,
    private val coverArtBaseUrl: String = DEFAULT_COVERART_BASE,
    private val userAgent: String = DEFAULT_USER_AGENT,
    private val connectTimeoutMs: Int = 8_000,
    private val readTimeoutMs: Int = 10_000,
    private val maxImageBytes: Int = 5 * 1024 * 1024,
) {
    data class SearchQuery(
        val term: String,
        val entity: String,
        val targetArtist: String,
        val targetAlbum: String,
        val targetTitle: String,
    )

    data class ScrapeMatch(
        val imageBytes: ByteArray,
        val source: String,
        val artworkUrl: String,
    )

    /**
     * Fetches the best matching cover image bytes for [track], or `null` if no confident match
     * is found or the download fails.
     */
    fun scrapeCover(track: Track): ScrapeMatch? {
        val queries = buildSearchQueries(track)
        if (queries.isEmpty()) return null

        // 1. iTunes Search API
        for (q in queries) {
            val hit = searchItunes(q) ?: continue
            val bytes = downloadImage(hit) ?: continue
            return ScrapeMatch(imageBytes = bytes, source = "iTunes", artworkUrl = hit)
        }

        // 2. MusicBrainz + Cover Art Archive fallback
        val mbQuery = queries.firstOrNull { it.targetArtist.isNotBlank() && (it.targetAlbum.isNotBlank() || it.targetTitle.isNotBlank()) }
        if (mbQuery != null) {
            val caaUrl = searchCoverArtArchive(mbQuery)
            if (caaUrl != null) {
                val bytes = downloadImage(caaUrl)
                if (bytes != null) {
                    return ScrapeMatch(imageBytes = bytes, source = "Cover Art Archive", artworkUrl = caaUrl)
                }
            }
        }

        return null
    }

    internal fun searchItunes(query: SearchQuery): String? {
        val encodedTerm = URLEncoder.encode(query.term, "UTF-8")
        val url = "${itunesBaseUrl.trimEnd('/')}/search?term=$encodedTerm&media=music&entity=${query.entity}&limit=6"
        val body = httpGetString(url) ?: return null
        val obj = runCatching { JSONObject(body) }.getOrNull() ?: return null
        val results = obj.optJSONArray("results") ?: return null

        var bestUrl: String? = null
        var bestScore = 0.0
        val minScore = if (query.targetArtist.isNotBlank()) 0.45 else 0.65

        for (i in 0 until results.length()) {
            val item = results.optJSONObject(i) ?: continue
            val rawArt = item.optString("artworkUrl100", "").ifBlank {
                item.optString("artworkUrl60", "")
            }
            if (rawArt.isBlank()) continue

            val candArtist = item.optString("artistName", "")
            val candAlbum = item.optString("collectionName", "")
            val candTitle = item.optString("trackName", "")

            val score = scoreCandidate(
                query = query,
                candArtist = candArtist,
                candAlbum = candAlbum,
                candTitle = candTitle,
            )
            if (score > bestScore) {
                bestScore = score
                bestUrl = upgradeItunesArtworkUrl(rawArt)
            }
        }

        return if (bestScore >= minScore) bestUrl else null
    }

    internal fun searchCoverArtArchive(query: SearchQuery): String? {
        val parts = ArrayList<String>(2)
        val safeArtist = sanitizeLuceneValue(query.targetArtist)
        val safeAlbum = sanitizeLuceneValue(query.targetAlbum)
        val safeTitle = sanitizeLuceneValue(query.targetTitle)

        if (safeArtist.isNotBlank()) parts.add("artist:\"$safeArtist\"")
        if (safeAlbum.isNotBlank()) {
            parts.add("release:\"$safeAlbum\"")
        } else if (safeTitle.isNotBlank()) {
            parts.add("release:\"$safeTitle\"")
        }
        if (parts.isEmpty()) return null

        val lucene = parts.joinToString(" AND ")
        val encoded = URLEncoder.encode(lucene, "UTF-8")
        val url = "${musicBrainzBaseUrl.trimEnd('/')}/ws/2/release/?query=$encoded&fmt=json&limit=3"
        val body = httpGetString(url) ?: return null
        val obj = runCatching { JSONObject(body) }.getOrNull() ?: return null
        val releases = obj.optJSONArray("releases") ?: return null

        for (i in 0 until releases.length()) {
            val rel = releases.optJSONObject(i) ?: continue
            val mbid = rel.optString("id", "").trim()
            val mbScore = rel.optInt("score", 0)
            if (mbid.isEmpty() || mbScore < 70) continue
            val candidateUrl = "${coverArtBaseUrl.trimEnd('/')}/release/$mbid/front-500"
            return candidateUrl
        }
        return null
    }

    internal fun downloadImage(rawUrl: String): ByteArray? {
        var currentUrl = rawUrl
        var redirects = 0
        while (redirects <= 5) {
            var conn: HttpURLConnection? = null
            try {
                conn = (URL(currentUrl).openConnection() as HttpURLConnection).apply {
                    requestMethod = "GET"
                    instanceFollowRedirects = false
                    connectTimeout = connectTimeoutMs
                    readTimeout = readTimeoutMs
                    setRequestProperty("User-Agent", userAgent)
                    setRequestProperty("Accept", "image/jpeg,image/png,image/webp,image/*,*/*;q=0.8")
                }
                val code = conn.responseCode
                if (code in REDIRECT_CODES) {
                    val location = conn.getHeaderField("Location")?.trim()
                    if (location.isNullOrEmpty()) return null
                    currentUrl = URL(URL(currentUrl), location).toString()
                    redirects++
                    continue
                }
                if (code != HttpURLConnection.HTTP_OK) return null
                val contentLength = conn.contentLengthLong
                if (contentLength > maxImageBytes) return null

                val bytes = conn.inputStream.use { input ->
                    val out = ByteArrayOutputStream()
                    val buf = ByteArray(16 * 1024)
                    var total = 0
                    while (true) {
                        val n = input.read(buf)
                        if (n < 0) break
                        total += n
                        if (total > maxImageBytes) return null
                        out.write(buf, 0, n)
                    }
                    out.toByteArray()
                }
                return if (isValidImageBytes(bytes)) bytes else null
            } catch (_: Exception) {
                return null
            } finally {
                conn?.disconnect()
            }
        }
        return null
    }

    private fun httpGetString(rawUrl: String): String? {
        var currentUrl = rawUrl
        var redirects = 0
        while (redirects <= 5) {
            var conn: HttpURLConnection? = null
            try {
                conn = (URL(currentUrl).openConnection() as HttpURLConnection).apply {
                    requestMethod = "GET"
                    instanceFollowRedirects = false
                    connectTimeout = connectTimeoutMs
                    readTimeout = readTimeoutMs
                    setRequestProperty("User-Agent", userAgent)
                    setRequestProperty("Accept", "application/json")
                }
                val code = conn.responseCode
                if (code in REDIRECT_CODES) {
                    val location = conn.getHeaderField("Location")?.trim()
                    if (location.isNullOrEmpty()) return null
                    currentUrl = URL(URL(currentUrl), location).toString()
                    redirects++
                    continue
                }
                if (code != HttpURLConnection.HTTP_OK) return null
                return conn.inputStream.bufferedReader(Charsets.UTF_8).use { it.readText() }
            } catch (_: Exception) {
                return null
            } finally {
                conn?.disconnect()
            }
        }
        return null
    }

    companion object {
        const val DEFAULT_ITUNES_BASE = "https://itunes.apple.com"
        const val DEFAULT_MUSICBRAINZ_BASE = "https://musicbrainz.org"
        const val DEFAULT_COVERART_BASE = "https://coverartarchive.org"
        const val DEFAULT_USER_AGENT =
            "BarkBarkMusicPlayer/1.0 (https://github.com/Thmyris/bb-music-player)"

        private val REDIRECT_CODES = setOf(301, 302, 303, 307, 308)

        private val GENERIC_ALBUMS = setOf(
            "unknown",
            "unknown album",
            "single",
            "singles",
            "music",
            "downloads",
            "download",
            "audio",
            "misc",
            "various",
            "pt2",
            "no album",
        )

        private val NOISE_BRACKETS_REGEX = Regex(
            """[\(\[]\s*(?:official\s+)?(?:music\s+)?(?:video|audio|lyric\s+video|lyrics?|visualizer|mv|m/v|hd|4k|hq|remaster(?:ed)?(?:\s+\d{4})?|full\s+(?:song|album|version)|explicit|clean|live\s+version|clip)\s*[\)\]]""",
            RegexOption.IGNORE_CASE,
        )

        private val FEAT_REGEX = Regex(
            """[\(\[]?\b(?:feat|ft|featuring)\.?\s+[^)\]\n-]+[\)\]]?""",
            RegexOption.IGNORE_CASE,
        )

        private val MULTI_SPACE_REGEX = Regex("""\s+""")
        private val COMBINING_MARKS_REGEX = Regex("""\p{InCombiningDiacriticalMarks}+""")
        private val NON_ALNUM_REGEX = Regex("""[^\p{L}\p{N}]+""")
        private val ITUNES_SIZE_REGEX = Regex("""/\d+x\d+(bb)?\.""")
        private val LUCENE_SPECIAL_REGEX = Regex("""[+\-&|!(){}\[\]^"~*?:\\/]""")

        /**
         * Stable disk-cache key for a track's album cover. Tracks sharing the same real artist +
         * album reuse one cover file; tracks without a real album key by track ID.
         */
        fun cacheKeyFor(track: Track): String {
            val artist = normalizeForMatch(track.artist)
            val album = normalizeForMatch(cleanAlbum(track.album))
            return if (artist.isNotBlank() && album.isNotBlank()) {
                val digest = MessageDigest.getInstance("SHA-256")
                    .digest("$artist|$album".toByteArray(Charsets.UTF_8))
                val hex = digest.take(8).joinToString("") { "%02x".format(it) }
                "album_$hex"
            } else {
                val safeId = track.id.replace(Regex("[^A-Za-z0-9_-]"), "_").take(48)
                "track_$safeId"
            }
        }

        fun buildSearchQueries(track: Track): List<SearchQuery> {
            val rawTitle = track.title.ifBlank {
                track.relativePath.substringAfterLast('/').substringBeforeLast('.')
            }
            var artist = cleanQueryText(track.artist)
            var title = cleanQueryText(rawTitle)
            val album = cleanAlbum(track.album)

            // Many YouTube-synced tracks store "Artist - Title" in the filename/title with blank artist.
            if (artist.isBlank()) {
                val split = splitArtistTitle(title)
                if (split != null) {
                    artist = split.first
                    title = split.second
                }
            }

            val out = ArrayList<SearchQuery>(3)
            val seenTerms = HashSet<String>()

            fun addQuery(term: String, entity: String, tArtist: String, tAlbum: String, tTitle: String) {
                val clean = term.trim().replace(MULTI_SPACE_REGEX, " ")
                if (clean.length < 2) return
                val dedupeKey = "$entity|${clean.lowercase(Locale.ROOT)}"
                if (seenTerms.add(dedupeKey)) {
                    out.add(SearchQuery(clean, entity, tArtist, tAlbum, tTitle))
                }
            }

            if (artist.isNotBlank() && album.isNotBlank()) {
                addQuery("$artist $album", "album", artist, album, "")
            }
            if (artist.isNotBlank() && title.isNotBlank()) {
                addQuery("$artist $title", "song", artist, album, title)
            }
            if (artist.isBlank() && album.isNotBlank()) {
                addQuery(album, "album", "", album, "")
            }
            if (title.isNotBlank()) {
                addQuery(title, "song", artist, album, title)
            }

            return out
        }

        internal fun cleanAlbum(raw: String): String {
            val cleaned = cleanQueryText(raw)
            return if (cleaned.lowercase(Locale.ROOT) in GENERIC_ALBUMS) "" else cleaned
        }

        internal fun cleanQueryText(raw: String): String {
            var s = raw.trim()
            if (s.isEmpty()) return ""
            s = NOISE_BRACKETS_REGEX.replace(s, " ")
            s = FEAT_REGEX.replace(s, " ")
            s = s.replace('_', ' ')
            s = s.replace(MULTI_SPACE_REGEX, " ").trim()
            return s
        }

        internal fun splitArtistTitle(title: String): Pair<String, String>? {
            val separators = listOf(" - ", " \u2013 ", " \u2014 ")
            for (sep in separators) {
                val idx = title.indexOf(sep)
                if (idx > 1 && idx + sep.length < title.length - 1) {
                    val left = title.substring(0, idx).trim()
                    val right = title.substring(idx + sep.length).trim()
                    if (left.isNotEmpty() && right.isNotEmpty()) {
                        return left to right
                    }
                }
            }
            return null
        }

        internal fun upgradeItunesArtworkUrl(url: String): String =
            ITUNES_SIZE_REGEX.replace(url) { match ->
                val bb = match.groupValues.getOrNull(1).orEmpty()
                "/600x600$bb."
            }

        internal fun isValidImageBytes(bytes: ByteArray): Boolean {
            if (bytes.size < 16) return false
            // JPEG: FF D8 FF
            if ((bytes[0].toInt() and 0xFF) == 0xFF &&
                (bytes[1].toInt() and 0xFF) == 0xD8 &&
                (bytes[2].toInt() and 0xFF) == 0xFF
            ) {
                return true
            }
            // PNG: 89 50 4E 47 0D 0A 1A 0A
            if ((bytes[0].toInt() and 0xFF) == 0x89 &&
                bytes[1] == 0x50.toByte() &&
                bytes[2] == 0x4E.toByte() &&
                bytes[3] == 0x47.toByte()
            ) {
                return true
            }
            // WebP: RIFF....WEBP
            if (bytes[0] == 'R'.code.toByte() &&
                bytes[1] == 'I'.code.toByte() &&
                bytes[2] == 'F'.code.toByte() &&
                bytes[3] == 'F'.code.toByte() &&
                bytes[8] == 'W'.code.toByte() &&
                bytes[9] == 'E'.code.toByte() &&
                bytes[10] == 'B'.code.toByte() &&
                bytes[11] == 'P'.code.toByte()
            ) {
                return true
            }
            return false
        }

        internal fun scoreCandidate(
            query: SearchQuery,
            candArtist: String,
            candAlbum: String,
            candTitle: String,
        ): Double {
            val artistScore = tokenOverlap(query.targetArtist, candArtist)
            val albumScore = tokenOverlap(query.targetAlbum, candAlbum)
            val titleScore = tokenOverlap(query.targetTitle, candTitle)

            return when {
                query.entity == "album" && query.targetArtist.isNotBlank() && query.targetAlbum.isNotBlank() ->
                    artistScore * 0.45 + albumScore * 0.55
                query.targetArtist.isNotBlank() && query.targetTitle.isNotBlank() ->
                    artistScore * 0.45 + titleScore * 0.55
                query.targetAlbum.isNotBlank() && query.targetArtist.isBlank() ->
                    albumScore
                query.targetTitle.isNotBlank() ->
                    titleScore
                else -> 0.0
            }
        }

        internal fun tokenOverlap(expected: String, candidate: String): Double {
            val expNorm = normalizeForMatch(expected)
            val candNorm = normalizeForMatch(candidate)
            if (expNorm.isEmpty() || candNorm.isEmpty()) return 0.0
            if (expNorm == candNorm) return 1.0
            if (candNorm.contains(expNorm) || expNorm.contains(candNorm)) return 0.85

            val expTokens = expNorm.split(' ').filter { it.length >= 2 }.toSet()
            val candTokens = candNorm.split(' ').filter { it.length >= 2 }.toSet()
            if (expTokens.isEmpty() || candTokens.isEmpty()) return 0.0
            val matches = expTokens.count { it in candTokens }
            return matches.toDouble() / expTokens.size.toDouble()
        }

        internal fun normalizeForMatch(raw: String): String {
            val folded = raw
                .replace('\u0131', 'i') // Turkish dotless ı
                .replace('\u0130', 'I') // Turkish dotted İ
                .lowercase(Locale.ROOT)
            val nfd = Normalizer.normalize(folded, Normalizer.Form.NFD)
            val stripped = COMBINING_MARKS_REGEX.replace(nfd, "")
            return NON_ALNUM_REGEX.replace(stripped, " ").replace(MULTI_SPACE_REGEX, " ").trim()
        }

        internal fun sanitizeLuceneValue(raw: String): String =
            LUCENE_SPECIAL_REGEX.replace(raw, " ").replace(MULTI_SPACE_REGEX, " ").trim()
    }
}
