package com.barkbark.musicplayer.data

import android.content.Context
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import com.barkbark.musicplayer.model.Playlist
import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.Track
import com.barkbark.musicplayer.replaygain.ReplayGainTagParser
import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.nio.file.Files
import java.security.MessageDigest
import java.util.Locale

data class StoredFile(
    val relativePath: String,
    val location: String,
    val size: Long,
    val lastModifiedMs: Long,
)

/**
 * Unified music folder backend supporting both app-private filesystem directories
 * ([FileDirectoryBackend]) and user-selected Android Storage Access Framework trees ([SafTreeBackend]).
 */
interface MusicStorageBackend {
    val displayPath: String
    val detailPath: String
    val isDefault: Boolean
    val rootIdentifier: String

    fun isSameOrInside(other: MusicStorageBackend): Boolean
    fun listAllFiles(): List<StoredFile>
    fun exists(location: String): Boolean
    fun length(location: String): Long
    fun openInputStream(location: String): InputStream
    fun openParcelFileDescriptor(location: String): ParcelFileDescriptor?
    fun writeFile(relativePath: String, writer: (OutputStream) -> Unit): StoredFile
    fun delete(location: String): Boolean
    fun pruneEmptyDirs()
}

class FileDirectoryBackend(
    val rootDir: File,
    override val isDefault: Boolean = true,
    private val labelOverride: String? = null,
) : MusicStorageBackend {

    override val displayPath: String
        get() = labelOverride ?: if (isDefault) {
            "App-private storage (${rootDir.absolutePath})"
        } else {
            rootDir.absolutePath
        }

    override val detailPath: String
        get() = if (isDefault) {
            "${rootDir.absolutePath} — private app folder (hidden from phone file managers; tap Move Music… to move to a visible folder)"
        } else {
            rootDir.absolutePath
        }

    override val rootIdentifier: String =
        "file:" + runCatching { rootDir.canonicalPath }
            .getOrElse { rootDir.absolutePath }
            .replace('\\', '/')
            .trimEnd('/')
            .lowercase(Locale.US)

    override fun isSameOrInside(other: MusicStorageBackend): Boolean {
        val a = rootIdentifier
        val b = other.rootIdentifier
        return a == b || a.startsWith("$b/")
    }

    override fun listAllFiles(): List<StoredFile> {
        if (!rootDir.isDirectory) return emptyList()
        val results = ArrayList<StoredFile>()
        fun walk(dir: File, prefix: String) {
            val children = dir.listFiles() ?: return
            children.sortBy { it.name.lowercase(Locale.US) }
            for (child in children) {
                if (child.name.startsWith(".") || child.name.endsWith(".tmp")) continue
                if (runCatching { Files.isSymbolicLink(child.toPath()) }.getOrDefault(false)) continue
                val rel = if (prefix.isEmpty()) child.name else "$prefix/${child.name}"
                if (child.isDirectory) {
                    walk(child, rel)
                } else if (child.isFile) {
                    results.add(
                        StoredFile(
                            relativePath = rel,
                            location = child.absolutePath,
                            size = child.length(),
                            lastModifiedMs = child.lastModified(),
                        ),
                    )
                }
            }
        }
        walk(rootDir, "")
        return results
    }

    override fun exists(location: String): Boolean =
        !location.startsWith("content://") && File(location).isFile

    override fun length(location: String): Long =
        if (location.startsWith("content://")) 0L else File(location).takeIf { it.isFile }?.length() ?: 0L

    override fun openInputStream(location: String): InputStream = FileInputStream(File(location))

    override fun openParcelFileDescriptor(location: String): ParcelFileDescriptor? = null

    override fun writeFile(relativePath: String, writer: (OutputStream) -> Unit): StoredFile {
        val cleanRel = MusicFolderManager.sanitizeRelativePath(relativePath)
        val destFile = File(rootDir, cleanRel.replace('/', File.separatorChar))
        val canonicalRoot = runCatching { rootDir.canonicalPath }.getOrElse { rootDir.absolutePath }
        val canonicalDest = runCatching { destFile.canonicalPath }.getOrElse { destFile.absolutePath }
        if (!canonicalDest.startsWith(canonicalRoot)) {
            throw IOException("Invalid relative path: $relativePath")
        }
        destFile.parentFile?.mkdirs()
        val tmpFile = File(destFile.parentFile, "${destFile.name}.tmp")
        try {
            FileOutputStream(tmpFile).use { out ->
                writer(out)
                out.flush()
            }
            if (destFile.exists()) destFile.delete()
            if (!tmpFile.renameTo(destFile)) {
                tmpFile.copyTo(destFile, overwrite = true)
                tmpFile.delete()
            }
        } catch (e: Exception) {
            tmpFile.delete()
            throw e
        }
        return StoredFile(
            relativePath = cleanRel,
            location = destFile.absolutePath,
            size = destFile.length(),
            lastModifiedMs = destFile.lastModified(),
        )
    }

    override fun delete(location: String): Boolean {
        if (location.startsWith("content://")) return false
        val f = File(location)
        return f.isFile && f.delete()
    }

    override fun pruneEmptyDirs() {
        if (!rootDir.isDirectory) return
        fun prune(dir: File): Boolean {
            val kids = dir.listFiles() ?: return false
            for (k in kids) {
                if (k.isDirectory && !runCatching { Files.isSymbolicLink(k.toPath()) }.getOrDefault(false)) {
                    prune(k)
                }
            }
            val remaining = dir.listFiles()
            if (dir != rootDir && remaining != null && remaining.isEmpty()) {
                return dir.delete()
            }
            return false
        }
        prune(rootDir)
    }
}

/**
 * High-performance Storage Access Framework backend using [DocumentsContract] queries directly
 * (avoiding `DocumentFile.findFile()` O(N^2) directory scans).
 */
class SafTreeBackend(
    private val context: Context,
    val treeUri: Uri,
) : MusicStorageBackend {

    private val resolver = context.contentResolver
    private val treeDocId: String = DocumentsContract.getTreeDocumentId(treeUri)
    private val dirCache = HashMap<String, String>()

    override val isDefault: Boolean = false

    override val displayPath: String = MusicFolderManager.formatTreeUriLabel(treeUri)

    override val detailPath: String = displayPath

    override val rootIdentifier: String =
        "saf:${treeUri.authority.orEmpty()}:${treeDocId.replace('\\', '/').trimEnd('/')}"

    override fun isSameOrInside(other: MusicStorageBackend): Boolean {
        val a = rootIdentifier.lowercase(Locale.US)
        val b = other.rootIdentifier.lowercase(Locale.US)
        return a == b || a.startsWith("$b/")
    }

    private data class ChildRow(
        val docId: String,
        val name: String,
        val mimeType: String,
        val size: Long,
        val lastModifiedMs: Long,
    ) {
        val isDirectory: Boolean
            get() = mimeType == DocumentsContract.Document.MIME_TYPE_DIR
    }

    private fun queryChildren(parentDocId: String): List<ChildRow> {
        val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, parentDocId)
        val projection = arrayOf(
            DocumentsContract.Document.COLUMN_DOCUMENT_ID,
            DocumentsContract.Document.COLUMN_DISPLAY_NAME,
            DocumentsContract.Document.COLUMN_MIME_TYPE,
            DocumentsContract.Document.COLUMN_SIZE,
            DocumentsContract.Document.COLUMN_LAST_MODIFIED,
        )
        val rows = ArrayList<ChildRow>()
        val cursor = resolver.query(childrenUri, projection, null, null, null)
            ?: throw IOException("Music folder is inaccessible. Re-select your music folder in Settings.")
        cursor.use { c ->
            while (c.moveToNext()) {
                val id = c.getString(0) ?: continue
                val name = c.getString(1) ?: continue
                val mime = c.getString(2) ?: ""
                val size = if (c.isNull(3)) 0L else c.getLong(3)
                val mtime = if (c.isNull(4)) 0L else c.getLong(4)
                rows.add(ChildRow(id, name, mime, size, mtime))
            }
        }
        rows.sortBy { it.name.lowercase(Locale.US) }
        return rows
    }

    override fun listAllFiles(): List<StoredFile> {
        val results = ArrayList<StoredFile>()
        fun walk(parentDocId: String, prefix: String) {
            val children = queryChildren(parentDocId)
            for (row in children) {
                if (row.name.startsWith(".") || row.name.endsWith(".tmp")) continue
                val rel = if (prefix.isEmpty()) row.name else "$prefix/${row.name}"
                if (row.isDirectory) {
                    synchronized(dirCache) { dirCache[rel.lowercase(Locale.US)] = row.docId }
                    walk(row.docId, rel)
                } else {
                    val docUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, row.docId)
                    results.add(
                        StoredFile(
                            relativePath = rel,
                            location = docUri.toString(),
                            size = row.size,
                            lastModifiedMs = row.lastModifiedMs,
                        ),
                    )
                }
            }
        }
        walk(treeDocId, "")
        return results
    }

    override fun exists(location: String): Boolean {
        if (!location.startsWith("content://")) return false
        return try {
            resolver.query(
                Uri.parse(location),
                arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID),
                null,
                null,
                null,
            )?.use { it.moveToFirst() } == true
        } catch (_: Exception) {
            false
        }
    }

    override fun length(location: String): Long {
        if (!location.startsWith("content://")) return 0L
        return try {
            resolver.query(
                Uri.parse(location),
                arrayOf(DocumentsContract.Document.COLUMN_SIZE),
                null,
                null,
                null,
            )?.use { c ->
                if (c.moveToFirst() && !c.isNull(0)) c.getLong(0) else 0L
            } ?: 0L
        } catch (_: Exception) {
            0L
        }
    }

    override fun openInputStream(location: String): InputStream =
        resolver.openInputStream(Uri.parse(location))
            ?: throw IOException("Cannot read file: $location")

    override fun openParcelFileDescriptor(location: String): ParcelFileDescriptor? =
        if (location.startsWith("content://")) {
            runCatching { resolver.openFileDescriptor(Uri.parse(location), "r") }.getOrNull()
        } else {
            null
        }

    private fun ensureDirectoryDocId(dirSegments: List<String>): String {
        var currentDocId = treeDocId
        var currentPathKey = ""
        for (segment in dirSegments) {
            currentPathKey = if (currentPathKey.isEmpty()) {
                segment.lowercase(Locale.US)
            } else {
                "$currentPathKey/${segment.lowercase(Locale.US)}"
            }
            val cached = synchronized(dirCache) { dirCache[currentPathKey] }
            if (cached != null) {
                val cachedUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, cached)
                if (exists(cachedUri.toString())) {
                    currentDocId = cached
                    continue
                }
                synchronized(dirCache) { dirCache.remove(currentPathKey) }
            }
            val existingDir = queryChildren(currentDocId).firstOrNull {
                it.isDirectory && it.name.equals(segment, ignoreCase = true)
            }
            currentDocId = if (existingDir != null) {
                existingDir.docId
            } else {
                val parentUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, currentDocId)
                val created = DocumentsContract.createDocument(
                    resolver,
                    parentUri,
                    DocumentsContract.Document.MIME_TYPE_DIR,
                    segment,
                ) ?: throw IOException("Could not create subfolder '$segment' in chosen music folder.")
                DocumentsContract.getDocumentId(created)
            }
            synchronized(dirCache) { dirCache[currentPathKey] = currentDocId }
        }
        return currentDocId
    }

    override fun writeFile(relativePath: String, writer: (OutputStream) -> Unit): StoredFile {
        val cleanRel = MusicFolderManager.sanitizeRelativePath(relativePath)
        val segments = cleanRel.split('/').filter { it.isNotEmpty() }
        val fileName = segments.last()
        val parentDocId = ensureDirectoryDocId(segments.dropLast(1))

        // Delete any pre-existing document with the same name so SAF never appends "(1)" or leaves trailing bytes.
        // Instead of deleting BEFORE writing, check if we are replacing an existing file only when safe:
        // Note: moveMusicFolder creates a backup or picks a non-colliding path, while sync overwrites changed tracks.
        val existing = queryChildren(parentDocId).firstOrNull {
            !it.isDirectory && it.name.equals(fileName, ignoreCase = true)
        }
        if (existing != null) {
            val existingUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, existing.docId)
            runCatching { DocumentsContract.deleteDocument(resolver, existingUri) }
        }

        val parentUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, parentDocId)
        val createdUri = DocumentsContract.createDocument(
            resolver,
            parentUri,
            MusicFolderManager.mimeTypeForFileName(fileName),
            fileName,
        ) ?: throw IOException("Could not create '$fileName' in chosen music folder.")

        var bytesWritten = 0L
        try {
            val rawOut = resolver.openOutputStream(createdUri, "w")
                ?: throw IOException("Could not open '$fileName' for writing.")
            rawOut.use { out ->
                val counting = object : OutputStream() {
                    override fun write(b: Int) {
                        out.write(b)
                        bytesWritten++
                    }

                    override fun write(b: ByteArray, off: Int, len: Int) {
                        out.write(b, off, len)
                        bytesWritten += len
                    }

                    override fun flush() = out.flush()
                }
                writer(counting)
                counting.flush()
            }
        } catch (e: Exception) {
            runCatching { DocumentsContract.deleteDocument(resolver, createdUri) }
            throw e
        }

        return StoredFile(
            relativePath = cleanRel,
            location = createdUri.toString(),
            size = bytesWritten,
            lastModifiedMs = System.currentTimeMillis(),
        )
    }

    override fun delete(location: String): Boolean {
        if (!location.startsWith("content://")) return false
        return runCatching { DocumentsContract.deleteDocument(resolver, Uri.parse(location)) }
            .getOrDefault(false)
    }

    override fun pruneEmptyDirs() {
        fun prune(parentDocId: String): Boolean {
            val kids = runCatching { queryChildren(parentDocId) }.getOrDefault(emptyList())
            var remaining = kids.size
            for (k in kids) {
                if (k.isDirectory) {
                    if (prune(k.docId)) remaining--
                }
            }
            if (parentDocId != treeDocId && remaining == 0) {
                val uri = DocumentsContract.buildDocumentUriUsingTree(treeUri, parentDocId)
                return runCatching { DocumentsContract.deleteDocument(resolver, uri) }.getOrDefault(false)
            }
            return false
        }
        runCatching { prune(treeDocId) }
        synchronized(dirCache) { dirCache.clear() }
    }
}

object MusicFolderManager {

    val AUDIO_EXTENSIONS = setOf("mp3", "flac", "ogg", "oga", "opus", "m4a", "mp4", "aac", "wav")
    val PLAYLIST_EXTENSIONS = setOf("m3u", "m3u8")

    data class ExtractedMetadata(
        val title: String = "",
        val artist: String = "",
        val album: String = "",
        val durationMs: Long = 0L,
    )

    data class ChooseResult(
        val trackCount: Int,
        val playlistCount: Int,
        val displayPath: String,
    )

    data class MoveProgress(
        val completedFiles: Int,
        val totalFiles: Int,
        val currentFileName: String,
    )

    data class MoveResult(
        val movedTracks: Int,
        val movedExtraFiles: Int,
        val totalBytesMoved: Long,
        val displayPath: String,
    )

    class FolderOperationException(message: String, cause: Throwable? = null) : IOException(message, cause)

    fun backendFor(context: Context, musicFolderUri: String): MusicStorageBackend {
        val trimmed = musicFolderUri.trim()
        if (trimmed.isEmpty()) {
            return FileDirectoryBackend(File(context.filesDir, "music"), isDefault = true)
        }
        if (trimmed.startsWith("content://")) {
            return SafTreeBackend(context.applicationContext, Uri.parse(trimmed))
        }
        return FileDirectoryBackend(File(trimmed), isDefault = false)
    }

    fun formatTreeUriLabel(treeUri: Uri): String {
        val docId = runCatching { DocumentsContract.getTreeDocumentId(treeUri) }.getOrNull()
            ?: return treeUri.lastPathSegment ?: treeUri.toString()
        return formatTreeDocumentId(docId)
    }

    internal fun formatTreeDocumentId(docId: String): String {
        if (docId.startsWith("raw:")) {
            val raw = docId.removePrefix("raw:").replace('\\', '/')
            return raw.removePrefix("/storage/emulated/0/").ifBlank { raw }
        }
        val colon = docId.indexOf(':')
        if (colon < 0) return docId
        val volume = docId.substring(0, colon)
        val rel = docId.substring(colon + 1).trim('/').replace("/", " / ")
        val volumeLabel = when {
            volume.equals("primary", ignoreCase = true) -> "Internal storage"
            volume.equals("home", ignoreCase = true) -> "Documents"
            else -> "Storage ($volume)"
        }
        return if (rel.isEmpty()) volumeLabel else "$volumeLabel / $rel"
    }

    fun sanitizeRelativePath(relativePath: String, fallbackId: String = ""): String {
        val rawSegments = relativePath.replace('\\', '/').split('/')
        val cleanSegments = ArrayList<String>(rawSegments.size)
        for (seg in rawSegments) {
            val trimmed = seg.trim()
            if (trimmed.isEmpty() || trimmed == "." || trimmed == "..") continue
            val replaced = trimmed.map { ch ->
                if (ch.code < 0x20 || ch in ":*?\"<>|") '_' else ch
            }.joinToString("").trim().trimEnd('.')
            if (replaced.isNotEmpty() && replaced != "." && replaced != "..") {
                cleanSegments.add(replaced)
            }
        }
        if (cleanSegments.isNotEmpty()) {
            return cleanSegments.joinToString("/")
        }
        val safeFallback = fallbackId.filter { it.isLetterOrDigit() || it == '_' || it == '-' }
            .take(32)
            .ifBlank { "track" }
        return "$safeFallback.audio"
    }

    fun disambiguateRelativePath(relativePath: String, suffixToken: String): String {
        val slash = relativePath.lastIndexOf('/')
        val dir = if (slash >= 0) relativePath.substring(0, slash + 1) else ""
        val file = if (slash >= 0) relativePath.substring(slash + 1) else relativePath
        val dot = file.lastIndexOf('.')
        val shortTok = suffixToken.filter { it.isLetterOrDigit() }.take(8).ifBlank { "dup" }
        return if (dot > 0) {
            "$dir${file.substring(0, dot)}_$shortTok${file.substring(dot)}"
        } else {
            "$dir${file}_$shortTok"
        }
    }

    /** Matches `pc_server/library.py`'s `_track_id(rel_path)` so USB-copied folders pair seamlessly with PC sync. */
    fun trackIdForRelativePath(relativePath: String): String {
        val norm = relativePath.replace('\\', '/').lowercase(Locale.US)
        val digest = MessageDigest.getInstance("SHA-256").digest(norm.toByteArray(Charsets.UTF_8))
        return digest.take(8).joinToString("") { "%02x".format(it) }
    }

    fun playlistIdForName(name: String): String {
        val norm = name.trim().lowercase(Locale.US)
        val digest = MessageDigest.getInstance("SHA-256").digest(norm.toByteArray(Charsets.UTF_8))
        return digest.take(6).joinToString("") { "%02x".format(it) }
    }

    fun mimeTypeForFileName(fileName: String): String =
        when (fileName.substringAfterLast('.', "").lowercase(Locale.US)) {
            "mp3" -> "audio/mpeg"
            "flac" -> "audio/flac"
            "ogg", "oga" -> "audio/ogg"
            "opus" -> "audio/opus"
            "m4a", "mp4" -> "audio/mp4"
            "aac" -> "audio/aac"
            "wav" -> "audio/wav"
            "m3u", "m3u8" -> "audio/x-mpegurl"
            else -> "application/octet-stream"
        }

    fun extractAndroidMetadata(context: Context, storedFile: StoredFile): ExtractedMetadata? {
        val retriever = MediaMetadataRetriever()
        return try {
            if (storedFile.location.startsWith("content://")) {
                retriever.setDataSource(context, Uri.parse(storedFile.location))
            } else {
                retriever.setDataSource(storedFile.location)
            }
            val title = retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_TITLE)?.trim().orEmpty()
            val artist = (
                retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_ARTIST)
                    ?: retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_ALBUMARTIST)
                )?.trim().orEmpty()
            val album = retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_ALBUM)?.trim().orEmpty()
            val dur = retriever.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull() ?: 0L
            ExtractedMetadata(title = title, artist = artist, album = album, durationMs = dur.coerceAtLeast(0L))
        } catch (_: Exception) {
            null
        } finally {
            runCatching { retriever.release() }
        }
    }

    /**
     * Switches the active music folder to [newBackend] without moving files from the old folder,
     * indexing any audio files and `.m3u`/`.m3u8` playlists already inside [newBackend].
     */
    fun chooseFolder(
        newBackend: MusicStorageBackend,
        libraryStore: LibraryStore,
        context: Context? = null,
        metadataExtractor: ((StoredFile) -> ExtractedMetadata?)? =
            if (context != null) ({ sf -> extractAndroidMetadata(context, sf) }) else null,
        tagReader: ((StoredFile) -> ReplayGainInfo?)? =
            { sf -> ReplayGainTagParser.parseLocation(context, sf.location, sf.relativePath) },
    ): ChooseResult {
        val files = try {
            newBackend.listAllFiles()
        } catch (e: Exception) {
            throw FolderOperationException(e.message ?: "Could not access selected folder.", e)
        }

        val prevSnapshot = libraryStore.current
        val prevByRel = prevSnapshot.tracks.associateBy {
            sanitizeRelativePath(it.relativePath, it.id).lowercase(Locale.US)
        }
        val prevById = prevSnapshot.trackById
        val rgOverrides = libraryStore.getReplayGainOverrides()

        val tracks = ArrayList<Track>()
        val tracksByNormRel = HashMap<String, Track>()
        val playlistFiles = ArrayList<StoredFile>()

        for (sf in files) {
            val ext = sf.relativePath.substringAfterLast('.', "").lowercase(Locale.US)
            if (ext in PLAYLIST_EXTENSIONS) {
                playlistFiles.add(sf)
                continue
            }
            if (ext !in AUDIO_EXTENSIONS) continue

            val normRel = sf.relativePath.replace('\\', '/').lowercase(Locale.US)
            val computedId = trackIdForRelativePath(sf.relativePath)
            val baseNameNoExt = sf.relativePath.substringAfterLast('/').substringBeforeLast('.')
            val prev = prevByRel[normRel] ?: prevById[computedId] ?: prevById[baseNameNoExt]
            val id = prev?.id ?: computedId

            val extracted = if (prev != null && prev.size == sf.size && prev.title.isNotBlank()) {
                null
            } else {
                metadataExtractor?.invoke(sf)
            }

            val defaultTitle = sf.relativePath.substringAfterLast('/').substringBeforeLast('.')
            val parentFolder = sf.relativePath.substringBeforeLast('/', "").substringAfterLast('/')

            val title = prev?.title?.takeIf { it.isNotBlank() }
                ?: extracted?.title?.takeIf { it.isNotBlank() }
                ?: defaultTitle
            val artist = prev?.artist?.takeIf { it.isNotBlank() }
                ?: extracted?.artist.orEmpty()
            val album = prev?.album?.takeIf { it.isNotBlank() }
                ?: extracted?.album?.takeIf { it.isNotBlank() }
                ?: parentFolder
            val durationMs = prev?.durationMs?.takeIf { it > 0L }
                ?: extracted?.durationMs
                ?: 0L

            val tagRg = if (prev?.replayGain?.hasAnyGain() == true && prev.size == sf.size) {
                prev.replayGain
            } else {
                runCatching { tagReader?.invoke(sf) }.getOrNull()
            }
            val mergedRg = tagRg?.mergeWith(rgOverrides[id]) ?: rgOverrides[id]

            val track = Track(
                id = id,
                title = title,
                artist = artist,
                album = album,
                relativePath = sf.relativePath,
                localPath = sf.location,
                size = sf.size,
                mtime = if (sf.lastModifiedMs > 0L) sf.lastModifiedMs / 1000.0 else (prev?.mtime ?: 0.0),
                durationMs = durationMs,
                replayGain = mergedRg,
            )
            tracks.add(track)
            tracksByNormRel[normRel] = track
        }

        val playlists = buildPlaylistsForFolder(
            newBackend = newBackend,
            tracks = tracks,
            tracksByNormRel = tracksByNormRel,
            playlistFiles = playlistFiles,
            previousPlaylists = prevSnapshot.playlists,
        )

        libraryStore.saveLibrary(tracks, playlists, prevSnapshot.lastSyncEpochMs)
        return ChooseResult(
            trackCount = tracks.size,
            playlistCount = playlists.size,
            displayPath = newBackend.displayPath,
        )
    }

    private const val MOVE_JOURNAL_FILENAME = "move_journal.json"

    /**
     * Crash-recovery fallback: if the app or OS killed the process mid-move before completion,
     * cleans up partial destination copies during phase `"COPYING"` (keeping source folder active)
     * or finishes source file deletion during phase `"COMMITTED"` (promoting destination folder).
     */
    fun recoverInterruptedMove(
        context: Context?,
        settingsStore: SettingsStore?,
        libraryStore: LibraryStore,
        backendResolver: (String) -> MusicStorageBackend = { uri ->
            if (context != null) backendFor(context, uri)
            else if (uri.isBlank()) FileDirectoryBackend(libraryStore.musicDir, isDefault = true)
            else FileDirectoryBackend(File(uri), isDefault = false)
        },
    ): String? {
        val journalFile = File(libraryStore.rootDir, MOVE_JOURNAL_FILENAME)
        if (!journalFile.isFile) return null
        return try {
            val obj = JSONObject(journalFile.readText())
            val phase = obj.optString("phase", "COPYING")
            val sourceUri = obj.optString("source_uri", "")
            val destUri = obj.optString("dest_uri", "")
            if (phase == "COMMITTED") {
                settingsStore?.update { it.copy(musicFolderUri = destUri) }
                val srcBackend = runCatching { backendResolver(sourceUri) }.getOrNull()
                val srcArr = obj.optJSONArray("source_locations") ?: JSONArray()
                if (srcBackend != null) {
                    for (i in 0 until srcArr.length()) {
                        val loc = srcArr.optString(i)
                        if (loc.isNotEmpty()) runCatching { srcBackend.delete(loc) }
                    }
                    runCatching { srcBackend.pruneEmptyDirs() }
                }
                journalFile.delete()
                "Finished cleanup from previous music folder move."
            } else {
                // Phase COPYING: original source folder & library.json are intact; clean up partial dest files
                settingsStore?.update { it.copy(musicFolderUri = sourceUri) }
                val dstBackend = runCatching { backendResolver(destUri) }.getOrNull()
                val createdArr = obj.optJSONArray("created_dest_locations") ?: JSONArray()
                if (dstBackend != null) {
                    for (i in 0 until createdArr.length()) {
                        val loc = createdArr.optString(i)
                        if (loc.isNotEmpty()) runCatching { dstBackend.delete(loc) }
                    }
                    runCatching { dstBackend.pruneEmptyDirs() }
                }
                journalFile.delete()
                "Recovered from interrupted folder move (original music folder restored intact)."
            }
        } catch (_: Exception) {
            runCatching { journalFile.delete() }
            null
        }
    }

    private fun writeMoveJournal(
        journalFile: File,
        phase: String,
        sourceUri: String,
        destUri: String,
        createdDestLocations: List<String>,
        sourceLocations: List<String>,
    ) {
        val obj = JSONObject().apply {
            put("phase", phase)
            put("source_uri", sourceUri)
            put("dest_uri", destUri)
            put("created_dest_locations", JSONArray(createdDestLocations))
            put("source_locations", JSONArray(sourceLocations))
        }
        val tmp = File(journalFile.parentFile, "${journalFile.name}.tmp")
        runCatching {
            tmp.writeText(obj.toString())
            if (!tmp.renameTo(journalFile)) {
                journalFile.writeText(obj.toString())
                tmp.delete()
            }
        }
    }

    /**
     * Moves all music files from [sourceBackend] into [destBackend] with full mid-move failure
     * and process-crash fallback:
     * 1. Pre-records a crash-recovery journal (`move_journal.json`) and avoids overwriting
     *    pre-existing destination files of different sizes so existing user files are never lost.
     * 2. Copies every file into [destBackend] and verifies exact byte size + destination existence
     *    before touching any source file or changing settings.
     * 3. If any copy fails, disconnects, runs out of space, or is cancelled mid-move, automatically
     *    rolls back only files created during this move and keeps [sourceBackend] and [libraryStore]
     *    100% intact as the active fallback.
     * 4. Only after all files are verified, commits [libraryStore] + journal phase `"COMMITTED"`,
     *    deletes the old source copies, and clears the journal.
     */
    fun moveMusicFolder(
        sourceBackend: MusicStorageBackend,
        destBackend: MusicStorageBackend,
        libraryStore: LibraryStore,
        context: Context? = null,
        sourceUri: String = "",
        destUri: String = "",
        settingsStore: SettingsStore? = null,
        cancelled: () -> Boolean = { false },
        onProgress: (MoveProgress) -> Unit = {},
    ): MoveResult {
        if (destBackend.rootIdentifier.equals(sourceBackend.rootIdentifier, ignoreCase = true)) {
            throw FolderOperationException("Music folder is already at that location.")
        }
        if (destBackend.isSameOrInside(sourceBackend) || sourceBackend.isSameOrInside(destBackend)) {
            throw FolderOperationException("Choose a separate folder outside the current music folder.")
        }

        val snapshot = libraryStore.current
        val sourceFiles = try {
            sourceBackend.listAllFiles()
        } catch (e: Exception) {
            throw FolderOperationException(e.message ?: "Could not read current music folder.", e)
        }
        // Verify destination is writable/accessible upfront
        val existingDestFiles = try {
            destBackend.listAllFiles()
        } catch (e: Exception) {
            throw FolderOperationException(e.message ?: "Could not access destination folder.", e)
        }
        val preExistingDestLocations = existingDestFiles.mapTo(HashSet()) { it.location }
        val preExistingDestByRelLower = existingDestFiles.associateBy {
            it.relativePath.replace('\\', '/').lowercase(Locale.US)
        }

        data class MovePlanItem(
            val track: Track?,
            val sourceLocation: String,
            val sourceSize: Long,
            val destRelPath: String,
            val displayName: String,
            val reuseExistingDest: StoredFile? = null,
        )

        val plan = ArrayList<MovePlanItem>()
        val claimedRelPaths = HashSet<String>()
        val plannedSourceLocations = HashSet<String>()

        fun resolveSafeDestPath(baseRel: String, token: String, srcSize: Long): Pair<String, StoredFile?> {
            var rel = baseRel
            val existingSameRel = preExistingDestByRelLower[rel.lowercase(Locale.US)]
            if (existingSameRel != null) {
                if (srcSize > 0L && existingSameRel.size == srcSize && rel.lowercase(Locale.US) !in claimedRelPaths) {
                    claimedRelPaths.add(rel.lowercase(Locale.US))
                    return rel to existingSameRel
                }
                // Pre-existing different file in destination -> disambiguate so rollback never clobbers it
                rel = disambiguateRelativePath(rel, token)
            }
            if (!claimedRelPaths.add(rel.lowercase(Locale.US))) {
                rel = disambiguateRelativePath(rel, token)
                claimedRelPaths.add(rel.lowercase(Locale.US))
            }
            return rel to null
        }

        for (track in snapshot.tracks) {
            if (!sourceBackend.exists(track.localPath)) continue
            val srcSize = sourceBackend.length(track.localPath).takeIf { it > 0L } ?: track.size
            val baseRel = sanitizeRelativePath(track.relativePath, track.id)
            val (rel, reusable) = resolveSafeDestPath(baseRel, track.id, srcSize)
            plannedSourceLocations.add(track.localPath)
            plan.add(
                MovePlanItem(
                    track = track,
                    sourceLocation = track.localPath,
                    sourceSize = srcSize,
                    destRelPath = rel,
                    displayName = track.title.ifBlank { rel.substringAfterLast('/') },
                    reuseExistingDest = reusable,
                ),
            )
        }

        for (sf in sourceFiles) {
            if (sf.location in plannedSourceLocations) continue
            val ext = sf.relativePath.substringAfterLast('.', "").lowercase(Locale.US)
            if (ext !in AUDIO_EXTENSIONS && ext !in PLAYLIST_EXTENSIONS) continue
            val baseRel = sanitizeRelativePath(sf.relativePath)
            val (rel, reusable) = resolveSafeDestPath(baseRel, trackIdForRelativePath(sf.relativePath), sf.size)
            plannedSourceLocations.add(sf.location)
            plan.add(
                MovePlanItem(
                    track = null,
                    sourceLocation = sf.location,
                    sourceSize = sf.size,
                    destRelPath = rel,
                    displayName = rel.substringAfterLast('/'),
                    reuseExistingDest = reusable,
                ),
            )
        }

        if (plan.isEmpty()) {
            // Nothing in source folder yet; index destination in case it already has music
            chooseFolder(destBackend, libraryStore, context = context)
            settingsStore?.update { it.copy(musicFolderUri = destUri) }
            return MoveResult(
                movedTracks = 0,
                movedExtraFiles = 0,
                totalBytesMoved = 0L,
                displayPath = destBackend.displayPath,
            )
        }

        val journalFile = File(libraryStore.rootDir, MOVE_JOURNAL_FILENAME)
        val allSourceLocations = plan.map { it.sourceLocation }
        val newlyCreatedDestLocations = ArrayList<String>(plan.size)
        val movedByTrackId = HashMap<String, StoredFile>(plan.size)
        var extraMoved = 0
        var bytesMoved = 0L

        writeMoveJournal(
            journalFile = journalFile,
            phase = "COPYING",
            sourceUri = sourceUri,
            destUri = destUri,
            createdDestLocations = emptyList(),
            sourceLocations = allSourceLocations,
        )

        try {
            for ((idx, item) in plan.withIndex()) {
                if (cancelled()) throw FolderOperationException("Move cancelled (kept current music folder intact).")
                onProgress(MoveProgress(idx, plan.size, item.displayName))

                val written = if (item.reuseExistingDest != null && destBackend.exists(item.reuseExistingDest.location)) {
                    item.reuseExistingDest
                } else {
                    destBackend.writeFile(item.destRelPath) { out ->
                        sourceBackend.openInputStream(item.sourceLocation).use { input ->
                            val buf = ByteArray(64 * 1024)
                            while (true) {
                                if (cancelled()) {
                                    throw FolderOperationException("Move cancelled (kept current music folder intact).")
                                }
                                val n = input.read(buf)
                                if (n <= 0) break
                                out.write(buf, 0, n)
                            }
                        }
                    }
                }
                if (written.location !in preExistingDestLocations) {
                    newlyCreatedDestLocations.add(written.location)
                    writeMoveJournal(
                        journalFile = journalFile,
                        phase = "COPYING",
                        sourceUri = sourceUri,
                        destUri = destUri,
                        createdDestLocations = newlyCreatedDestLocations,
                        sourceLocations = allSourceLocations,
                    )
                }
                if (!destBackend.exists(written.location)) {
                    throw FolderOperationException("Destination could not verify '${item.displayName}'.")
                }
                if (item.sourceSize > 0L && written.size != item.sourceSize) {
                    throw FolderOperationException(
                        "Size mismatch after copying '${item.displayName}' (${written.size} vs ${item.sourceSize} bytes).",
                    )
                }
                bytesMoved += written.size
                if (item.track != null) {
                    movedByTrackId[item.track.id] = written
                } else {
                    extraMoved++
                }
            }
            onProgress(MoveProgress(plan.size, plan.size, ""))
        } catch (e: Throwable) {
            // Automatic fallback: roll back partial destination copies and keep original folder active & 100% intact.
            for (loc in newlyCreatedDestLocations) {
                runCatching { destBackend.delete(loc) }
            }
            runCatching { destBackend.pruneEmptyDirs() }
            runCatching { journalFile.delete() }
            if (e is Error) throw e
            val reason = e.message?.removePrefix("Move failed: ") ?: "unexpected storage error"
            if (e is FolderOperationException && reason.contains("kept current music folder", ignoreCase = true)) {
                throw e
            }
            throw FolderOperationException(
                "Move failed ($reason). Kept original music folder at ${sourceBackend.displayPath}.",
                e,
            )
        }

        // All files safely verified in destination -> mark journal COMMITTED, update library & settings, then clean source.
        val updatedTracks = ArrayList<Track>(snapshot.tracks.size + extraMoved)
        for (track in snapshot.tracks) {
            val moved = movedByTrackId[track.id]
            if (moved != null) {
                updatedTracks.add(
                    track.copy(
                        relativePath = moved.relativePath,
                        localPath = moved.location,
                        size = moved.size,
                    ),
                )
            }
        }

        writeMoveJournal(
            journalFile = journalFile,
            phase = "COMMITTED",
            sourceUri = sourceUri,
            destUri = destUri,
            createdDestLocations = newlyCreatedDestLocations,
            sourceLocations = allSourceLocations,
        )

        if (extraMoved > 0) {
            // Index destination so any extra audio files moved alongside tracked songs are included too
            libraryStore.saveLibrary(updatedTracks, snapshot.playlists, snapshot.lastSyncEpochMs)
            chooseFolder(destBackend, libraryStore, context = context)
        } else {
            libraryStore.saveLibrary(updatedTracks, snapshot.playlists, snapshot.lastSyncEpochMs)
        }
        settingsStore?.update { it.copy(musicFolderUri = destUri) }

        for (item in plan) {
            runCatching { sourceBackend.delete(item.sourceLocation) }
        }
        runCatching { sourceBackend.pruneEmptyDirs() }
        runCatching { journalFile.delete() }

        return MoveResult(
            movedTracks = movedByTrackId.size,
            movedExtraFiles = extraMoved,
            totalBytesMoved = bytesMoved,
            displayPath = destBackend.displayPath,
        )
    }

    private fun buildPlaylistsForFolder(
        newBackend: MusicStorageBackend,
        tracks: List<Track>,
        tracksByNormRel: Map<String, Track>,
        playlistFiles: List<StoredFile>,
        previousPlaylists: List<Playlist>,
    ): List<Playlist> {
        val validIds = tracks.mapTo(HashSet(tracks.size)) { it.id }
        val playlists = ArrayList<Playlist>()
        val seenNames = HashSet<String>()

        for (pf in playlistFiles) {
            val name = pf.relativePath.substringAfterLast('/').substringBeforeLast('.')
            val pfDir = pf.relativePath.substringBeforeLast('/', "")
            val lines = runCatching {
                newBackend.openInputStream(pf.location).bufferedReader().use { it.readLines() }
            }.getOrDefault(emptyList())
            val ids = ArrayList<String>()
            for (raw in lines) {
                val line = raw.trim()
                if (line.isEmpty() || line.startsWith("#")) continue
                val posix = line.replace('\\', '/').removePrefix("./")
                val relCandidate = if (pfDir.isEmpty()) posix else "$pfDir/$posix"
                val match = tracksByNormRel[posix.lowercase(Locale.US)]
                    ?: tracksByNormRel[relCandidate.lowercase(Locale.US)]
                if (match != null) ids.add(match.id)
            }
            if (ids.isNotEmpty()) {
                playlists.add(Playlist(id = playlistIdForName(name), name = name, trackIds = ids))
                seenNames.add(name.lowercase(Locale.US))
            }
        }

        // Preserve any synced playlists whose tracks are present in this folder
        for (prevPl in previousPlaylists) {
            if (prevPl.name.lowercase(Locale.US) in seenNames) continue
            val kept = prevPl.trackIds.filter { it in validIds }
            if (kept.isNotEmpty()) {
                playlists.add(prevPl.copy(trackIds = kept))
                seenNames.add(prevPl.name.lowercase(Locale.US))
            }
        }

        // Also build top-level subfolder playlists if tracks are organized in folders
        val folderGroups = LinkedHashMap<String, MutableList<String>>()
        for (t in tracks) {
            val slash = t.relativePath.indexOf('/')
            if (slash > 0) {
                val top = t.relativePath.substring(0, slash)
                folderGroups.getOrPut(top) { ArrayList() }.add(t.id)
            }
        }
        for ((folderName, tids) in folderGroups) {
            if (folderName.lowercase(Locale.US) !in seenNames && tids.isNotEmpty()) {
                playlists.add(
                    Playlist(
                        id = playlistIdForName("folder:$folderName"),
                        name = folderName,
                        trackIds = tids,
                    ),
                )
            }
        }
        return playlists
    }
}
