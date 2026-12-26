package com.barkbark.musicplayer.replaygain

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.util.UnstableApi
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.nio.ByteBuffer
import java.nio.ByteOrder

@OptIn(UnstableApi::class)
class ReplayGainAudioProcessorTest {

    @Test
    fun scalesPcm16AndClampsOverflow() {
        val processor = ReplayGainAudioProcessor()
        processor.configure(AudioProcessor.AudioFormat(48_000, 2, C.ENCODING_PCM_16BIT))
        processor.setLinearMultiplier(2.0f)
        processor.flush(AudioProcessor.StreamMetadata.DEFAULT) // snaps currentMultiplier to target (no ramp)

        val input = ByteBuffer.allocateDirect(8).order(ByteOrder.nativeOrder())
        input.putShort(10_000)
        input.putShort(-10_000)
        input.putShort(25_000)  // 50_000 -> clamps to 32767
        input.putShort(-25_000) // -50_000 -> clamps to -32768
        input.flip()

        processor.queueInput(input)
        val out = processor.output
        assertEquals(20_000.toShort(), out.short)
        assertEquals((-20_000).toShort(), out.short)
        assertEquals(Short.MAX_VALUE, out.short)
        assertEquals(Short.MIN_VALUE, out.short)
    }

    @Test
    fun scalesPcmFloatAndClamps() {
        val processor = ReplayGainAudioProcessor()
        processor.configure(AudioProcessor.AudioFormat(48_000, 2, C.ENCODING_PCM_FLOAT))
        processor.setLinearMultiplier(0.5f)
        processor.flush(AudioProcessor.StreamMetadata.DEFAULT)

        val input = ByteBuffer.allocateDirect(16).order(ByteOrder.nativeOrder())
        input.putFloat(0.8f)
        input.putFloat(-0.6f)
        input.putFloat(1.0f)
        input.putFloat(-1.0f)
        input.flip()

        processor.queueInput(input)
        val out = processor.output
        assertEquals(0.4f, out.float, 1e-5f)
        assertEquals(-0.3f, out.float, 1e-5f)
        assertEquals(0.5f, out.float, 1e-5f)
        assertEquals(-0.5f, out.float, 1e-5f)
    }

    @Test
    fun unityGainPassesThroughUnchanged() {
        val processor = ReplayGainAudioProcessor()
        processor.configure(AudioProcessor.AudioFormat(44_100, 1, C.ENCODING_PCM_16BIT))
        processor.setLinearMultiplier(1.0f)
        processor.flush(AudioProcessor.StreamMetadata.DEFAULT)

        val input = ByteBuffer.allocateDirect(4).order(ByteOrder.nativeOrder())
        input.putShort(12345)
        input.putShort(-23456)
        input.flip()

        processor.queueInput(input)
        val out = processor.output
        assertEquals(12345.toShort(), out.short)
        assertEquals((-23456).toShort(), out.short)
    }

    @Test
    fun scalesPcm24AndPcm32AndBypassesUnsupportedEncoding() {
        val processor = ReplayGainAudioProcessor()

        // 24-bit PCM scaling + clamping
        processor.configure(AudioProcessor.AudioFormat(96_000, 1, C.ENCODING_PCM_24BIT))
        assertTrue(processor.isActive)
        processor.setLinearMultiplier(2.0f)
        processor.flush(AudioProcessor.StreamMetadata.DEFAULT)

        val in24 = ByteBuffer.allocateDirect(6).order(ByteOrder.nativeOrder())
        // sample 1: +1_000_000 -> +2_000_000
        val s1 = 1_000_000
        in24.put(s1.toByte()); in24.put((s1 shr 8).toByte()); in24.put((s1 shr 16).toByte())
        // sample 2: -5_000_000 * 2 -> clamps to -8_388_608
        val s2 = -5_000_000
        in24.put(s2.toByte()); in24.put((s2 shr 8).toByte()); in24.put((s2 shr 16).toByte())
        in24.flip()

        processor.queueInput(in24)
        val out24 = processor.output
        fun read24(buf: ByteBuffer): Int {
            val b0 = buf.get().toInt() and 0xFF
            val b1 = buf.get().toInt() and 0xFF
            val b2 = buf.get().toInt()
            return b0 or (b1 shl 8) or (b2 shl 16)
        }
        assertEquals(2_000_000, read24(out24))
        assertEquals(-8_388_608, read24(out24))

        // 32-bit PCM scaling
        processor.reset()
        processor.configure(AudioProcessor.AudioFormat(96_000, 1, C.ENCODING_PCM_32BIT))
        assertTrue(processor.isActive)
        processor.setLinearMultiplier(0.5f)
        processor.flush(AudioProcessor.StreamMetadata.DEFAULT)

        val in32 = ByteBuffer.allocateDirect(8).order(ByteOrder.nativeOrder())
        in32.putInt(400_000_000)
        in32.putInt(-800_000_000)
        in32.flip()
        processor.queueInput(in32)
        val out32 = processor.output
        assertEquals(200_000_000, out32.int)
        assertEquals(-400_000_000, out32.int)

        // Unknown encoding cleanly bypasses without throwing UnhandledAudioFormatException
        processor.reset()
        val fmt = processor.configure(AudioProcessor.AudioFormat(44_100, 2, C.ENCODING_PCM_8BIT))
        assertEquals(AudioProcessor.AudioFormat.NOT_SET, fmt)
        assertFalse(processor.isActive)
    }
}
