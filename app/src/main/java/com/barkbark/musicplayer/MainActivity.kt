package com.barkbark.musicplayer

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.content.ContextCompat
import com.barkbark.musicplayer.playback.PlayerControllerHolder
import com.barkbark.musicplayer.ui.BarkBarkMusicRoot
import com.barkbark.musicplayer.ui.theme.BarkBarkTheme

class MainActivity : ComponentActivity() {

    private lateinit var app: MusicPlayerApp
    private lateinit var controller: PlayerControllerHolder

    private val permissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions(),
    ) { /* Permissions are checked dynamically wherever needed */ }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        app = application as MusicPlayerApp
        controller = PlayerControllerHolder(this)
        controller.connect()

        requestStartupPermissions()

        setContent {
            BarkBarkTheme {
                BarkBarkMusicRoot(
                    app = app,
                    controller = controller,
                    onRequestBluetoothPermission = ::requestBluetoothPermission,
                )
            }
        }
    }

    override fun onStart() {
        super.onStart()
        controller.ensureConnected()
        app.updateManager.onAppVisible()
    }

    override fun onDestroy() {
        controller.release()
        super.onDestroy()
    }

    private fun requestStartupPermissions() {
        val needed = ArrayList<String>()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.POST_NOTIFICATIONS) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            needed.add(Manifest.permission.POST_NOTIFICATIONS)
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S &&
            ContextCompat.checkSelfPermission(this, Manifest.permission.BLUETOOTH_CONNECT) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            needed.add(Manifest.permission.BLUETOOTH_CONNECT)
        }
        if (needed.isNotEmpty()) {
            permissionLauncher.launch(needed.toTypedArray())
        }
    }

    private fun requestBluetoothPermission() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            permissionLauncher.launch(arrayOf(Manifest.permission.BLUETOOTH_CONNECT))
        }
    }
}
