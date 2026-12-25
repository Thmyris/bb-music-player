package com.barkbark.musicplayer.replaygain

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.BaseAudioProcessor
import androidx.media3.common.util.UnstableApi
import java.nio.ByteBuffer
import kotlin.math.abs

/**
 * ExoPlayer PCM [AudioProcessor] that applies ReplayGain scaling in real time with
 * smooth short-ramp gain transitions to eliminate clicks when changing settings or tracks.
 *
 * Supports both 16-bit integer PCM and 32-bit float PCM.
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
        if (inputAudioFormat.encoding != C.ENCODING_PCM_16BIT &&
            inputAudioFormat.encoding != C.ENCODING_PCM_FLOAT
        ) {
            throw AudioProcessor.UnhandledAudioFormatException(inputAudioFormat)
        }
        channels = inputAudioFormat.channelCount.coerceAtLeast(1)
        return inputAudioFormat
    }

    override fun isActive(): Boolean = inputAudioFormat != AudioProcessor.AudioFormat.NOT_SET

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
                val step = if (totalFrames > 0 && abs(target - currentMultiplier) > 1e-6f) {
                    (target - currentMultiplier) / minOf(rampFrames, totalFrames)
                } else {
                    0f
                }
                var framesLeftToRamp = if (step != 0f) minOf(rampFrames, totalFrames) else 0
                for (frame in 0 until totalFrames) {
                    if (framesLeftToRamp > 0) {
                        currentMultiplier += step
                        framesLeftToRamp--
                        if (framesLeftToRamp == 0) currentMultiplier = target
                    }
                    val g = currentMultiplier
                    for (c in 0 until ch) {
                        val s = inputBuffer.short
                        val scaled = (s * g).toInt()
                            .coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
                        outputBuffer.putShort(scaled.toShort())
                    }
                }
                // Copy any trailing partial frame defensively
                while (inputBuffer.hasRemaining()) {
                    outputBuffer.put(inputBuffer.get())
                }
            }

            C.ENCODING_PCM_FLOAT -> {
                val totalFrames = remaining / (4 * ch)
                val step = if (totalFrames > 0 && abs(target - currentMultiplier) > 1e-6f) {
                    (target - currentMultiplier) / minOf(rampFrames, totalFrames)
                } else {
                    0f
                }
                var framesLeftToRamp = if (step != 0f) minOf(rampFrames, totalFrames) else 0
                for (frame in 0 until totalFrames) {
                    if (framesLeftToRamp > 0) {
                        currentMultiplier += step
                        framesLeftToRamp--
                        if (framesLeftToRamp == 0) currentMultiplier = target
                    }
                    val g = currentMultiplier
                    for (c in 0 until ch) {
                        val s = inputBuffer.float
                        val scaled = (s * g).coerceIn(-1.0f, 1.0f)
                        outputBuffer.putFloat(scaled)
                    }
                }
                while (inputBuffer.hasRemaining()) {
                    outputBuffer.put(inputBuffer.get())
                }
            }
        }
        outputBuffer.flip()
    }
}
