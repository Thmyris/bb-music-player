package com.barkbark.musicplayer.covers

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.util.LruCache
import com.barkbark.musicplayer.model.Track
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.File
import kotlin.math.max
import kotlin.math.min

/**
 * Disk + memory cache for album covers (embedded artwork first, optional internet scraping second).
 * Stores downscaled JPEG files privately under `filesDir/covers/`, never modifying user music files.
 */
class CoverArtStore(
    rootDir: File,
    private val scraper: AlbumCoverScraper = AlbumCoverScraper(),
) {
    data class ScrapeProgress(
        val completed: Int,
        val total: Int,
        val currentLabel: String,
    )

    data class ScrapeResult(
        val fetched: Int,
        val skippedCached: Int,
        val skippedEmbedded: Int,
        val notFound: Int,
    )

    data class CacheStats(
        val fileCount: Int,
        val totalBytes: Long,
    )

    private val coversDir = File(rootDir, "covers")
    private val missesFile = File(coversDir, "misses.json")
    private val lock = Any()

    private val memoryCache = object : LruCache<String, Bitmap>(24) {}

    private val _revision = MutableStateFlow(0)
    val revision: StateFlow<Int> = _revision.asStateFlow()

    init {
        coversDir.mkdirs()
    }

    fun getCacheStats(): CacheStats = synchronized(lock) {
        val files = coversDir.listFiles { f -> f.isFile && f.extension.equals("jpg", ignoreCase = true) }
            ?: emptyArray()
        CacheStats(
            fileCount = files.size,
            totalBytes = files.sumOf { it.length().coerceAtLeast(0L) },
        )
    }

    fun clearCache(): CacheStats {
        val before = getCacheStats()
        synchronized(lock) {
            coversDir.listFiles { f -> f.isFile && f.extension.equals("jpg", ignoreCase = true) }
                ?.forEach { it.delete() }
            missesFile.delete()
            memoryCache.evictAll()
        }
        bumpRevision()
        return before
    }

    /**
     * Loads a track's cover bitmap from:
     * 1. In-memory LRU cache
     * 2. Local disk cache (`filesDir/covers/<key>.jpg`)
     * 3. Embedded audio metadata artwork (`MediaMetadataRetriever.getEmbeddedPicture()`)
     * 4. Internet scraper (only when [allowInternet] is true and not in miss cooldown)
     *
     * Must be called off the main thread (`Dispatchers.IO`).
     */
    fun getOrFetchCover(
        context: Context,
        track: Track,
        allowInternet: Boolean,
        forceRefresh: Boolean = false,
    ): Bitmap? {
        val key = AlbumCoverScraper.cacheKeyFor(track)
        val embeddedKey = "emb_${track.id}"

        if (!forceRefresh) {
            synchronized(lock) {
                memoryCache.get(key)?.let { return it }
                memoryCache.get(embeddedKey)?.let { return it }
            }

            // Disk cache (previously scraped cover)
            val diskFile = coverFileForKey(key)
            if (diskFile.isFile) {
                val bmp = decodeSampledBitmap(diskFile, MAX_COVER_PX)
                if (bmp != null) {
                    synchronized(lock) { memoryCache.put(key, bmp) }
                    return bmp
                }
            }
        }

        // Embedded artwork from the audio file (fast, offline, exact)
        val embeddedBytes = loadEmbeddedArt(context, track)
        if (embeddedBytes != null) {
            val bmp = decodeSampledBitmap(embeddedBytes, MAX_COVER_PX)
            if (bmp != null) {
                synchronized(lock) { memoryCache.put(embeddedKey, bmp) }
                return bmp
            }
        }

        if (!allowInternet) return null

        // Avoid repeating failed lookups automatically during playback
        if (!forceRefresh && isRecentlyMissed(key)) {
            return null
        }

        val match = scraper.scrapeCover(track)
        if (match == null) {
            recordMiss(key)
            return null
        }

        val savedBmp = saveScaledCover(key, match.imageBytes) ?: return null
        clearMiss(key)
        synchronized(lock) { memoryCache.put(key, savedBmp) }
        return savedBmp
    }

    /**
     * Batch-scrapes missing (or all, if [forceRescan]) album covers for [tracks],
     * deduplicating tracks that share the same artist + album cache key.
     */
    suspend fun scrapeLibrary(
        context: Context,
        tracks: List<Track>,
        forceRescan: Boolean,
        onProgress: (ScrapeProgress) -> Unit = {},
    ): ScrapeResult {
        // Deduplicate by cache key so an album with 12 tracks only fetches once.
        val groups = LinkedHashMap<String, Track>()
        for (track in tracks) {
            val key = AlbumCoverScraper.cacheKeyFor(track)
            if (key !in groups) {
                groups[key] = track
            }
        }

        var fetched = 0
        var skippedCached = 0
        var skippedEmbedded = 0
        var notFound = 0
        val total = groups.size
        var idx = 0

        for ((key, track) in groups) {
            currentCoroutineContext().ensureActive()
            val label = buildList {
                if (track.artist.isNotBlank()) add(track.artist)
                val main = track.album.ifBlank { track.title }.ifBlank { track.relativePath.substringAfterLast('/') }
                add(main)
            }.joinToString(" - ")
            onProgress(ScrapeProgress(completed = idx, total = total, currentLabel = label))

            val diskFile = coverFileForKey(key)
            if (!forceRescan && diskFile.isFile) {
                skippedCached++
                idx++
                continue
            }

            if (!forceRescan && hasEmbeddedArt(context, track)) {
                skippedEmbedded++
                idx++
                continue
            }

            try {
                val match = scraper.scrapeCover(track)
                if (match != null) {
                    val bmp = saveScaledCover(key, match.imageBytes)
                    if (bmp != null) {
                        clearMiss(key)
                        synchronized(lock) { memoryCache.put(key, bmp) }
                        fetched++
                    } else {
                        recordMiss(key)
                        notFound++
                    }
                } else {
                    recordMiss(key)
                    notFound++
                }
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                notFound++
            }

            idx++
            if (fetched > 0 && fetched % 3 == 0) {
                bumpRevision()
            }
            if (idx < total) {
                delay(REQUEST_SPACING_MS)
            }
        }

        onProgress(ScrapeProgress(completed = total, total = total, currentLabel = ""))
        if (fetched > 0) bumpRevision()
        return ScrapeResult(
            fetched = fetched,
            skippedCached = skippedCached,
            skippedEmbedded = skippedEmbedded,
            notFound = notFound,
        )
    }

    private fun bumpRevision() {
        _revision.value = _revision.value + 1
    }

    private fun coverFileForKey(key: String): File = File(coversDir, "$key.jpg")

    private fun saveScaledCover(key: String, rawBytes: ByteArray): Bitmap? {
        val decoded = decodeSampledBitmap(rawBytes, MAX_COVER_PX) ?: return null
        val scaled = scaleDownIfNeeded(decoded, MAX_COVER_PX)
        val out = ByteArrayOutputStream()
        scaled.compress(Bitmap.CompressFormat.JPEG, JPEG_QUALITY, out)
        val target = coverFileForKey(key)
        val tmp = File(coversDir, "$key.jpg.tmp")
        return try {
            coversDir.mkdirs()
            tmp.writeBytes(out.toByteArray())
            if (!tmp.renameTo(target)) {
                target.writeBytes(out.toByteArray())
                tmp.delete()
            }
            scaled
        } catch (_: Exception) {
            tmp.delete()
            null
        }
    }

    private fun loadEmbeddedArt(context: Context, track: Track): ByteArray? {
        val retriever = MediaMetadataRetriever()
        return try {
            if (track.localPath.startsWith("content://")) {
                retriever.setDataSource(context, Uri.parse(track.localPath))
            } else {
                val f = File(track.localPath)
                if (!f.isFile) return null
                retriever.setDataSource(f.absolutePath)
            }
            retriever.embeddedPicture
        } catch (_: Exception) {
            null
        } finally {
            runCatching { retriever.release() }
        }
    }

    private fun hasEmbeddedArt(context: Context, track: Track): Boolean =
        loadEmbeddedArt(context, track) != null

    private fun isRecentlyMissed(key: String): Boolean = synchronized(lock) {
        val misses = loadMissesLocked()
        val ts = misses[key] ?: return false
        (System.currentTimeMillis() - ts) < MISS_COOLDOWN_MS
    }

    private fun recordMiss(key: String) = synchronized(lock) {
        val misses = loadMissesLocked().toMutableMap()
        misses[key] = System.currentTimeMillis()
        writeMissesLocked(misses)
    }

    private fun clearMiss(key: String) = synchronized(lock) {
        val misses = loadMissesLocked().toMutableMap()
        if (misses.remove(key) != null) {
            writeMissesLocked(misses)
        }
    }

    private fun loadMissesLocked(): Map<String, Long> {
        if (!missesFile.isFile) return emptyMap()
        return try {
            val obj = JSONObject(missesFile.readText())
            val out = LinkedHashMap<String, Long>()
            val keys = obj.keys()
            while (keys.hasNext()) {
                val k = keys.next()
                out[k] = obj.optLong(k, 0L)
            }
            out
        } catch (_: Exception) {
            emptyMap()
        }
    }

    private fun writeMissesLocked(misses: Map<String, Long>) {
        val obj = JSONObject()
        for ((k, v) in misses) obj.put(k, v)
        runCatching {
            coversDir.mkdirs()
            val tmp = File(coversDir, "misses.json.tmp")
            tmp.writeText(obj.toString())
            if (!tmp.renameTo(missesFile)) {
                missesFile.writeText(obj.toString())
                tmp.delete()
            }
        }
    }

    private fun decodeSampledBitmap(file: File, maxDim: Int): Bitmap? = runCatching {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeFile(file.absolutePath, bounds)
        val sample = calculateInSampleSize(bounds.outWidth, bounds.outHeight, maxDim)
        val opts = BitmapFactory.Options().apply { inSampleSize = sample }
        BitmapFactory.decodeFile(file.absolutePath, opts)
    }.getOrNull()

    private fun decodeSampledBitmap(bytes: ByteArray, maxDim: Int): Bitmap? = runCatching {
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
        val sample = calculateInSampleSize(bounds.outWidth, bounds.outHeight, maxDim)
        val opts = BitmapFactory.Options().apply { inSampleSize = sample }
        BitmapFactory.decodeByteArray(bytes, 0, bytes.size, opts)
    }.getOrNull()

    private fun scaleDownIfNeeded(bmp: Bitmap, maxDim: Int): Bitmap {
        val w = bmp.width
        val h = bmp.height
        val largest = max(w, h)
        if (largest <= maxDim) return bmp
        val ratio = maxDim.toFloat() / largest.toFloat()
        val nw = max(1, (w * ratio).toInt())
        val nh = max(1, (h * ratio).toInt())
        return Bitmap.createScaledBitmap(bmp, nw, nh, true)
    }

    private fun calculateInSampleSize(width: Int, height: Int, maxDim: Int): Int {
        if (width <= 0 || height <= 0) return 1
        var sample = 1
        val largest = max(width, height)
        while ((largest / (sample * 2)) >= maxDim) {
            sample *= 2
        }
        return min(sample, 16)
    }

    companion object {
        private const val MAX_COVER_PX = 600
        private const val JPEG_QUALITY = 85
        private const val REQUEST_SPACING_MS = 200L
        private const val MISS_COOLDOWN_MS = 7L * 24L * 60L * 60L * 1000L // 7 days
    }
}
