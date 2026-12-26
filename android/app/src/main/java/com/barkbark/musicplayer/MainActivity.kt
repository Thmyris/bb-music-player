package com.barkbark.musicplayer

import android.Manifest
import android.content.ActivityNotFoundException
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.widget.Toast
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

    private var pendingFolderCallback: ((Uri?) -> Unit)? = null

    private val folderPickerLauncher = registerForActivityResult(
        ActivityResultContracts.OpenDocumentTree(),
    ) { uri ->
        if (uri != null) {
            val flags = Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION
            runCatching { contentResolver.takePersistableUriPermission(uri, flags) }
        }
        val callback = pendingFolderCallback
        pendingFolderCallback = null
        callback?.invoke(uri)
    }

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
                    onPickMusicFolder = ::pickMusicFolder,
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

    private fun pickMusicFolder(onPicked: (Uri?) -> Unit) {
        pendingFolderCallback = onPicked
        val initialUri = app.settingsStore.current.musicFolderUri
            .takeIf { it.startsWith("content://") }
            ?.let { runCatching { Uri.parse(it) }.getOrNull() }
        try {
            folderPickerLauncher.launch(initialUri)
        } catch (_: ActivityNotFoundException) {
            pendingFolderCallback = null
            Toast.makeText(this, "No folder picker found on this device.", Toast.LENGTH_SHORT).show()
            onPicked(null)
        }
    }
}
