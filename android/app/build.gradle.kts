import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
}

val localProps = Properties().apply {
    val f = rootProject.file("local.properties")
    if (f.isFile) f.inputStream().use { load(it) }
}
val sharedBarkBarkKeystore: File? = sequenceOf(
    localProps.getProperty("barkbark.keystore")?.trim()?.takeIf { it.isNotEmpty() }?.let(::File),
    System.getenv("BARKBARK_KEYSTORE")?.trim()?.takeIf { it.isNotEmpty() }?.let(::File),
    rootProject.projectDir.parentFile?.resolve("debug.keystore"),
).firstOrNull { it != null && it.isFile }

android {
    namespace = "com.barkbark.musicplayer"
    compileSdk {
        version = release(37) { minorApiLevel = 2 }
    }

    defaultConfig {
        applicationId = "com.barkbark.musicplayer"
        minSdk = 26
        targetSdk = 36
        // The one place the version is written: major.minor, released as GitHub tag v<version>.
        versionName = "0.24"
        // Android installs an update only over a lower versionCode: 0.10 -> 10, 1.02 -> 1002.
        versionCode = versionName!!.split(".").let { it[0].toInt() * 1000 + it[1].toInt() }
    }

    signingConfigs {
        getByName("debug") {
            if (sharedBarkBarkKeystore != null) {
                storeFile = sharedBarkBarkKeystore
                storePassword = "android"
                keyAlias = "androiddebugkey"
                keyPassword = "android"
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro",
            )
            // Signed with the shared BarkBark keystore so updates & Play Protect lineage stay consistent.
            signingConfig = signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
    }

    testOptions {
        unitTests.isReturnDefaultValues = true
    }
}

dependencies {
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)

    implementation(platform(libs.compose.bom))
    implementation(libs.compose.ui)
    implementation(libs.compose.ui.tooling.preview)
    implementation(libs.compose.material3)
    implementation(libs.compose.material.icons.core)
    debugImplementation(libs.compose.ui.tooling)

    implementation(libs.media3.exoplayer)
    implementation(libs.media3.session)
    implementation(libs.media3.common)
    implementation(libs.work.runtime.ktx)
    implementation(libs.coroutines.android)
    implementation(libs.coroutines.guava)

    testImplementation(libs.junit)
    testImplementation(libs.coroutines.test)
    testImplementation(libs.json)
}
