package com.barkbark.musicplayer.replaygain

import com.barkbark.musicplayer.model.ReplayGainInfo
import com.barkbark.musicplayer.model.ReplayGainMode
import com.barkbark.musicplayer.model.ReplayGainSettings
import kotlin.math.log10
import kotlin.math.min
import kotlin.math.pow

/**
 * Pure-JVM ReplayGain multiplier computation matching foobar2000's behavior:
 * - Mode selection: Off, Track, Album, or Auto (Album when playing sequentially, Track on shuffle)
 * - Separate preamps for tracks with vs. without ReplayGain tags
 * - Optional peak-based clipping prevention: multiplier <= 1 / peak
 */
object ReplayGainCalculator {

    data class AppliedGain(
        val linearMultiplier: Float,
        val effectiveGainDb: Float,
        val sourceLabel: String,
        val clippedPrevented: Boolean,
    )

    fun compute(
        info: ReplayGainInfo?,
        settings: ReplayGainSettings,
        shuffleEnabled: Boolean,
    ): AppliedGain {
        if (settings.mode == ReplayGainMode.OFF) {
            return AppliedGain(1.0f, 0.0f, "Off", false)
        }

        val preferAlbum = when (settings.mode) {
            ReplayGainMode.ALBUM -> true
            ReplayGainMode.TRACK -> false
            ReplayGainMode.AUTO -> !shuffleEnabled
            ReplayGainMode.OFF -> false
        }

        val chosenGainDb: Float?
        val chosenPeak: Float?
        val label: String

        if (preferAlbum && info?.albumGainDb != null) {
            chosenGainDb = info.albumGainDb
            chosenPeak = info.albumPeak ?: info.trackPeak
            label = "Album"
        } else if (info?.trackGainDb != null) {
            chosenGainDb = info.trackGainDb
            chosenPeak = info.trackPeak ?: info.albumPeak
            label = "Track"
        } else if (info?.albumGainDb != null) {
            chosenGainDb = info.albumGainDb
            chosenPeak = info.albumPeak
            label = "Album"
        } else {
            chosenGainDb = null
            chosenPeak = info?.trackPeak ?: info?.albumPeak
            label = "No RG"
        }

        val rawDb = if (chosenGainDb != null) {
            chosenGainDb + settings.preampWithRgDb
        } else {
            settings.preampWithoutRgDb
        }

        // Guard against extreme values (+24 dB cap, -48 dB floor)
        val boundedDb = rawDb.coerceIn(-48f, 24f)
        var linear = dbToLinear(boundedDb)
        var clippedPrevented = false

        if (settings.preventClipping && chosenPeak != null && chosenPeak > 0f) {
            val maxSafe = 1.0f / chosenPeak
            if (linear > maxSafe) {
                linear = maxSafe
                clippedPrevented = true
            }
        }

        val effectiveDb = linearToDb(linear)
        return AppliedGain(
            linearMultiplier = linear,
            effectiveGainDb = effectiveDb,
            sourceLabel = label,
            clippedPrevented = clippedPrevented,
        )
    }

    fun dbToLinear(db: Float): Float = 10.0.pow(db.toDouble() / 20.0).toFloat()

    fun linearToDb(linear: Float): Float =
        if (linear <= 0f) -120f else (20.0 * log10(linear.toDouble())).toFloat()

    /**
     * Perceptual volume curve for the in-app volume slider (0..1 -> 0..1).
     * Uses a smooth quadratic-linear blend so quiet slider positions have usable resolution.
     */
    fun perceptualVolume(slider: Float): Float {
        val v = slider.coerceIn(0f, 1f)
        return v * v
    }
}
