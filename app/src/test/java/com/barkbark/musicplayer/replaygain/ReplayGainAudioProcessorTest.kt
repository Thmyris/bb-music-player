package com.barkbark.musicplayer.replaygain

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.util.UnstableApi
import org.junit.Assert.assertEquals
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
}
