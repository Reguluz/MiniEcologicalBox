package dev.godot.picospatial

import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.sign
import kotlin.math.sqrt

/** Both backends provide positive right, forward, clockwise, zoom-in and up.
 * Keep small movements independent: pushing to zoom must not add a tiny yaw. */
internal data class ControllerAxes(
    val right: Float = 0f,
    val forward: Float = 0f,
    val turn: Float = 0f,
    val zoom: Float = 0f,
    val lift: Float = 0f,
) {
    private fun shape(axis: Float): Float {
        if (!axis.isFinite() || abs(axis) <= 0.15f) return 0f
        val t = (abs(axis).coerceAtMost(1f) - 0.15f) / 0.85f
        return sign(axis) * t * (0.25f + 0.75f * t)
    }

    fun delta(seconds: Float): TableGesture.Delta? {
        if (!seconds.isFinite() || seconds <= 0f) return null
        val x = shape(right)
        val y = shape(lift)
        val z = -shape(forward)
        val rate = shape(zoom)
        val yaw = shape(turn)
        if (x == 0f && y == 0f && z == 0f && rate == 0f && yaw == 0f) return null
        // Avoid a camera jump on resuming after a missed or blocked frame.
        val dt = seconds.coerceAtMost(0.04f)
        val distance = 0.32f * dt / sqrt(x * x + y * y + z * z).coerceAtLeast(1f)
        return TableGesture.Delta(x * distance, y * distance, z * distance, exp(rate * 0.70f * dt), yaw * dt)
    }
}

/** The PICO tracking callback is not on the UI thread. Keep only the most
 * recent axes, but don't miss a short press between two display frames. */
internal class ControllerSamples {
    enum class Action { CENTER, LEAVE }
    private var lastTime: Long? = null
    private var heldCenter = false
    private var heldLeave = false
    private var pending: Action? = null
    private var axes = ControllerAxes()

    // A callback may arrive between the render thread taking its timestamp
    // and acquiring this lock. Such a sample is newer, not expired.
    private fun fresh(now: Long): Boolean = lastTime?.let { now - it <= 150L } == true

    @Synchronized
    fun offer(now: Long, axes: ControllerAxes, center: Boolean, leave: Boolean) {
        if (now < (lastTime ?: 0L)) return
        if (!fresh(now)) {
            // Held buttons at entry or reconnection are not deliberate actions.
            pending = null
        } else if (leave && !heldLeave) {
            pending = Action.LEAVE
        } else if (center && !heldCenter && pending == null) {
            pending = Action.CENTER
        }
        heldLeave = leave
        heldCenter = center
        lastTime = now
        this.axes = axes
    }

    @Synchronized
    fun takeAction(now: Long): Action? {
        val result = pending
        pending = null
        return result.takeIf { fresh(now) }
    }

    @Synchronized
    fun movement(now: Long, seconds: Float): TableGesture.Delta? =
        if (!fresh(now) || heldCenter || heldLeave || pending != null) null else axes.delta(seconds)
}

// A stick moves the viewer. Hands pull the world. Keep motion in physical
// metres per second at all zoom levels, with a slower vertical axis.
internal fun TableGesture.Delta.forViewer() = copy(x = -4f * x, y = -3f * y, z = -4f * z)
