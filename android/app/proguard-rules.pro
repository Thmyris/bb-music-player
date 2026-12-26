# Room databases (WorkManager's WorkDatabase_Impl is instantiated via Class.getDeclaredConstructor)
-keep class * extends androidx.room.RoomDatabase {
    public <init>();
    <init>();
}
-keep class androidx.work.impl.WorkDatabase_Impl { *; }

# AndroidX App Startup initializers instantiated via reflection
-keep class * implements androidx.startup.Initializer {
    public <init>();
    <init>();
}

# WorkManager workers & input mergers instantiated via reflection
-keep class * extends androidx.work.ListenableWorker {
    public <init>(android.content.Context, androidx.work.WorkerParameters);
}
-keep class * extends androidx.work.InputMerger {
    public <init>();
    <init>();
}

# Keep Media3 session / ExoPlayer components & app manifest components
-keep class androidx.media3.** { *; }
-keep class com.barkbark.musicplayer.sync.SyncWorker { *; }
-keep class com.barkbark.musicplayer.playback.PlaybackService { *; }
-keep class com.barkbark.musicplayer.playback.BluetoothAutoPlayReceiver { *; }
