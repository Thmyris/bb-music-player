package com.barkbark.musicplayer.replaygain

import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.ReplayGainMode
import com.barkbark.musicplayer.model.ReplayGainSettings
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ReplayGainCalculatorTest {

    private val sampleInfo = ReplayGainInfo(
        trackGainDb = -6.0f,
        trackPeak = 0.98f,
        albumGainDb = -4.0f,
        albumPeak = 1.0f,
    )

    @Test
    fun offModeReturnsUnity() {
        val res = ReplayGainCalculator.compute(
            sampleInfo,
            ReplayGainSettings(mode = ReplayGainMode.OFF, preampWithRgDb = 6f),
            shuffleEnabled = false,
        )
        assertEquals(1.0f, res.linearMultiplier, 1e-5f)
        assertEquals(0.0f, res.effectiveGainDb, 1e-4f)
        assertEquals("Off", res.sourceLabel)
        assertFalse(res.clippedPrevented)
    }

    @Test
    fun autoModeUsesAlbumWhenSequentialAndTrackWhenShuffled() {
        val settings = ReplayGainSettings(mode = ReplayGainMode.AUTO, preampWithRgDb = 0f, preventClipping = false)

        val sequential = ReplayGainCalculator.compute(sampleInfo, settings, shuffleEnabled = false)
        assertEquals("Album", sequential.sourceLabel)
        assertEquals(-4.0f, sequential.effectiveGainDb, 0.01f)

        val shuffled = ReplayGainCalculator.compute(sampleInfo, settings, shuffleEnabled = true)
        assertEquals("Track", shuffled.sourceLabel)
        assertEquals(-6.0f, shuffled.effectiveGainDb, 0.01f)
    }

    @Test
    fun clippingPreventionClampsMultiplierToInversePeak() {
        val hotInfo = ReplayGainInfo(trackGainDb = +6.0f, trackPeak = 0.8f)
        val settings = ReplayGainSettings(
            mode = ReplayGainMode.TRACK,
            preampWithRgDb = 3.0f, // total +9 dB (~2.818x), exceeds 1 / 0.8 = 1.25x
            preventClipping = true,
        )
        val res = ReplayGainCalculator.compute(hotInfo, settings, shuffleEnabled = false)
        assertTrue(res.clippedPrevented)
        assertEquals(1.25f, res.linearMultiplier, 1e-4f)
    }

    @Test
    fun untaggedTrackUsesPreampWithoutRg() {
        val settings = ReplayGainSettings(
            mode = ReplayGainMode.TRACK,
            preampWithRgDb = 2.0f,
            preampWithoutRgDb = -5.0f,
        )
        val res = ReplayGainCalculator.compute(null, settings, shuffleEnabled = false)
        assertEquals("No RG", res.sourceLabel)
        assertEquals(-5.0f, res.effectiveGainDb, 0.01f)
    }

    @Test
    fun perceptualVolumeCurveIsMonotonicAndBounded() {
        assertEquals(0f, ReplayGainCalculator.perceptualVolume(-0.2f), 1e-6f)
        assertEquals(0.25f, ReplayGainCalculator.perceptualVolume(0.5f), 1e-6f)
        assertEquals(1f, ReplayGainCalculator.perceptualVolume(1.5f), 1e-6f)
    }
}
