package com.barkbark.musicplayer.replaygain

import android.content.Context
import android.media.AudioFormat
import android.media.MediaCodec
import android.media.MediaExtractor
import android.media.MediaFormat
import android.net.Uri
import android.os.ParcelFileDescriptor
import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.Track
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import java.io.File
import java.nio.ByteOrder
import kotlin.coroutines.coroutineContext

/**
 * On-device ReplayGain 2.0 scanner using Android's [MediaExtractor] + [MediaCodec] to decode
 * any supported audio file (MP3, FLAC, OGG, Opus, M4A, WAV) to PCM and analyze it via [EbuR128Analyzer].
 */
object AndroidReplayGainScanner {

    data class ScanProgress(
        val completed: Int,
        val total: Int,
        val currentTrackTitle: String,
    )

    suspend fun scanTrack(file: File): EbuR128Analyzer.TrackAnalysis? =
        scanTrackLocation(context = null, location = file.absolutePath)

    suspend fun scanTrackLocation(
        context: Context?,
        location: String,
    ): EbuR128Analyzer.TrackAnalysis? = withContext(Dispatchers.IO) {
        val extractor = MediaExtractor()
        var codec: MediaCodec? = null
        var pfd: ParcelFileDescriptor? = null
        try {
            if (location.startsWith("content://")) {
                if (context == null) return@withContext null
                pfd = context.contentResolver.openFileDescriptor(Uri.parse(location), "r")
                    ?: return@withContext null
                if (pfd.statSize == 0L) return@withContext null
                extractor.setDataSource(pfd.fileDescriptor)
            } else {
                val file = File(location)
                if (!file.isFile || file.length() == 0L) return@withContext null
                extractor.setDataSource(file.absolutePath)
            }
            var audioTrackIndex = -1
            var format: MediaFormat? = null
            for (i in 0 until extractor.trackCount) {
                val fmt = extractor.getTrackFormat(i)
                val mime = fmt.getString(MediaFormat.KEY_MIME) ?: ""
                if (mime.startsWith("audio/")) {
                    audioTrackIndex = i
                    format = fmt
                    break
                }
            }
            if (audioTrackIndex < 0 || format == null) return@withContext null

            extractor.selectTrack(audioTrackIndex)
            val mime = format.getString(MediaFormat.KEY_MIME) ?: return@withContext null
            var sampleRate = format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
            var channels = format.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
            if (sampleRate < 8000 || channels !in 1..8) return@withContext null
            format.setInteger(MediaFormat.KEY_PCM_ENCODING, AudioFormat.ENCODING_PCM_16BIT)
            var pcmEncoding = AudioFormat.ENCODING_PCM_16BIT
            var analyzer = EbuR128Analyzer(sampleRate, channels)

            codec = MediaCodec.createDecoderByType(mime)
            codec.configure(format, null, null, 0)
            codec.start()

            val bufferInfo = MediaCodec.BufferInfo()
            var inputDone = false
            var outputDone = false
            var emptyPollsAfterEos = 0
            var shortScratch = ShortArray(8192)
            var floatScratch = FloatArray(4096)

            while (!outputDone) {
                coroutineContext.ensureActive()

                if (!inputDone) {
                    val inIdx = codec.dequeueInputBuffer(10_000L)
                    if (inIdx >= 0) {
                        val inBuf = codec.getInputBuffer(inIdx)
                        if (inBuf != null) {
                            val read = extractor.readSampleData(inBuf, 0)
                            if (read < 0) {
                                codec.queueInputBuffer(
                                    inIdx, 0, 0, 0L, MediaCodec.BUFFER_FLAG_END_OF_STREAM,
                                )
                                inputDone = true
                            } else {
                                codec.queueInputBuffer(inIdx, 0, read, extractor.sampleTime, 0)
                                extractor.advance()
                            }
                        }
                    }
                }

                val outIdx = codec.dequeueOutputBuffer(bufferInfo, 10_000L)
                when {
                    outIdx >= 0 -> {
                        emptyPollsAfterEos = 0
                        val outBuf = codec.getOutputBuffer(outIdx)
                        if (outBuf != null && bufferInfo.size > 0) {
                            outBuf.position(bufferInfo.offset)
                            outBuf.limit(bufferInfo.offset + bufferInfo.size)
                            outBuf.order(ByteOrder.LITTLE_ENDIAN)
                            if (pcmEncoding == AudioFormat.ENCODING_PCM_FLOAT) {
                                val pcmFloats = bufferInfo.size / 4
                                if (floatScratch.size < pcmFloats) {
                                    floatScratch = FloatArray(pcmFloats)
                                }
                                outBuf.asFloatBuffer().get(floatScratch, 0, pcmFloats)
                                analyzer.processFloat(floatScratch, pcmFloats)
                            } else {
                                val pcmShorts = bufferInfo.size / 2
                                if (shortScratch.size < pcmShorts) {
                                    shortScratch = ShortArray(pcmShorts)
                                }
                                outBuf.asShortBuffer().get(shortScratch, 0, pcmShorts)
                                analyzer.processPcm16(shortScratch, pcmShorts)
                            }
                        }
                        codec.releaseOutputBuffer(outIdx, false)
                        if ((bufferInfo.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM) != 0) {
                            outputDone = true
                        }
                    }
                    outIdx == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED -> {
                        emptyPollsAfterEos = 0
                        val newFmt = codec.outputFormat
                        val newRate = if (newFmt.containsKey(MediaFormat.KEY_SAMPLE_RATE)) {
                            newFmt.getInteger(MediaFormat.KEY_SAMPLE_RATE)
                        } else sampleRate
                        val newCh = if (newFmt.containsKey(MediaFormat.KEY_CHANNEL_COUNT)) {
                            newFmt.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
                        } else channels
                        pcmEncoding = if (newFmt.containsKey(MediaFormat.KEY_PCM_ENCODING)) {
                            newFmt.getInteger(MediaFormat.KEY_PCM_ENCODING)
                        } else AudioFormat.ENCODING_PCM_16BIT
                        if ((newRate != sampleRate || newCh != channels) && newRate >= 8000 && newCh in 1..8) {
                            sampleRate = newRate
                            channels = newCh
                            analyzer = EbuR128Analyzer(sampleRate, channels)
                        }
                    }
                    else -> {
                        if (inputDone && ++emptyPollsAfterEos > 200) {
                            outputDone = true
                        }
                    }
                }
            }
            analyzer.finish()
        } catch (e: CancellationException) {
            throw e
        } catch (_: Exception) {
            null
        } finally {
            try {
                codec?.stop()
            } catch (_: Exception) {
            }
            try {
                codec?.release()
            } catch (_: Exception) {
            }
            try {
                extractor.release()
            } catch (_: Exception) {
            }
            try {
                pfd?.close()
            } catch (_: Exception) {
            }
        }
    }

    /**
     * Scans a list of tracks for ReplayGain 2.0:
     * - When [scanAlbumGain] is false (the default Track scan), computes per-track Gain & Peak only.
     * - When [scanAlbumGain] is true (Album scan), groups tracks by album (or parent folder when
     *   album is blank) and computes both Track Gain/Peak and combined Album Gain/Peak (rescanning
     *   complete albums if any track in an album is missing Album Gain).
     */
    suspend fun scanTracks(
        tracks: List<Track>,
        forceRescan: Boolean = false,
        scanAlbumGain: Boolean = false,
        context: Context? = null,
        onProgress: (ScanProgress) -> Unit = {},
    ): Map<String, ReplayGainInfo> = withContext(Dispatchers.IO) {
        fun albumGroupKey(t: Track): String =
            t.album.trim().ifBlank { t.relativePath.substringBeforeLast('/', "") }.lowercase()

        val candidates = when {
            forceRescan -> tracks
            scanAlbumGain -> {
                val albumsNeedingScan = tracks
                    .filter { it.replayGain?.trackGainDb == null || it.replayGain.albumGainDb == null }
                    .mapTo(HashSet()) { albumGroupKey(it) }
                tracks.filter { t ->
                    val key = albumGroupKey(t)
                    if (key.isNotBlank()) {
                        key in albumsNeedingScan
                    } else {
                        t.replayGain?.hasAnyGain() != true
                    }
                }
            }
            else -> tracks.filter { it.replayGain?.trackGainDb == null }
        }
        val analyses = LinkedHashMap<String, Pair<Track, EbuR128Analyzer.TrackAnalysis>>()
        candidates.forEachIndexed { index, track ->
            coroutineContext.ensureActive()
            onProgress(ScanProgress(index, candidates.size, track.title.ifBlank { track.relativePath }))
            val analysis = scanTrackLocation(context, track.localPath)
            if (analysis != null) {
                analyses[track.id] = track to analysis
            }
        }
        onProgress(ScanProgress(candidates.size, candidates.size, ""))

        if (!scanAlbumGain) {
            val results = LinkedHashMap<String, ReplayGainInfo>(analyses.size)
            for ((track, analysis) in analyses.values) {
                results[track.id] = ReplayGainInfo(
                    trackGainDb = analysis.trackGainDb,
                    trackPeak = analysis.trackPeak,
                    albumGainDb = track.replayGain?.albumGainDb,
                    albumPeak = track.replayGain?.albumPeak,
                    source = "scanned-android",
                )
            }
            return@withContext results
        }

        // Group by album (falling back to parent directory of relativePath) for Album Gain
        val byAlbum = analyses.values.groupBy { (track, _) -> albumGroupKey(track) }

        val results = LinkedHashMap<String, ReplayGainInfo>()
        for ((albumKey, group) in byAlbum) {
            val (albumGain, albumPeak) = if (albumKey.isNotBlank() && group.size > 1) {
                EbuR128Analyzer.computeAlbumGain(group.map { it.second })
            } else {
                null to null
            }
            for ((track, analysis) in group) {
                results[track.id] = ReplayGainInfo(
                    trackGainDb = analysis.trackGainDb,
                    trackPeak = analysis.trackPeak,
                    albumGainDb = albumGain ?: analysis.trackGainDb,
                    albumPeak = albumPeak ?: analysis.trackPeak,
                    source = "scanned-android",
                )
            }
        }
        results
    }
}
