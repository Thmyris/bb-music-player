package com.barkbark.musicplayer.model

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import kotlin.random.Random

class TrackDelayTest {

    @Test
    fun fixedAndDisabledDelays() {
        val off = TrackDelaySettings(enabled = false, delaySeconds = 180)
        assertEquals(0, off.pickDelaySeconds(Random(1)))
        assertEquals("Off", off.summary())
        assertEquals("Delay: Off", off.shortLabel())

        val fixed = TrackDelaySettings(enabled = true, delaySeconds = 180)
        assertEquals(180, fixed.pickDelaySeconds(Random(1)))
        assertEquals("3m between tracks", fixed.summary())
        assertEquals("Delay: 3m", fixed.shortLabel())
    }

    @Test
    fun normalizeClampsAndSwapsMinMax() {
        val raw = TrackDelaySettings(
            enabled = true,
            delaySeconds = 9999,
            randomEnabled = true,
            randomMinSeconds = 200,
            randomMaxSeconds = 60,
        )
        val n = raw.normalized()
        assertEquals(TrackDelaySettings.MAX_SECONDS, n.delaySeconds)
        assertEquals(60, n.randomMinSeconds)
        assertEquals(200, n.randomMaxSeconds)

        val rng = Random(42)
        repeat(50) {
            val picked = raw.pickDelaySeconds(rng)
            assertTrue("Expected 60..200, got $picked", picked in 60..200)
        }
    }

    @Test
    fun formattingHelpers() {
        assertEquals("15s", TrackDelaySettings.formatSeconds(15))
        assertEquals("3m", TrackDelaySettings.formatSeconds(180))
        assertEquals("1m 35s", TrackDelaySettings.formatSeconds(95))
        assertEquals("2:47", TrackDelaySettings.formatCountdown(167))
        assertEquals("1:01:05", TrackDelaySettings.formatCountdown(3665))
        assertEquals("Random 1m \u2013 3m", TrackDelaySettings(enabled = true, randomEnabled = true).summary())
    }
}
