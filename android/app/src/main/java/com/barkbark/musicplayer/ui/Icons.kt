package com.barkbark.musicplayer.ui

import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.graphics.vector.path
import androidx.compose.ui.unit.dp

/** Lightweight Material-style vector icons so the APK stays small without material-icons-extended. */
object AppIcons {

    val Play: ImageVector by lazy {
        icon("Play") {
            path(fill = SolidColor(Color.White)) {
                moveTo(8f, 5f)
                verticalLineTo(19f)
                lineTo(19f, 12f)
                close()
            }
        }
    }

    val Pause: ImageVector by lazy {
        icon("Pause") {
            path(fill = SolidColor(Color.White)) {
                moveTo(6f, 19f); horizontalLineTo(10f); verticalLineTo(5f); horizontalLineTo(6f); close()
                moveTo(14f, 5f); verticalLineTo(19f); horizontalLineTo(18f); verticalLineTo(5f); close()
            }
        }
    }

    val SkipNext: ImageVector by lazy {
        icon("SkipNext") {
            path(fill = SolidColor(Color.White)) {
                moveTo(6f, 18f); lineTo(14.5f, 12f); lineTo(6f, 6f); close()
                moveTo(16f, 6f); horizontalLineTo(18f); verticalLineTo(18f); horizontalLineTo(16f); close()
            }
        }
    }

    val SkipPrevious: ImageVector by lazy {
        icon("SkipPrevious") {
            path(fill = SolidColor(Color.White)) {
                moveTo(6f, 6f); horizontalLineTo(8f); verticalLineTo(18f); horizontalLineTo(6f); close()
                moveTo(9.5f, 12f); lineTo(18f, 18f); verticalLineTo(6f); close()
            }
        }
    }

    val Shuffle: ImageVector by lazy {
        icon("Shuffle") {
            path(fill = SolidColor(Color.White)) {
                moveTo(10.59f, 9.17f); lineTo(5.41f, 4f); lineTo(4f, 5.41f); lineTo(9.17f, 10.58f); close()
                moveTo(14.5f, 4f); lineTo(16.54f, 6.04f); lineTo(4f, 18.59f); lineTo(5.41f, 20f)
                lineTo(17.96f, 7.46f); lineTo(20f, 9.5f); verticalLineTo(4f); close()
                moveTo(14.83f, 13.41f); lineTo(13.42f, 14.82f); lineTo(16.55f, 17.95f)
                lineTo(14.5f, 20f); horizontalLineTo(20f); verticalLineTo(14.5f); lineTo(17.96f, 16.54f); close()
            }
        }
    }

    val Repeat: ImageVector by lazy {
        icon("Repeat") {
            path(fill = SolidColor(Color.White)) {
                moveTo(7f, 7f); horizontalLineTo(17f); verticalLineTo(10f); lineTo(21f, 6f)
                lineTo(17f, 2f); verticalLineTo(5f); horizontalLineTo(5f); verticalLineTo(11f)
                horizontalLineTo(7f); close()
                moveTo(17f, 17f); horizontalLineTo(7f); verticalLineTo(14f); lineTo(3f, 18f)
                lineTo(7f, 22f); verticalLineTo(19f); horizontalLineTo(19f); verticalLineTo(13f)
                horizontalLineTo(17f); close()
            }
        }
    }

    val RepeatOne: ImageVector by lazy {
        icon("RepeatOne") {
            path(fill = SolidColor(Color.White)) {
                moveTo(7f, 7f); horizontalLineTo(17f); verticalLineTo(10f); lineTo(21f, 6f)
                lineTo(17f, 2f); verticalLineTo(5f); horizontalLineTo(5f); verticalLineTo(11f)
                horizontalLineTo(7f); close()
                moveTo(17f, 17f); horizontalLineTo(7f); verticalLineTo(14f); lineTo(3f, 18f)
                lineTo(7f, 22f); verticalLineTo(19f); horizontalLineTo(19f); verticalLineTo(13f)
                horizontalLineTo(17f); close()
                moveTo(13f, 15f); verticalLineTo(9f); horizontalLineTo(12f); lineTo(10f, 10f)
                verticalLineTo(11.5f); horizontalLineTo(11.5f); verticalLineTo(15f); close()
            }
        }
    }

    val VolumeUp: ImageVector by lazy {
        icon("VolumeUp") {
            path(fill = SolidColor(Color.White)) {
                moveTo(3f, 9f); verticalLineTo(15f); horizontalLineTo(7f); lineTo(12f, 20f)
                verticalLineTo(4f); lineTo(7f, 9f); close()
                moveTo(16.5f, 12f); curveTo(16.5f, 10.23f, 15.48f, 8.71f, 14f, 7.97f)
                verticalLineTo(16.02f); curveTo(15.48f, 15.29f, 16.5f, 13.77f, 16.5f, 12f); close()
                moveTo(14f, 3.23f); verticalLineTo(5.29f); curveTo(16.89f, 6.15f, 19f, 8.83f, 19f, 12f)
                curveTo(19f, 15.17f, 16.89f, 17.85f, 14f, 18.71f); verticalLineTo(20.77f)
                curveTo(18.01f, 19.86f, 21f, 16.28f, 21f, 12f); curveTo(21f, 7.72f, 18.01f, 4.14f, 14f, 3.23f); close()
            }
        }
    }

    val MusicNote: ImageVector by lazy {
        icon("MusicNote") {
            path(fill = SolidColor(Color.White)) {
                moveTo(12f, 3f); verticalLineTo(13.55f); curveTo(11.41f, 13.21f, 10.73f, 13f, 10f, 13f)
                curveTo(7.79f, 13f, 6f, 14.79f, 6f, 17f); curveTo(6f, 19.21f, 7.79f, 21f, 10f, 21f)
                curveTo(12.21f, 21f, 14f, 19.21f, 14f, 17f); verticalLineTo(7f); horizontalLineTo(18f)
                verticalLineTo(3f); close()
            }
        }
    }

    val LibraryMusic: ImageVector by lazy {
        icon("LibraryMusic") {
            path(fill = SolidColor(Color.White), pathFillType = PathFillType.EvenOdd) {
                moveTo(4f, 6f); horizontalLineTo(2f); verticalLineTo(20f)
                curveTo(2f, 21.1f, 2.9f, 22f, 4f, 22f); horizontalLineTo(18f); verticalLineTo(20f)
                horizontalLineTo(4f); close()
                moveTo(20f, 2f); horizontalLineTo(8f); curveTo(6.9f, 2f, 6f, 2.9f, 6f, 4f)
                verticalLineTo(16f); curveTo(6f, 17.1f, 6.9f, 18f, 8f, 18f); horizontalLineTo(20f)
                curveTo(21.1f, 18f, 22f, 17.1f, 22f, 16f); verticalLineTo(4f); curveTo(22f, 2.9f, 21.1f, 2f, 20f, 2f); close()
                moveTo(18f, 7f); horizontalLineTo(15f); verticalLineTo(12.5f)
                curveTo(15f, 13.88f, 13.88f, 15f, 12.5f, 15f); curveTo(11.12f, 15f, 10f, 13.88f, 10f, 12.5f)
                curveTo(10f, 11.12f, 11.12f, 10f, 12.5f, 10f); curveTo(13.07f, 10f, 13.58f, 10.19f, 14f, 10.51f)
                verticalLineTo(5f); horizontalLineTo(18f); close()
            }
        }
    }

    val Sync: ImageVector by lazy {
        icon("Sync") {
            path(fill = SolidColor(Color.White)) {
                moveTo(12f, 4f); verticalLineTo(1f); lineTo(8f, 5f); lineTo(12f, 9f); verticalLineTo(6f)
                curveTo(15.31f, 6f, 18f, 8.69f, 18f, 12f); curveTo(18f, 13.01f, 17.75f, 13.97f, 17.3f, 14.8f)
                lineTo(18.76f, 16.26f); curveTo(19.54f, 15.03f, 20f, 13.57f, 20f, 12f)
                curveTo(20f, 7.58f, 16.42f, 4f, 12f, 4f); close()
                moveTo(12f, 18f); curveTo(8.69f, 18f, 6f, 15.31f, 6f, 12f)
                curveTo(6f, 10.99f, 6.25f, 10.03f, 6.7f, 9.2f); lineTo(5.24f, 7.74f)
                curveTo(4.46f, 8.97f, 4f, 10.43f, 4f, 12f); curveTo(4f, 16.42f, 7.58f, 20f, 12f, 20f)
                verticalLineTo(23f); lineTo(16f, 19f); lineTo(12f, 15f); close()
            }
        }
    }

    val StarFilled: ImageVector by lazy {
        icon("StarFilled") {
            path(fill = SolidColor(Color.White)) {
                moveTo(12f, 17.27f)
                lineTo(18.18f, 21f)
                lineTo(16.54f, 13.97f)
                lineTo(22f, 9.24f)
                lineTo(14.81f, 8.63f)
                lineTo(12f, 2f)
                lineTo(9.19f, 8.63f)
                lineTo(2f, 9.24f)
                lineTo(7.46f, 13.97f)
                lineTo(5.82f, 21f)
                close()
            }
        }
    }

    val StarOutline: ImageVector by lazy {
        icon("StarOutline") {
            path(fill = SolidColor(Color.White), pathFillType = PathFillType.EvenOdd) {
                moveTo(22f, 9.24f)
                lineTo(14.81f, 8.62f)
                lineTo(12f, 2f)
                lineTo(9.19f, 8.63f)
                lineTo(2f, 9.24f)
                lineTo(7.46f, 13.97f)
                lineTo(5.82f, 21f)
                lineTo(12f, 17.27f)
                lineTo(18.18f, 21f)
                lineTo(16.55f, 13.97f)
                lineTo(22f, 9.24f)
                close()
                moveTo(12f, 15.4f)
                lineTo(8.24f, 17.67f)
                lineTo(9.24f, 13.39f)
                lineTo(5.92f, 10.51f)
                lineTo(10.3f, 10.13f)
                lineTo(12f, 6.1f)
                lineTo(13.71f, 10.14f)
                lineTo(18.09f, 10.52f)
                lineTo(14.77f, 13.4f)
                lineTo(15.77f, 17.68f)
                lineTo(12f, 15.4f)
                close()
            }
        }
    }

    val Edit: ImageVector by lazy {
        icon("Edit") {
            path(fill = SolidColor(Color.White)) {
                moveTo(3f, 17.25f)
                verticalLineTo(21f)
                horizontalLineTo(6.75f)
                lineTo(17.81f, 9.94f)
                lineTo(14.06f, 6.19f)
                lineTo(3f, 17.25f)
                close()
                moveTo(20.71f, 7.04f)
                curveTo(21.1f, 6.65f, 21.1f, 6.02f, 20.71f, 5.63f)
                lineTo(18.37f, 3.29f)
                curveTo(17.98f, 2.9f, 17.35f, 2.9f, 16.96f, 3.29f)
                lineTo(15.13f, 5.12f)
                lineTo(18.88f, 8.87f)
                lineTo(20.71f, 7.04f)
                close()
            }
        }
    }

    val Add: ImageVector by lazy {
        icon("Add") {
            path(fill = SolidColor(Color.White)) {
                moveTo(19f, 13f)
                horizontalLineTo(13f)
                verticalLineTo(19f)
                horizontalLineTo(11f)
                verticalLineTo(13f)
                horizontalLineTo(5f)
                verticalLineTo(11f)
                horizontalLineTo(11f)
                verticalLineTo(5f)
                horizontalLineTo(13f)
                verticalLineTo(11f)
                horizontalLineTo(19f)
                verticalLineTo(13f)
                close()
            }
        }
    }

    val Delete: ImageVector by lazy {
        icon("Delete") {
            path(fill = SolidColor(Color.White)) {
                moveTo(6f, 19f)
                curveTo(6f, 20.1f, 6.9f, 21f, 8f, 21f)
                horizontalLineTo(16f)
                curveTo(17.1f, 21f, 18f, 20.1f, 18f, 19f)
                verticalLineTo(7f)
                horizontalLineTo(6f)
                verticalLineTo(19f)
                close()
                moveTo(19f, 4f)
                horizontalLineTo(15.5f)
                lineTo(14.5f, 3f)
                horizontalLineTo(9.5f)
                lineTo(8.5f, 4f)
                horizontalLineTo(5f)
                verticalLineTo(6f)
                horizontalLineTo(19f)
                verticalLineTo(4f)
                close()
            }
        }
    }

    val Settings: ImageVector by lazy {
        icon("Settings") {
            path(fill = SolidColor(Color.White)) {
                moveTo(19.14f, 12.94f); curveTo(19.18f, 12.64f, 19.2f, 12.33f, 19.2f, 12f)
                curveTo(19.2f, 11.68f, 19.18f, 11.36f, 19.13f, 11.06f); lineTo(21.16f, 9.48f)
                curveTo(21.34f, 9.34f, 21.39f, 9.07f, 21.28f, 8.87f); lineTo(19.36f, 5.55f)
                curveTo(19.24f, 5.33f, 18.99f, 5.26f, 18.77f, 5.33f); lineTo(16.38f, 6.29f)
                curveTo(15.88f, 5.91f, 15.35f, 5.59f, 14.76f, 5.35f); lineTo(14.4f, 2.81f)
                curveTo(14.36f, 2.57f, 14.16f, 2.4f, 13.92f, 2.4f); horizontalLineTo(10.08f)
                curveTo(9.84f, 2.4f, 9.65f, 2.57f, 9.61f, 2.81f); lineTo(9.25f, 5.35f)
                curveTo(8.66f, 5.59f, 8.12f, 5.92f, 7.63f, 6.29f); lineTo(5.24f, 5.33f)
                curveTo(5.02f, 5.25f, 4.77f, 5.33f, 4.65f, 5.55f); lineTo(2.74f, 8.87f)
                curveTo(2.62f, 9.08f, 2.66f, 9.34f, 2.86f, 9.48f); lineTo(4.89f, 11.06f)
                curveTo(4.84f, 11.36f, 4.8f, 11.69f, 4.8f, 12f); curveTo(4.8f, 12.31f, 4.82f, 12.64f, 4.87f, 12.94f)
                lineTo(2.84f, 14.52f); curveTo(2.66f, 14.66f, 2.61f, 14.93f, 2.72f, 15.13f); lineTo(4.64f, 18.45f)
                curveTo(4.76f, 18.67f, 5.01f, 18.74f, 5.23f, 18.67f); lineTo(7.62f, 17.71f)
                curveTo(8.12f, 18.09f, 8.65f, 18.41f, 9.24f, 18.65f); lineTo(9.6f, 21.19f)
                curveTo(9.65f, 21.43f, 9.84f, 21.6f, 10.08f, 21.6f); horizontalLineTo(13.92f)
                curveTo(14.16f, 21.6f, 14.36f, 21.43f, 14.39f, 21.19f); lineTo(14.75f, 18.65f)
                curveTo(15.34f, 18.41f, 15.88f, 18.09f, 16.37f, 17.71f); lineTo(18.76f, 18.67f)
                curveTo(18.98f, 18.75f, 19.23f, 18.67f, 19.35f, 18.45f); lineTo(21.27f, 15.13f)
                curveTo(21.39f, 14.91f, 21.34f, 14.66f, 21.15f, 14.52f); close()
                moveTo(12f, 15.6f); curveTo(10.02f, 15.6f, 8.4f, 13.98f, 8.4f, 12f)
                curveTo(8.4f, 10.02f, 10.02f, 8.4f, 12f, 8.4f); curveTo(13.98f, 8.4f, 15.6f, 10.02f, 15.6f, 12f)
                curveTo(15.6f, 13.98f, 13.98f, 15.6f, 12f, 15.6f); close()
            }
        }
    }

    private inline fun icon(name: String, block: ImageVector.Builder.() -> Unit): ImageVector =
        ImageVector.Builder(
            name = name,
            defaultWidth = 24.dp,
            defaultHeight = 24.dp,
            viewportWidth = 24f,
            viewportHeight = 24f,
        ).apply(block).build()
}
