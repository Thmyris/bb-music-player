package com.barkbark.musicplayer.replaygain

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.BaseAudioProcessor
import androidx.media3.common.util.UnstableApi
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.abs

/**
 * ExoPlayer PCM [AudioProcessor] that applies ReplayGain scaling in real time with
 * smooth short-ramp gain transitions to eliminate clicks when changing settings or tracks.
 *
 * Supports 16-bit, 24-bit, and 32-bit integer PCM as well as 32-bit float PCM.
 * Unrecognized encodings safely bypass the processor rather than failing playback.
 */
@OptIn(UnstableApi::class)
class ReplayGainAudioProcessor : BaseAudioProcessor() {

    @Volatile
    private var targetMultiplier: Float = 1.0f

    private var currentMultiplier: Float = 1.0f
    private var channels: Int = 2

    fun setLinearMultiplier(multiplier: Float) {
        val safe = multiplier.coerceIn(0.0f, 16.0f)
        targetMultiplier = safe
    }

    fun getTargetMultiplier(): Float = targetMultiplier

    override fun onConfigure(
        inputAudioFormat: AudioProcessor.AudioFormat,
    ): AudioProcessor.AudioFormat {
        return when (inputAudioFormat.encoding) {
            C.ENCODING_PCM_16BIT,
            C.ENCODING_PCM_24BIT,
            C.ENCODING_PCM_32BIT,
            C.ENCODING_PCM_FLOAT,
            -> {
                channels = inputAudioFormat.channelCount.coerceAtLeast(1)
                inputAudioFormat
            }
            else -> AudioProcessor.AudioFormat.NOT_SET
        }
    }

    override fun onFlush(streamMetadata: AudioProcessor.StreamMetadata) {
        currentMultiplier = targetMultiplier
    }

    override fun onReset() {
        currentMultiplier = 1.0f
        targetMultiplier = 1.0f
    }

    override fun queueInput(inputBuffer: ByteBuffer) {
        val remaining = inputBuffer.remaining()
        if (remaining == 0) return

        inputBuffer.order(ByteOrder.nativeOrder())
        val outputBuffer = replaceOutputBuffer(remaining)
        val target = targetMultiplier
        val encoding = inputAudioFormat.encoding

        // Fast pass-through if unity gain and not ramping
        if (abs(currentMultiplier - 1.0f) < 1e-6f && abs(target - 1.0f) < 1e-6f) {
            outputBuffer.put(inputBuffer)
            outputBuffer.flip()
            return
        }

        val ch = channels
        val rampFrames = 64

        when (encoding) {
            C.ENCODING_PCM_16BIT -> {
                val totalFrames = remaining / (2 * ch)
                val step = computeRampStep(totalFrames, rampFrames, target)
                var framesLeftToRamp = if (step != 0f) minOf(rampFrames, totalFrames) else 0
                for (frame in 0 until totalFrames) {
                    val g = advanceRamp(target, step, framesLeftToRamp).also {
                        if (framesLeftToRamp > 0) framesLeftToRamp--
                    }
                    for (c in 0 until ch) {
                        val s = inputBuffer.short
                        val scaled = (s * g).toInt()
                            .coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
                        outputBuffer.putShort(scaled.toShort())
                    }
                }
                copyTrailingBytes(inputBuffer, outputBuffer)
            }

            C.ENCODING_PCM_24BIT -> {
                val totalFrames = remaining / (3 * ch)
                val step = computeRampStep(totalFrames, rampFrames, target)
                var framesLeftToRamp = if (step != 0f) minOf(rampFrames, totalFrames) else 0
                for (frame in 0 until totalFrames) {
                    val g = advanceRamp(target, step, framesLeftToRamp).also {
                        if (framesLeftToRamp > 0) framesLeftToRamp--
                    }
                    for (c in 0 until ch) {
                        val b0 = inputBuffer.get().toInt() and 0xFF
                        val b1 = inputBuffer.get().toInt() and 0xFF
                        val b2 = inputBuffer.get().toInt() // sign-extended MSB
                        val sample24 = b0 or (b1 shl 8) or (b2 shl 16)
                        val scaled = (sample24.toDouble() * g.toDouble()).toInt()
                            .coerceIn( PCM24_MIN, PCM24_MAX )
                        outputBuffer.put(scaled.toByte())
                        outputBuffer.put((scaled shr 8).toByte())
                        outputBuffer.put((scaled shr 16).toByte())
                    }
                }
                copyTrailingBytes(inputBuffer, outputBuffer)
            }

            C.ENCODING_PCM_32BIT -> {
                val totalFrames = remaining / (4 * ch)
                val step = computeRampStep(totalFrames, rampFrames, target)
                var framesLeftToRamp = if (step != 0f) minOf(rampFrames, totalFrames) else 0
                for (frame in 0 until totalFrames) {
                    val g = advanceRamp(target, step, framesLeftToRamp).also {
                        if (framesLeftToRamp > 0) framesLeftToRamp--
                    }
                    val gd = g.toDouble()
                    for (c in 0 until ch) {
                        val s = inputBuffer.int
                        val scaled = (s.toDouble() * gd).toLong()
                            .coerceIn(Int.MIN_VALUE.toLong(), Int.MAX_VALUE.toLong())
                            .toInt()
                        outputBuffer.putInt(scaled)
                    }
                }
                copyTrailingBytes(inputBuffer, outputBuffer)
            }

            C.ENCODING_PCM_FLOAT -> {
                val totalFrames = remaining / (4 * ch)
                val step = computeRampStep(totalFrames, rampFrames, target)
                var framesLeftToRamp = if (step != 0f) minOf(rampFrames, totalFrames) else 0
                for (frame in 0 until totalFrames) {
                    val g = advanceRamp(target, step, framesLeftToRamp).also {
                        if (framesLeftToRamp > 0) framesLeftToRamp--
                    }
                    for (c in 0 until ch) {
                        val s = inputBuffer.float
                        val scaled = if (s.isFinite()) (s * g).coerceIn(-1.0f, 1.0f) else 0f
                        outputBuffer.putFloat(scaled)
                    }
                }
                copyTrailingBytes(inputBuffer, outputBuffer)
            }

            else -> {
                outputBuffer.put(inputBuffer)
            }
        }
        outputBuffer.flip()
    }

    private fun computeRampStep(totalFrames: Int, rampFrames: Int, target: Float): Float =
        if (totalFrames > 0 && abs(target - currentMultiplier) > 1e-6f) {
            (target - currentMultiplier) / minOf(rampFrames, totalFrames)
        } else {
            0f
        }

    private fun advanceRamp(target: Float, step: Float, framesLeftToRamp: Int): Float {
        if (framesLeftToRamp > 0) {
            currentMultiplier = if (framesLeftToRamp == 1) target else currentMultiplier + step
        }
        return currentMultiplier
    }

    private fun copyTrailingBytes(inputBuffer: ByteBuffer, outputBuffer: ByteBuffer) {
        while (inputBuffer.hasRemaining()) {
            outputBuffer.put(inputBuffer.get())
        }
    }

    companion object {
        private const val PCM24_MIN = -8_388_608
        private const val PCM24_MAX = 8_388_607
    }
}
