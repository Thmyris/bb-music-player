package com.barkbark.musicplayer.replaygain

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.pow
import kotlin.math.sqrt
import kotlin.math.tan

/**
 * Pure-JVM ITU-R BS.1770-4 / EBU R128 loudness & peak analyzer calibrated to ReplayGain 2.0
 * (-18.0 LUFS reference level).
 *
 * Implements:
 * - Stage 1 K-weighting high-shelf pre-filter (+4 dB @ 1681.97 Hz)
 * - Stage 2 K-weighting RLB high-pass filter (38.135 Hz)
 * - Exact sample-rate-adaptive bilinear transform biquad coefficients (matching libebur128)
 * - 400 ms overlapping gating blocks (100 ms hop / 75% overlap)
 * - Dual-stage gating (-70 LUFS absolute gate, -10 LU relative gate)
 * - Sample peak tracking + Album-level combined loudness calculation
 */
class EbuR128Analyzer(
    val sampleRate: Int,
    val channels: Int,
) {
    init {
        require(sampleRate >= 8000) { "Unsupported sample rate: $sampleRate" }
        require(channels in 1..8) { "Unsupported channel count: $channels" }
    }

    private class Biquad(
        private val b0: Double,
        private val b1: Double,
        private val b2: Double,
        private val a1: Double,
        private val a2: Double,
    ) {
        private var z1 = 0.0
        private var z2 = 0.0

        fun process(x: Double): Double {
            val y = b0 * x + z1
            z1 = b1 * x - a1 * y + z2
            z2 = b2 * x - a2 * y
            return y
        }
    }

    private val stage1Filters: Array<Biquad>
    private val stage2Filters: Array<Biquad>
    private val channelWeights: DoubleArray

    // 100 ms sub-blocks; 4 consecutive sub-blocks = 400 ms gating block (75% overlap)
    private val hopFrames: Int = max(1, (sampleRate / 10.0).toInt())
    private var framesInCurrentHop: Int = 0
    private val currentHopSums: DoubleArray = DoubleArray(channels)
    private val subBlockEnergies: ArrayList<Double> = ArrayList(256)

    private var maxPeak: Double = 0.0
    private var totalFrames: Long = 0L

    init {
        val (s1b0, s1b1, s1b2, s1a1, s1a2) = computePreFilter(sampleRate.toDouble())
        val (s2b0, s2b1, s2b2, s2a1, s2a2) = computeRlbFilter(sampleRate.toDouble())
        stage1Filters = Array(channels) { Biquad(s1b0, s1b1, s1b2, s1a1, s1a2) }
        stage2Filters = Array(channels) { Biquad(s2b0, s2b1, s2b2, s2a1, s2a2) }
        channelWeights = DoubleArray(channels) { ch ->
            // ITU-R BS.1770-4 channel weights: L/R/C = 1.0, LFE (ch 3 in 5.1) = 0.0, Ls/Rs = 1.41
            when {
                channels == 6 && ch == 3 -> 0.0
                channels >= 5 && ch >= 4 -> 1.41
                else -> 1.0
            }
        }
    }

    /** Feeds interleaved signed 16-bit PCM samples. */
    fun processPcm16(samples: ShortArray, sampleCount: Int = samples.size) {
        val frames = sampleCount / channels
        var idx = 0
        for (f in 0 until frames) {
            for (ch in 0 until channels) {
                val x = samples[idx++].toDouble() / 32768.0
                val ax = abs(x)
                if (ax > maxPeak) maxPeak = ax
                val y = stage2Filters[ch].process(stage1Filters[ch].process(x))
                currentHopSums[ch] += y * y
            }
            framesInCurrentHop++
            totalFrames++
            if (framesInCurrentHop >= hopFrames) {
                flushHop()
            }
        }
    }

    /** Feeds interleaved normalized float PCM samples (-1.0..1.0). */
    fun processFloat(samples: FloatArray, sampleCount: Int = samples.size) {
        val frames = sampleCount / channels
        var idx = 0
        for (f in 0 until frames) {
            for (ch in 0 until channels) {
                val x = samples[idx++].toDouble()
                val ax = abs(x)
                if (ax > maxPeak) maxPeak = ax
                val y = stage2Filters[ch].process(stage1Filters[ch].process(x))
                currentHopSums[ch] += y * y
            }
            framesInCurrentHop++
            totalFrames++
            if (framesInCurrentHop >= hopFrames) {
                flushHop()
            }
        }
    }

    private fun flushHop() {
        var weightedMeanSq = 0.0
        val invFrames = 1.0 / framesInCurrentHop.toDouble()
        for (ch in 0 until channels) {
            weightedMeanSq += channelWeights[ch] * (currentHopSums[ch] * invFrames)
            currentHopSums[ch] = 0.0
        }
        subBlockEnergies.add(weightedMeanSq)
        framesInCurrentHop = 0
    }

    data class TrackAnalysis(
        val integratedLufs: Double,
        val trackGainDb: Float,
        val trackPeak: Float,
        val gatingBlocks: DoubleArray,
    )

    fun finish(): TrackAnalysis {
        val blocks = buildGatingBlocks()
        val lufs = computeIntegratedLoudness(blocks)
        val gainDb = (REPLAYGAIN_REFERENCE_LUFS - lufs).toFloat().coerceIn(-30f, 30f)
        val peak = maxPeak.toFloat().coerceAtLeast(0f)
        return TrackAnalysis(
            integratedLufs = lufs,
            trackGainDb = gainDb,
            trackPeak = peak,
            gatingBlocks = blocks,
        )
    }

    private fun buildGatingBlocks(): DoubleArray {
        val n = subBlockEnergies.size
        if (n >= 4) {
            val out = DoubleArray(n - 3)
            for (i in 0 until out.size) {
                out[i] = (
                    subBlockEnergies[i] +
                        subBlockEnergies[i + 1] +
                        subBlockEnergies[i + 2] +
                        subBlockEnergies[i + 3]
                    ) * 0.25
            }
            return out
        }
        // Very short clip (< 400 ms): fall back to overall energy so short tracks still get sane RG
        if (framesInCurrentHop > 0) flushHop()
        if (subBlockEnergies.isEmpty()) return DoubleArray(0)
        var sum = 0.0
        for (e in subBlockEnergies) sum += e
        return doubleArrayOf(sum / subBlockEnergies.size)
    }

    companion object {
        const val REPLAYGAIN_REFERENCE_LUFS = -18.0
        private const val ABS_GATE_THRESHOLD = 1e-7 // -0.691 + 10*log10(e) > -70 => e > 10^((-70+0.691)/10)
        private val ABS_GATE_ENERGY = 10.0.pow((-70.0 + 0.691) / 10.0)

        /** Computes ITU-R BS.1770-4 gated integrated loudness (LUFS) from 400 ms block energies. */
        fun computeIntegratedLoudness(blocks: DoubleArray): Double {
            if (blocks.isEmpty()) return REPLAYGAIN_REFERENCE_LUFS

            // 1. Absolute gate at -70 LUFS
            var absSum = 0.0
            var absCount = 0
            for (e in blocks) {
                if (e > ABS_GATE_ENERGY) {
                    absSum += e
                    absCount++
                }
            }
            if (absCount == 0) return REPLAYGAIN_REFERENCE_LUFS

            val ungatedMean = absSum / absCount
            // 2. Relative gate at -10 LU below ungated mean (factor 0.1 in energy)
            val relThreshold = ungatedMean * 0.1
            var relSum = 0.0
            var relCount = 0
            for (e in blocks) {
                if (e > relThreshold && e > ABS_GATE_ENERGY) {
                    relSum += e
                    relCount++
                }
            }
            val finalMean = if (relCount > 0) relSum / relCount else ungatedMean
            return -0.691 + 10.0 * log10(finalMean.coerceAtLeast(1e-12))
        }

        /** Computes album gain & peak across multiple track analyses. */
        fun computeAlbumGain(tracks: List<TrackAnalysis>): Pair<Float, Float> {
            val totalBlocks = tracks.sumOf { it.gatingBlocks.size }
            val combined = DoubleArray(totalBlocks)
            var pos = 0
            var maxAlbumPeak = 0f
            for (t in tracks) {
                System.arraycopy(t.gatingBlocks, 0, combined, pos, t.gatingBlocks.size)
                pos += t.gatingBlocks.size
                if (t.trackPeak > maxAlbumPeak) maxAlbumPeak = t.trackPeak
            }
            val lufs = computeIntegratedLoudness(combined)
            val gainDb = (REPLAYGAIN_REFERENCE_LUFS - lufs).toFloat().coerceIn(-30f, 30f)
            return gainDb to maxAlbumPeak
        }

        private data class Coeffs(
            val b0: Double,
            val b1: Double,
            val b2: Double,
            val a1: Double,
            val a2: Double,
        )

        // Stage 1: ITU-R BS.1770-4 high-shelf acoustic head model (+4 dB @ 1681.974 Hz)
        private fun computePreFilter(fs: Double): Coeffs {
            val f0 = 1681.974450955533
            val g = 3.999843853973347
            val q = 0.7071752369554196
            val k = tan(PI * f0 / fs)
            val vh = 10.0.pow(g / 20.0)
            val vb = vh.pow(0.4996667741545416)
            val a0 = 1.0 + k / q + k * k
            val b0 = (vh + vb * k / q + k * k) / a0
            val b1 = 2.0 * (k * k - vh) / a0
            val b2 = (vh - vb * k / q + k * k) / a0
            val a1 = 2.0 * (k * k - 1.0) / a0
            val a2 = (1.0 - k / q + k * k) / a0
            return Coeffs(b0, b1, b2, a1, a2)
        }

        // Stage 2: ITU-R BS.1770-4 RLB high-pass filter (38.135 Hz)
        private fun computeRlbFilter(fs: Double): Coeffs {
            val f0 = 38.13547087602444
            val q = 0.5003270373238773
            val k = tan(PI * f0 / fs)
            val a0 = 1.0 + k / q + k * k
            val b0 = 1.0
            val b1 = -2.0
            val b2 = 1.0
            val a1 = 2.0 * (k * k - 1.0) / a0
            val a2 = (1.0 - k / q + k * k) / a0
            return Coeffs(b0, b1, b2, a1, a2)
        }
    }
}
