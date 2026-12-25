package com.barkbark.musicplayer.playback

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class BluetoothAutoPlayTest {

    @Test
    fun triggersForAnyAudioDeviceWhenFilterBlank() {
        assertTrue(
            BluetoothAutoPlayReceiver.shouldTriggerAutoPlay(
                enabled = true,
                isAudioDevice = true,
                deviceName = "Honda HandsFreeLink",
                deviceFilter = "",
                nowMs = 10_000L,
                lastTriggerMs = 0L,
            ),
        )
    }

    @Test
    fun respectsDisabledAndNonAudioDevice() {
        assertFalse(
            BluetoothAutoPlayReceiver.shouldTriggerAutoPlay(
                enabled = false,
                isAudioDevice = true,
                deviceName = "AirPods",
                deviceFilter = "",
                nowMs = 10_000L,
                lastTriggerMs = 0L,
            ),
        )
        assertFalse(
            BluetoothAutoPlayReceiver.shouldTriggerAutoPlay(
                enabled = true,
                isAudioDevice = false,
                deviceName = "SmartWatch",
                deviceFilter = "",
                nowMs = 10_000L,
                lastTriggerMs = 0L,
            ),
        )
    }

    @Test
    fun matchesCommaSeparatedDeviceFilterCaseInsensitively() {
        assertTrue(
            BluetoothAutoPlayReceiver.shouldTriggerAutoPlay(
                enabled = true,
                isAudioDevice = true,
                deviceName = "Sony WH-1000XM5",
                deviceFilter = "Car Audio, wh-1000",
                nowMs = 10_000L,
                lastTriggerMs = 0L,
            ),
        )
        assertFalse(
            BluetoothAutoPlayReceiver.shouldTriggerAutoPlay(
                enabled = true,
                isAudioDevice = true,
                deviceName = "Kitchen Speaker",
                deviceFilter = "Car Audio, wh-1000",
                nowMs = 10_000L,
                lastTriggerMs = 0L,
            ),
        )
    }

    @Test
    fun debouncesRapidAclPlusA2dpEvents() {
        assertFalse(
            BluetoothAutoPlayReceiver.shouldTriggerAutoPlay(
                enabled = true,
                isAudioDevice = true,
                deviceName = "Car Audio",
                deviceFilter = "",
                nowMs = 12_000L,
                lastTriggerMs = 10_000L,
            ),
        )
        assertTrue(
            BluetoothAutoPlayReceiver.shouldTriggerAutoPlay(
                enabled = true,
                isAudioDevice = true,
                deviceName = "Car Audio",
                deviceFilter = "",
                nowMs = 15_500L,
                lastTriggerMs = 10_000L,
            ),
        )
    }
}
