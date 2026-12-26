package com.barkbark.musicplayer.replaygain

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.math.PI
import kotlin.math.pow
import kotlin.math.sin

class EbuR128AnalyzerTest {

    private fun generateStereoSine(
        sampleRate: Int,
        seconds: Double,
        freqHz: Double,
        amplitude: Double,
    ): ShortArray {
        val frames = (sampleRate * seconds).toInt()
        val out = ShortArray(frames * 2)
        for (i in 0 until frames) {
            val s = (sin(2.0 * PI * freqHz * i / sampleRate) * amplitude * 32767.0)
                .toInt()
                .coerceIn(Short.MIN_VALUE.toInt(), Short.MAX_VALUE.toInt())
                .toShort()
            out[i * 2] = s
            out[i * 2 + 1] = s
        }
        return out
    }

    @Test
    fun stereo1kHzSineMatchesItuBs1770ReferenceAndRelativeLevels() {
        // Per ITU-R BS.1770-4, the K-weighting filter has +0.691 dB gain at 1 kHz, which cancels the
        // -0.691 offset. For stereo 1 kHz sine at peak A = 0.5 (-6.02 dBFS), mean_sq per ch = A^2 / 2,
        // summed across L+R = A^2, so expected integrated loudness is 20*log10(0.5) = -6.02 LUFS
        // and ReplayGain 2.0 (-18 LUFS reference) is -18 - (-6.02) = -11.98 dB.
        val loud = EbuR128Analyzer(48_000, 2)
        loud.processPcm16(generateStereoSine(48_000, 2.0, 1000.0, 0.5))
        val loudRes = loud.finish()

        val quiet = EbuR128Analyzer(48_000, 2)
        quiet.processPcm16(generateStereoSine(48_000, 2.0, 1000.0, 0.0625)) // -18.06 dB quieter
        val quietRes = quiet.finish()

        assertEquals(0.5f, loudRes.trackPeak, 0.01f)
        assertEquals(0.0625f, quietRes.trackPeak, 0.005f)
        // Exact 18.06 dB delta between amplitude 0.5 and 0.0625
        assertEquals(18.06, loudRes.integratedLufs - quietRes.integratedLufs, 0.25)
        assertEquals(-18.06f, loudRes.trackGainDb - quietRes.trackGainDb, 0.25f)
        // Exact ITU-R BS.1770-4 absolute loudness (-6.02 LUFS) and RG gain (-11.98 dB)
        assertEquals(-6.02, loudRes.integratedLufs, 0.15)
        assertEquals(-11.98f, loudRes.trackGainDb, 0.15f)
    }

    @Test
    fun sampleRates44100And48000AgreeClosely() {
        val a48 = EbuR128Analyzer(48_000, 2)
        a48.processPcm16(generateStereoSine(48_000, 2.0, 1000.0, 0.25))
        val r48 = a48.finish()

        val a44 = EbuR128Analyzer(44_100, 2)
        a44.processPcm16(generateStereoSine(44_100, 2.0, 1000.0, 0.25))
        val r44 = a44.finish()

        assertEquals(r48.integratedLufs, r44.integratedLufs, 0.2)
    }

    @Test
    fun silenceGatingIgnoresLongSilentLeadInAndOut() {
        val toneOnly = EbuR128Analyzer(48_000, 2)
        toneOnly.processPcm16(generateStereoSine(48_000, 4.0, 1000.0, 0.25))
        val rTone = toneOnly.finish()

        val withSilence = EbuR128Analyzer(48_000, 2)
        withSilence.processPcm16(ShortArray(48_000 * 2 * 4)) // 4s silence
        withSilence.processPcm16(generateStereoSine(48_000, 4.0, 1000.0, 0.25))
        withSilence.processPcm16(ShortArray(48_000 * 2 * 4)) // 4s silence
        val rSil = withSilence.finish()

        // Without gating, 8s silence + 4s tone would drop loudness by -4.77 dB.
        // With BS.1770 gating, only the 6 boundary overlap blocks differ (~0.3 LU on a 4s tone).
        assertEquals(rTone.integratedLufs, rSil.integratedLufs, 0.4)
    }

    @Test
    fun albumGainCombinesTracksInEnergyDomain() {
        val a1 = EbuR128Analyzer(48_000, 2).apply {
            processPcm16(generateStereoSine(48_000, 1.5, 1000.0, 0.5))
        }.finish()
        val a2 = EbuR128Analyzer(48_000, 2).apply {
            processPcm16(generateStereoSine(48_000, 1.5, 1000.0, 0.125))
        }.finish()

        val (albumGain, albumPeak) = EbuR128Analyzer.computeAlbumGain(listOf(a1, a2))
        assertEquals(a1.trackPeak, albumPeak, 1e-4f)
        // Album gain should lie between loud track gain and quiet track gain (closer to loud)
        assertTrue(albumGain > a1.trackGainDb && albumGain < a2.trackGainDb)
    }
}
