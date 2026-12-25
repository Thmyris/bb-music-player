package com.barkbark.musicplayer.replaygain

import android.content.Context
import android.net.Uri
import com.barkbark.musicplayer.model.ReplayGainInfo
import java.io.Closeable
import java.io.EOFException
import java.io.File
import java.io.FileInputStream
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.channels.FileChannel
import java.nio.charset.Charset
import java.nio.charset.StandardCharsets
import java.util.Locale

/**
 * Pure-JVM binary tag reader for ReplayGain metadata across common audio formats:
 * - FLAC (Vorbis Comment metadata block)
 * - Ogg Vorbis & Ogg Opus (VorbisComment / OpusTags, including R128_*_GAIN Q7.8 -> -18 LUFS)
 * - MP3 (ID3v2.3 / ID3v2.4 TXXX & RVA2 frames, plus APEv2 footer)
 * - MP4 / M4A (iTunes freeform `----` atoms)
 */
object ReplayGainTagParser {

    private interface SeekableInput : Closeable {
        val length: Long
        var position: Long
        fun readFully(dst: ByteArray)
        fun readInt(): Int
    }

    private class RafSeekableInput(private val raf: RandomAccessFile) : SeekableInput {
        override val length: Long get() = raf.length()
        override var position: Long
            get() = raf.filePointer
            set(value) = raf.seek(value)
        override fun readFully(dst: ByteArray) = raf.readFully(dst)
        override fun readInt(): Int = raf.readInt()
        override fun close() = raf.close()
    }

    private class ChannelSeekableInput(
        private val fis: FileInputStream,
        private val pfd: Closeable,
    ) : SeekableInput {
        private val ch: FileChannel = fis.channel
        override val length: Long get() = ch.size()
        override var position: Long
            get() = ch.position()
            set(value) {
                ch.position(value)
            }

        override fun readFully(dst: ByteArray) {
            val buf = ByteBuffer.wrap(dst)
            while (buf.hasRemaining()) {
                val n = ch.read(buf)
                if (n < 0) throw EOFException()
            }
        }

        override fun readInt(): Int {
            val b = ByteArray(4)
            readFully(b)
            return bigEndianInt(b, 0)
        }

        override fun close() {
            runCatching { fis.close() }
            runCatching { pfd.close() }
        }
    }

    fun parseFile(file: File): ReplayGainInfo? {
        if (!file.isFile || file.length() < 12) return null
        val ext = file.extension.lowercase(Locale.US)
        return parseFromProvider(ext) { RafSeekableInput(RandomAccessFile(file, "r")) }
    }

    fun parseLocation(context: Context?, location: String, pathHint: String = ""): ReplayGainInfo? {
        if (!location.startsWith("content://")) {
            return parseFile(File(location))
        }
        if (context == null) return null
        val ext = pathHint.substringAfterLast('/').substringAfterLast('.', "")
            .takeIf { pathHint.substringAfterLast('/').contains('.') }
            .orEmpty()
            .lowercase(Locale.US)
        return parseFromProvider(ext) {
            val pfd = context.contentResolver.openFileDescriptor(Uri.parse(location), "r")
                ?: throw EOFException("Cannot open descriptor")
            ChannelSeekableInput(FileInputStream(pfd.fileDescriptor), pfd)
        }
    }

    private fun parseFromProvider(ext: String, opener: () -> SeekableInput): ReplayGainInfo? {
        return try {
            val primary = when (ext) {
                "flac" -> opener().use { parseFlac(it) }
                "ogg", "oga", "opus" -> opener().use { parseOgg(it) }
                "mp3" -> opener().use { parseId3v2(it) } ?: opener().use { parseApeV2(it) }
                "m4a", "mp4", "aac" -> opener().use { parseMp4(it) }
                else -> opener().use { parseId3v2(it) }
                    ?: opener().use { parseFlac(it) }
                    ?: opener().use { parseOgg(it) }
                    ?: opener().use { parseApeV2(it) }
            }
            primary?.takeIf { it.hasAnyGain() || it.trackPeak != null || it.albumPeak != null }
        } catch (_: Exception) {
            null
        }
    }

    internal fun parseGainDb(raw: String?): Float? {
        if (raw.isNullOrBlank()) return null
        val cleaned = raw.trim()
            .replace("dB", "", ignoreCase = true)
            .replace(",", ".")
            .trim()
        return cleaned.toFloatOrNull()?.takeIf { it.isFinite() }
    }

    internal fun parsePeak(raw: String?): Float? {
        if (raw.isNullOrBlank()) return null
        val cleaned = raw.trim().replace(",", ".")
        return cleaned.toFloatOrNull()?.takeIf { it.isFinite() && it >= 0f }
    }

    internal fun fromTagMap(tags: Map<String, String>, source: String = "tag"): ReplayGainInfo? {
        val norm = HashMap<String, String>(tags.size)
        for ((k, v) in tags) {
            norm[k.trim().uppercase(Locale.US)] = v.trim()
        }

        // Standard ReplayGain tags (-18 LUFS reference)
        var trackGain = parseGainDb(norm["REPLAYGAIN_TRACK_GAIN"])
        val trackPeak = parsePeak(norm["REPLAYGAIN_TRACK_PEAK"])
        var albumGain = parseGainDb(norm["REPLAYGAIN_ALBUM_GAIN"])
        val albumPeak = parsePeak(norm["REPLAYGAIN_ALBUM_PEAK"])

        // Opus R128_*_GAIN tags (Q7.8 fixed-point, -23 LUFS reference -> add +5.0 dB for -18 LUFS)
        if (trackGain == null) {
            norm["R128_TRACK_GAIN"]?.toIntOrNull()?.let { q78 ->
                trackGain = (q78 / 256.0 + 5.0).toFloat()
            }
        }
        if (albumGain == null) {
            norm["R128_ALBUM_GAIN"]?.toIntOrNull()?.let { q78 ->
                albumGain = (q78 / 256.0 + 5.0).toFloat()
            }
        }

        if (trackGain == null && trackPeak == null && albumGain == null && albumPeak == null) {
            return null
        }
        return ReplayGainInfo(
            trackGainDb = trackGain,
            trackPeak = trackPeak,
            albumGainDb = albumGain,
            albumPeak = albumPeak,
            source = source,
        )
    }

    private fun parseFlac(raf: SeekableInput): ReplayGainInfo? {
        if (raf.length < 12) return null
        val magic = ByteArray(4)
        raf.readFully(magic)
        if (String(magic, StandardCharsets.US_ASCII) != "fLaC") return null

        var isLast = false
        while (!isLast && raf.position + 4 <= raf.length) {
            val header = raf.readInt()
            isLast = (header ushr 31) != 0
            val blockType = (header ushr 24) and 0x7F
            val blockLen = header and 0x00FFFFFF
            if (blockLen < 0 || raf.position + blockLen > raf.length) break
            if (blockType == 4 && blockLen <= 4 * 1024 * 1024) {
                val data = ByteArray(blockLen)
                raf.readFully(data)
                return fromTagMap(parseVorbisCommentBlock(data, 0), "flac")
            } else {
                raf.position += blockLen
            }
        }
        return null
    }

    private fun parseOgg(input: SeekableInput): ReplayGainInfo? {
        if (input.length < 12) return null
        // Read up to first 256 KB of Ogg pages to locate VorbisComment / OpusTags packet
        val maxRead = minOf(input.length, 256L * 1024L).toInt()
        val bytes = ByteArray(maxRead)
        input.readFully(bytes)

        val opusMarker = "OpusTags".toByteArray(StandardCharsets.US_ASCII)
        val opusIdx = indexOf(bytes, opusMarker)
        if (opusIdx >= 0) {
            return fromTagMap(parseVorbisCommentBlock(bytes, opusIdx + opusMarker.size), "opus")
        }

        val vorbisMarker = byteArrayOf(0x03, 'v'.code.toByte(), 'o'.code.toByte(), 'r'.code.toByte(), 'b'.code.toByte(), 'i'.code.toByte(), 's'.code.toByte())
        val vorbisIdx = indexOf(bytes, vorbisMarker)
        if (vorbisIdx >= 0) {
            return fromTagMap(parseVorbisCommentBlock(bytes, vorbisIdx + vorbisMarker.size), "ogg")
        }
        return null
    }

    internal fun parseVorbisCommentBlock(data: ByteArray, offset: Int): Map<String, String> {
        val result = LinkedHashMap<String, String>()
        if (offset + 8 > data.size) return result
        val buf = ByteBuffer.wrap(data, offset, data.size - offset).order(ByteOrder.LITTLE_ENDIAN)
        val vendorLen = buf.int
        if (vendorLen < 0 || vendorLen > buf.remaining()) return result
        buf.position(buf.position() + vendorLen)
        if (buf.remaining() < 4) return result
        val count = buf.int.coerceAtMost(2048)
        for (i in 0 until count) {
            if (buf.remaining() < 4) break
            val len = buf.int
            if (len < 0 || len > buf.remaining()) break
            val strBytes = ByteArray(len)
            buf.get(strBytes)
            val entry = String(strBytes, StandardCharsets.UTF_8)
            val eq = entry.indexOf('=')
            if (eq > 0) {
                result[entry.substring(0, eq)] = entry.substring(eq + 1)
            }
        }
        return result
    }

    private fun parseId3v2(raf: SeekableInput): ReplayGainInfo? {
        if (raf.length < 12) return null
        val header = ByteArray(10)
        raf.readFully(header)
        if (header[0] != 'I'.code.toByte() || header[1] != 'D'.code.toByte() || header[2] != '3'.code.toByte()) {
            return null
        }
        val major = header[3].toInt() and 0xFF
        val flags = header[5].toInt() and 0xFF
        val tagSize = syncSafeInt(header, 6)
        if (major < 3 || tagSize <= 0 || tagSize > 16 * 1024 * 1024) return null

        val data = ByteArray(minOf(tagSize.toLong(), raf.length - 10).toInt())
        raf.readFully(data)

        var pos = 0
        // Skip extended header if present
        if ((flags and 0x40) != 0 && pos + 4 <= data.size) {
            val extSize = if (major == 4) syncSafeInt(data, pos) else bigEndianInt(data, pos)
            pos += if (major == 4) extSize else (4 + extSize)
        }

        val tags = LinkedHashMap<String, String>()
        var rva2TrackGain: Float? = null
        var rva2TrackPeak: Float? = null
        var rva2AlbumGain: Float? = null
        var rva2AlbumPeak: Float? = null

        while (pos + 10 <= data.size) {
            if (data[pos].toInt() == 0) break // padding
            val frameId = String(data, pos, 4, StandardCharsets.ISO_8859_1)
            val frameSize = if (major == 4) syncSafeInt(data, pos + 4) else bigEndianInt(data, pos + 4)
            pos += 10
            if (frameSize <= 0 || pos + frameSize > data.size) break

            if (frameId == "TXXX") {
                parseId3Txxx(data, pos, frameSize)?.let { (k, v) -> tags[k] = v }
            } else if (frameId == "RVA2") {
                parseId3Rva2(data, pos, frameSize)?.let { (ident, gain, peak) ->
                    if (ident.equals("album", ignoreCase = true)) {
                        rva2AlbumGain = gain
                        rva2AlbumPeak = peak
                    } else {
                        rva2TrackGain = gain
                        rva2TrackPeak = peak
                    }
                }
            }
            pos += frameSize
        }

        val fromTxxx = fromTagMap(tags, "id3v2")
        val fromRva2 = if (rva2TrackGain != null || rva2AlbumGain != null) {
            ReplayGainInfo(rva2TrackGain, rva2TrackPeak, rva2AlbumGain, rva2AlbumPeak, "rva2")
        } else null

        return fromTxxx?.mergeWith(fromRva2) ?: fromRva2
    }

    private fun parseId3Txxx(data: ByteArray, start: Int, len: Int): Pair<String, String>? {
        if (len < 2) return null
        val enc = data[start].toInt() and 0xFF
        val payload = data.copyOfRange(start + 1, start + len)
        val (charset, doubleNull) = when (enc) {
            0 -> StandardCharsets.ISO_8859_1 to false
            1 -> StandardCharsets.UTF_16 to true
            2 -> StandardCharsets.UTF_16BE to true
            3 -> StandardCharsets.UTF_8 to false
            else -> return null
        }

        val sep = if (doubleNull) {
            findDoubleZero(payload)
        } else {
            payload.indexOf(0)
        }
        if (sep < 0) return null

        val descBytes = payload.copyOfRange(0, sep)
        val valStart = sep + if (doubleNull) 2 else 1
        if (valStart >= payload.size) return null
        val valBytes = payload.copyOfRange(valStart, payload.size)

        val desc = decodeText(descBytes, charset).trim('\u0000', ' ')
        val value = decodeText(valBytes, charset).trim('\u0000', ' ')
        return if (desc.isNotEmpty() && value.isNotEmpty()) desc to value else null
    }

    private fun parseId3Rva2(data: ByteArray, start: Int, len: Int): Triple<String, Float, Float?>? {
        var i = start
        val end = start + len
        while (i < end && data[i].toInt() != 0) i++
        if (i >= end) return null
        val ident = String(data, start, i - start, StandardCharsets.ISO_8859_1)
        i++ // skip null
        while (i + 4 <= end) {
            val channelType = data[i].toInt() and 0xFF
            val rawAdj = ((data[i + 1].toInt() shl 8) or (data[i + 2].toInt() and 0xFF)).toShort()
            val peakBits = data[i + 3].toInt() and 0xFF
            val peakBytes = (peakBits + 7) / 8
            i += 4
            if (i + peakBytes > end) break
            var peakVal: Float? = null
            if (peakBits in 1..32 && peakBytes > 0) {
                var rawPeak = 0L
                for (b in 0 until peakBytes) {
                    rawPeak = (rawPeak shl 8) or (data[i + b].toLong() and 0xFFL)
                }
                val denom = (1L shl (peakBits - 1).coerceAtLeast(1)).toFloat()
                peakVal = rawPeak.toFloat() / denom
            }
            i += peakBytes
            if (channelType == 1) { // Master volume
                return Triple(ident, rawAdj / 512.0f, peakVal)
            }
        }
        return null
    }

    private fun parseApeV2(raf: SeekableInput): ReplayGainInfo? {
        val len = raf.length
        if (len < 32) return null
        // Check footer at EOF or before 128-byte ID3v1 tag
        val offsets = listOf(len - 32, len - 160).filter { it >= 0 }
        for (footerPos in offsets) {
            raf.position = footerPos
            val footer = ByteArray(32)
            raf.readFully(footer)
            if (String(footer, 0, 8, StandardCharsets.US_ASCII) != "APETAGEX") continue
            val buf = ByteBuffer.wrap(footer).order(ByteOrder.LITTLE_ENDIAN)
            val tagSize = buf.getInt(12)
            val itemCount = buf.getInt(16).coerceAtMost(2048)
            val bodySize = tagSize - 32
            val bodyStart = footerPos - bodySize
            if (bodySize <= 0 || bodySize > 4 * 1024 * 1024 || bodyStart < 0) continue

            raf.position = bodyStart
            val body = ByteArray(bodySize)
            raf.readFully(body)
            val tags = LinkedHashMap<String, String>()
            var p = 0
            for (idx in 0 until itemCount) {
                if (p + 8 > body.size) break
                val valLen = ByteBuffer.wrap(body, p, 4).order(ByteOrder.LITTLE_ENDIAN).int
                p += 8 // skip value len + flags
                val keyStart = p
                while (p < body.size && body[p].toInt() != 0) p++
                if (p >= body.size) break
                val key = String(body, keyStart, p - keyStart, StandardCharsets.US_ASCII)
                p++ // null separator
                if (valLen < 0 || p + valLen > body.size) break
                val value = String(body, p, valLen, StandardCharsets.UTF_8)
                p += valLen
                tags[key] = value
            }
            return fromTagMap(tags, "apev2")
        }
        return null
    }

    private fun parseMp4(input: SeekableInput): ReplayGainInfo? {
        if (input.length < 16) return null
        // Scan MP4 freeform `----` atoms (com.apple.iTunes + name + data) up to 2 MB metadata scan
        val maxRead = minOf(input.length, 2L * 1024L * 1024L).toInt()
        val data = ByteArray(maxRead)
        input.readFully(data)

        val marker = "----".toByteArray(StandardCharsets.US_ASCII)
        val tags = LinkedHashMap<String, String>()
        var searchFrom = 4
        while (searchFrom < data.size - 16) {
            val idx = indexOf(data, marker, searchFrom)
            if (idx < 4) break
            val atomSize = bigEndianInt(data, idx - 4)
            if (atomSize in 24..(64 * 1024) && idx - 4 + atomSize <= data.size) {
                parseMp4Freeform(data, idx + 4, idx - 4 + atomSize)?.let { (k, v) -> tags[k] = v }
                searchFrom = idx - 4 + atomSize
            } else {
                searchFrom = idx + 4
            }
        }
        return fromTagMap(tags, "mp4")
    }

    private fun parseMp4Freeform(data: ByteArray, start: Int, end: Int): Pair<String, String>? {
        var pos = start
        var name: String? = null
        var value: String? = null
        while (pos + 8 <= end) {
            val size = bigEndianInt(data, pos)
            if (size < 8 || pos + size > end) break
            val type = String(data, pos + 4, 4, StandardCharsets.US_ASCII)
            when (type) {
                "name" -> if (size > 12) {
                    name = String(data, pos + 12, size - 12, StandardCharsets.UTF_8).trim()
                }
                "data" -> if (size > 16) {
                    value = String(data, pos + 16, size - 16, StandardCharsets.UTF_8).trim()
                }
            }
            pos += size
        }
        return if (name != null && value != null) name to value else null
    }

    private fun decodeText(bytes: ByteArray, charset: Charset): String {
        if (bytes.isEmpty()) return ""
        return String(bytes, charset).trimStart('\uFEFF')
    }

    private fun findDoubleZero(bytes: ByteArray): Int {
        var i = 0
        while (i + 1 < bytes.size) {
            if (bytes[i].toInt() == 0 && bytes[i + 1].toInt() == 0) return i
            i += 2
        }
        return -1
    }

    private fun syncSafeInt(b: ByteArray, o: Int): Int =
        ((b[o].toInt() and 0x7F) shl 21) or
            ((b[o + 1].toInt() and 0x7F) shl 14) or
            ((b[o + 2].toInt() and 0x7F) shl 7) or
            (b[o + 3].toInt() and 0x7F)

    private fun bigEndianInt(b: ByteArray, o: Int): Int =
        ((b[o].toInt() and 0xFF) shl 24) or
            ((b[o + 1].toInt() and 0xFF) shl 16) or
            ((b[o + 2].toInt() and 0xFF) shl 8) or
            (b[o + 3].toInt() and 0xFF)

    private fun indexOf(haystack: ByteArray, needle: ByteArray, from: Int = 0): Int {
        outer@ for (i in from..(haystack.size - needle.size)) {
            for (j in needle.indices) {
                if (haystack[i + j] != needle[j]) continue@outer
            }
            return i
        }
        return -1
    }
}
