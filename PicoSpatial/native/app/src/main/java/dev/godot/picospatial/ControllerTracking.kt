package dev.godot.picospatial

import android.os.SystemClock
import android.util.Log
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.withFrameNanos
import com.pico.spatial.tracking.controller.ControllerTrackingProvider
import kotlinx.coroutines.isActive

/** TrackingPack actions are only available in Full Space. A pending start
 * recovers when a controller connects. Ray triggers and B/Y remain with OS. */
@Composable
internal fun StageControllers(session: RuntimeSession?, active: Boolean, leave: () -> Unit) {
    val currentSession by rememberUpdatedState(session)
    val exit by rememberUpdatedState(leave)
    LaunchedEffect(active) {
        if (!active) return@LaunchedEffect
        val input = ControllerSamples()
        val listener = ControllerTrackingProvider.ControllerActionListener { frame ->
            val left = frame.left
            val right = frame.right
            input.offer(
                SystemClock.uptimeMillis(),
                ControllerAxes(
                    left.thumbstickValue.x, left.thumbstickValue.y,
                    right.thumbstickValue.x, right.thumbstickValue.y,
                    right.gripValue - left.gripValue,
                ),
                center = right.thumbstickPressed, leave = right.aButtonPressed,
            )
        }
        val provider = runCatching { ControllerTrackingProvider() }.getOrElse {
            Log.w("GodotSpatial", "Controller tracking unavailable, keeping pointer controls", it)
            return@LaunchedEffect
        }
        try {
            runCatching {
                provider.addControllerActionListener(listener)
                val result = provider.start()
                Log.i("GodotSpatial", "Controller tracking: $result (${provider.supportState})")
            }.onFailure {
                Log.w("GodotSpatial", "Cannot start controller tracking, keeping pointer controls", it)
                return@LaunchedEffect
            }
            var previous = withFrameNanos { it }
            while (isActive) {
                val frame = withFrameNanos { it }
                val seconds = (frame - previous) * 1e-9f
                previous = frame
                val now = SystemClock.uptimeMillis()
                when (input.takeAction(now)) {
                    // closeStage is asynchronous and can fail. Keep input
                    // alive until the Stage actually loses focus or disposes.
                    ControllerSamples.Action.LEAVE -> exit()
                    ControllerSamples.Action.CENTER -> currentSession?.tap("View/Center")
                    null -> input.movement(now, seconds)?.let { currentSession?.transformTable(it) }
                }
            }
        } finally {
            runCatching { provider.removeControllerActionListener(listener) }
                .onFailure { Log.w("GodotSpatial", "Cannot detach controller listener", it) }
            runCatching { provider.stop() }
                .onFailure { Log.w("GodotSpatial", "Cannot stop controller tracking", it) }
        }
    }
}
