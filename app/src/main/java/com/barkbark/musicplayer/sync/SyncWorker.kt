package com.barkbark.musicplayer.sync

import android.content.Context
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.barkbark.musicplayer.MusicPlayerApp
import com.barkbark.musicplayer.model.PlayerSettings
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.util.concurrent.TimeUnit

/**
 * Passive background sync worker scheduled by WorkManager.
 * Connects to the configured PC Tailscale server, fetches delta tracks & playlists, and updates [LibraryStore].
 */
class SyncWorker(
    appContext: Context,
    params: WorkerParameters,
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result = withContext(Dispatchers.IO) {
        val app = applicationContext as? MusicPlayerApp ?: return@withContext Result.failure()
        val cfg = app.settingsStore.current
        if (cfg.serverUrl.isBlank()) return@withContext Result.success()

        if (!app.storageMutex.tryLock()) {
            // Manual sync or music folder move is already active in foreground
            return@withContext Result.success()
        }
        try {
            SyncClient().syncNow(
                serverUrl = cfg.serverUrl,
                token = cfg.syncToken,
                libraryStore = app.libraryStore,
                storage = app.currentMusicStorage(),
                context = app,
                cancelled = { isStopped },
            )
            Result.success()
        } catch (_: Exception) {
            if (runAttemptCount < 2) Result.retry() else Result.failure()
        } finally {
            app.storageMutex.unlock()
        }
    }

    companion object {
        private const val WORK_NAME = "barkbark_music_passive_sync"

        fun schedule(context: Context, settings: PlayerSettings) {
            val wm = WorkManager.getInstance(context.applicationContext)
            if (!settings.autoSyncEnabled || settings.serverUrl.isBlank()) {
                wm.cancelUniqueWork(WORK_NAME)
                return
            }
            val constraints = Constraints.Builder()
                .setRequiredNetworkType(
                    if (settings.wifiOnlySync) NetworkType.UNMETERED else NetworkType.CONNECTED,
                )
                .build()
            val interval = settings.syncIntervalHours.coerceIn(1, 24).toLong()
            val req = PeriodicWorkRequestBuilder<SyncWorker>(interval, TimeUnit.HOURS)
                .setConstraints(constraints)
                .build()
            wm.enqueueUniquePeriodicWork(
                WORK_NAME,
                ExistingPeriodicWorkPolicy.UPDATE,
                req,
            )
        }
    }
}
