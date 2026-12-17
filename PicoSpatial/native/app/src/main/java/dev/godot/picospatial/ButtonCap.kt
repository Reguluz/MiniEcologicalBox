package dev.godot.picospatial

import android.os.SystemClock
import android.view.Choreographer
import com.pico.spatial.core.ecs.Entity
import com.pico.spatial.core.ecs.TransformComponent
import com.pico.spatial.core.math.Quat
import com.pico.spatial.core.math.Vector3

/** Native-only visual child of a stationary hit box. Godot owns the parent
 * and all artwork below this child, so its pose updates cannot end a press. */
internal class ButtonCap(val entity: Entity, private val grip: Boolean) : Choreographer.FrameCallback {
    var active = false
        private set
    private var returnAt = 0L

    init {
        entity.components.set(TransformComponent(Vector3(0f, 0f, REST_Z), Quat(0f, 0f, 0f, 1f), Vector3(1f, 1f, 1f)))
    }

    fun press(down: Boolean) {
        val now = SystemClock.uptimeMillis()
        if (down) {
            if (active) Choreographer.getInstance().removeFrameCallback(this)
            active = true
            // Very short pinches may begin and end in a single display frame.
            returnAt = now + 45L
            pose(1f)
        } else if (active) {
            returnAt = maxOf(returnAt, now)
            Choreographer.getInstance().postFrameCallback(this)
        }
    }

    override fun doFrame(frameTimeNanos: Long) {
        if (!active) return
        val left = (1f - (SystemClock.uptimeMillis() - returnAt) / 105f).coerceIn(0f, 1f)
        if (left < 1f) pose(left * left)
        active = left > 0f
        if (active) Choreographer.getInstance().postFrameCallback(this)
    }

    fun reset() {
        if (!active) return
        active = false
        Choreographer.getInstance().removeFrameCallback(this)
        pose(0f)
    }

    private fun pose(pressure: Float) {
        if (!entity.valid) return
        val transform = entity.components[TransformComponent::class.java] ?: return
        // At full travel the cap returns to the authored pose. This keeps
        // the label and bevel clear of panels just 2 mm behind the button.
        val z = REST_Z - (if (grip) 0.003f else 0.005f) * pressure
        val scale = 1f - (if (grip) 0.04f else 0.08f) * pressure
        transform.setPosition(Vector3(0f, 0f, z)).setScaleVector(Vector3(scale, scale, 1f))
    }

    private companion object { const val REST_Z = 0.005f }
}
