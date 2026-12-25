package com.barkbark.musicplayer.playback

import android.Manifest
import android.bluetooth.BluetoothA2dp
import android.bluetooth.BluetoothClass
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothProfile
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.SystemClock
import androidx.core.content.ContextCompat
import com.barkbark.musicplayer.MusicPlayerApp
import com.barkbark.musicplayer.data.LibraryStore
import com.barkbark.musicplayer.data.SettingsStore

/**
 * Automatically starts music playback when a Bluetooth audio device connects (e.g. car stereo or headphones).
 * Debounces back-to-back ACL + A2DP events and respects the user's toggle and optional device name filter.
 */
class BluetoothAutoPlayReceiver : BroadcastReceiver() {

    override fun onReceive(context: Context, intent: Intent?) {
        if (intent == null) return
        val settings = SettingsStore(context).current
        if (!settings.bluetoothAutoPlay) return

        val action = intent.action ?: return
        val device = extractDevice(intent)

        val isConnectEvent = when (action) {
            BluetoothA2dp.ACTION_CONNECTION_STATE_CHANGED ->
                intent.getIntExtra(BluetoothProfile.EXTRA_STATE, -1) == BluetoothProfile.STATE_CONNECTED
            BluetoothDevice.ACTION_ACL_CONNECTED -> true
            else -> false
        }
        if (!isConnectEvent) return

        val hasBtPerm = Build.VERSION.SDK_INT < Build.VERSION_CODES.S ||
            ContextCompat.checkSelfPermission(context, Manifest.permission.BLUETOOTH_CONNECT) ==
            PackageManager.PERMISSION_GRANTED

        var deviceName: String? = null
        var isAudioDevice = true
        if (device != null && hasBtPerm) {
            try {
                deviceName = device.name
                val major = device.bluetoothClass?.majorDeviceClass
                if (action == BluetoothDevice.ACTION_ACL_CONNECTED && major != null) {
                    isAudioDevice = major == BluetoothClass.Device.Major.AUDIO_VIDEO
                }
            } catch (_: SecurityException) {
                // Permission revoked mid-flight; ignore
                return
            }
        }

        val now = SystemClock.elapsedRealtime()
        if (!shouldTriggerAutoPlay(
                enabled = settings.bluetoothAutoPlay,
                isAudioDevice = isAudioDevice,
                deviceName = deviceName,
                deviceFilter = settings.bluetoothDeviceFilter,
                nowMs = now,
                lastTriggerMs = lastTriggerElapsedMs,
            )
        ) {
            return
        }

        val hasTracks = (context.applicationContext as? MusicPlayerApp)?.libraryStore?.current?.tracks?.isNotEmpty()
            ?: LibraryStore(context.filesDir).current.tracks.isNotEmpty()
        if (!hasTracks) return

        lastTriggerElapsedMs = now

        val svcIntent = Intent(context, PlaybackService::class.java).apply {
            this.action = PlaybackService.ACTION_AUTOPLAY_BLUETOOTH
        }
        try {
            ContextCompat.startForegroundService(context, svcIntent)
        } catch (_: Exception) {
            // Android 12+ background FGS restrictions may block if the app hasn't been used recently; fail gracefully.
        }
    }

    @Suppress("DEPRECATION")
    private fun extractDevice(intent: Intent): BluetoothDevice? =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            intent.getParcelableExtra(BluetoothDevice.EXTRA_DEVICE, BluetoothDevice::class.java)
        } else {
            intent.getParcelableExtra(BluetoothDevice.EXTRA_DEVICE)
        }

    companion object {
        private const val DEBOUNCE_MS = 5_000L

        @Volatile
        internal var lastTriggerElapsedMs: Long = -DEBOUNCE_MS

        /** Pure-JVM decision helper so Bluetooth filter & debounce logic is 100% unit-testable. */
        internal fun shouldTriggerAutoPlay(
            enabled: Boolean,
            isAudioDevice: Boolean,
            deviceName: String?,
            deviceFilter: String,
            nowMs: Long,
            lastTriggerMs: Long,
        ): Boolean {
            if (!enabled || !isAudioDevice) return false
            if (nowMs - lastTriggerMs in 0 until DEBOUNCE_MS) return false
            val filter = deviceFilter.trim()
            if (filter.isEmpty()) return true
            val name = deviceName?.trim() ?: return false
            return filter.split(',')
                .map { it.trim() }
                .filter { it.isNotEmpty() }
                .any { token -> name.contains(token, ignoreCase = true) }
        }
    }
}
