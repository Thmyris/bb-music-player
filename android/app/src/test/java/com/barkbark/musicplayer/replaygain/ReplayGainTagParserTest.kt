package com.barkbark.musicplayer.replaygain

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.ByteArrayOutputStream
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.charset.StandardCharsets

class ReplayGainTagParserTest {

    @get:Rule
    val tmp = TemporaryFolder()

    @Test
    fun parsesFlacVorbisComments() {
        val file = tmp.newFile("sample.flac")
        val vc = buildVorbisComment(
            "REPLAYGAIN_TRACK_GAIN=-7.25 dB",
            "REPLAYGAIN_TRACK_PEAK=0.951234",
            "REPLAYGAIN_ALBUM_GAIN=-6.10 dB",
            "REPLAYGAIN_ALBUM_PEAK=0.998000",
        )
        val out = ByteArrayOutputStream()
        out.write("fLaC".toByteArray(StandardCharsets.US_ASCII))
        // Last-block flag (0x80) | block type 4 (VORBIS_COMMENT)
        val header = (0x84 shl 24) or (vc.size and 0xFFFFFF)
        out.write(ByteBuffer.allocate(4).order(ByteOrder.BIG_ENDIAN).putInt(header).array())
        out.write(vc)
        file.writeBytes(out.toByteArray())

        val rg = ReplayGainTagParser.parseFile(file)
        assertNotNull(rg)
        assertEquals(-7.25f, rg!!.trackGainDb!!, 0.001f)
        assertEquals(0.951234f, rg.trackPeak!!, 0.0001f)
        assertEquals(-6.10f, rg.albumGainDb!!, 0.001f)
        assertEquals(0.998f, rg.albumPeak!!, 0.0001f)
    }

    @Test
    fun parsesOpusR128FixedPointGainWith5DbOffset() {
        val file = tmp.newFile("track.opus")
        // -1024 / 256 = -4.0 dB at -23 LUFS -> +1.0 dB at -18 LUFS
        val vc = buildVorbisComment("R128_TRACK_GAIN=-1024", "R128_ALBUM_GAIN=-512")
        val out = ByteArrayOutputStream()
        out.write("OggS".toByteArray(StandardCharsets.US_ASCII))
        out.write(ByteArray(24))
        out.write("OpusTags".toByteArray(StandardCharsets.US_ASCII))
        out.write(vc)
        file.writeBytes(out.toByteArray())

        val rg = ReplayGainTagParser.parseFile(file)
        assertNotNull(rg)
        assertEquals(1.0f, rg!!.trackGainDb!!, 0.01f)
        assertEquals(3.0f, rg.albumGainDb!!, 0.01f)
    }

    @Test
    fun parsesMp3Id3v2TxxxFrames() {
        val file = tmp.newFile("song.mp3")
        val frames = ByteArrayOutputStream()
        frames.write(buildId3TxxxFrame("REPLAYGAIN_TRACK_GAIN", "-8.40 dB"))
        frames.write(buildId3TxxxFrame("REPLAYGAIN_TRACK_PEAK", "0.880000"))
        val body = frames.toByteArray()

        val out = ByteArrayOutputStream()
        out.write("ID3".toByteArray(StandardCharsets.US_ASCII))
        out.write(byteArrayOf(3, 0, 0)) // ID3v2.3.0
        out.write(toSyncSafe(body.size))
        out.write(body)
        out.write(ByteArray(32)) // fake MP3 audio payload
        file.writeBytes(out.toByteArray())

        val rg = ReplayGainTagParser.parseFile(file)
        assertNotNull(rg)
        assertEquals(-8.40f, rg!!.trackGainDb!!, 0.01f)
        assertEquals(0.88f, rg.trackPeak!!, 0.001f)
    }

    @Test
    fun parsesMp4FreeformAtoms() {
        val file = tmp.newFile("song.m4a")
        val out = ByteArrayOutputStream()
        out.write(ByteArray(16))
        out.write(buildMp4Freeform("replaygain_track_gain", "-5.50 dB"))
        out.write(buildMp4Freeform("replaygain_track_peak", "0.910000"))
        file.writeBytes(out.toByteArray())

        val rg = ReplayGainTagParser.parseFile(file)
        assertNotNull(rg)
        assertEquals(-5.50f, rg!!.trackGainDb!!, 0.01f)
        assertEquals(0.91f, rg.trackPeak!!, 0.001f)
    }

    private fun buildVorbisComment(vararg entries: String): ByteArray {
        val out = ByteArrayOutputStream()
        val vendor = "BarkBarkTest".toByteArray(StandardCharsets.UTF_8)
        out.write(leInt(vendor.size))
        out.write(vendor)
        out.write(leInt(entries.size))
        for (e in entries) {
            val b = e.toByteArray(StandardCharsets.UTF_8)
            out.write(leInt(b.size))
            out.write(b)
        }
        return out.toByteArray()
    }

    private fun buildId3TxxxFrame(key: String, value: String): ByteArray {
        val payload = ByteArrayOutputStream()
        payload.write(3) // UTF-8
        payload.write(key.toByteArray(StandardCharsets.UTF_8))
        payload.write(0)
        payload.write(value.toByteArray(StandardCharsets.UTF_8))
        val p = payload.toByteArray()
        val out = ByteArrayOutputStream()
        out.write("TXXX".toByteArray(StandardCharsets.US_ASCII))
        out.write(beInt(p.size))
        out.write(byteArrayOf(0, 0))
        out.write(p)
        return out.toByteArray()
    }

    private fun buildMp4Freeform(name: String, value: String): ByteArray {
        val nameBytes = name.toByteArray(StandardCharsets.UTF_8)
        val valBytes = value.toByteArray(StandardCharsets.UTF_8)
        val nameAtom = ByteArrayOutputStream().apply {
            write(beInt(12 + nameBytes.size))
            write("name".toByteArray(StandardCharsets.US_ASCII))
            write(ByteArray(4))
            write(nameBytes)
        }.toByteArray()
        val dataAtom = ByteArrayOutputStream().apply {
            write(beInt(16 + valBytes.size))
            write("data".toByteArray(StandardCharsets.US_ASCII))
            write(ByteArray(8))
            write(valBytes)
        }.toByteArray()
        val total = 8 + nameAtom.size + dataAtom.size
        return ByteArrayOutputStream().apply {
            write(beInt(total))
            write("----".toByteArray(StandardCharsets.US_ASCII))
            write(nameAtom)
            write(dataAtom)
        }.toByteArray()
    }

    private fun leInt(v: Int): ByteArray = ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN).putInt(v).array()
    private fun beInt(v: Int): ByteArray = ByteBuffer.allocate(4).order(ByteOrder.BIG_ENDIAN).putInt(v).array()
    private fun toSyncSafe(v: Int): ByteArray = byteArrayOf(
        ((v ushr 21) and 0x7F).toByte(),
        ((v ushr 14) and 0x7F).toByte(),
        ((v ushr 7) and 0x7F).toByte(),
        (v and 0x7F).toByte(),
    )
}
