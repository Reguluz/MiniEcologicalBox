package dev.godot.picospatial

import kotlin.math.atan2
import kotlin.math.sqrt

/** Pinch contacts in the SpatialView frame, in metres, with Y up. */
internal class TableGesture {
    data class Contact(val id: Long, val x: Float, val y: Float, val z: Float) {
        val valid get() = x.isFinite() && y.isFinite() && z.isFinite()
        fun distanceTo(other: Contact): Float {
            val dx = x - other.x
            val dy = y - other.y
            val dz = z - other.z
            return sqrt(dx * dx + dy * dy + dz * dz)
        }
    }

    data class Delta(val x: Float, val y: Float, val z: Float, val scale: Float, val yaw: Float)

    companion object {
        const val TARGET = "Tilt/Turntable"
        private const val TAP_SLOP = 0.004f
        private const val MIN_SPAN = 0.035f
        private const val MAX_STEP = 0.20f
    }

    private var first: Contact? = null
    private var second: Contact? = null
    private var dragging = false
    var consuming = false
        private set

    // Rebase on contact changes, tracking loss and reordered pointer lists.
    // A small single-hand movement is still a tap until it crosses the slop.
    fun update(points: List<Contact>, newContact: Boolean = false): Delta? {
        val pair = points.size == 2
        if (points.isEmpty() || points.size > 2 || points.any { !it.valid }) {
            first = null
            second = null
            dragging = false
            consuming = points.isNotEmpty()
            return null
        }
        val a = if (pair && points[0].id > points[1].id) points[1] else points[0]
        val b = if (!pair) null else if (a === points[0]) points[1] else points[0]
        val oldA = first
        val oldB = second
        if (newContact || oldA?.id != a.id || oldB?.id != b?.id) {
            first = a
            second = b
            dragging = false
            consuming = pair || (oldB != null && !newContact)
            return null
        }
        if (b == null || oldB == null) {
            val travel = a.distanceTo(oldA)
            if (!dragging && travel <= TAP_SLOP) return null
            first = a
            consuming = true
            dragging = true
            if (travel == 0f || travel > MAX_STEP) return null
            return Delta(a.x - oldA.x, a.y - oldA.y, a.z - oldA.z, 1f, 0f)
        }

        first = a
        second = b
        val span = a.distanceTo(b)
        val previous = oldA.distanceTo(oldB)
        if (span < MIN_SPAN || previous < MIN_SPAN ||
            a.distanceTo(oldA) > MAX_STEP || b.distanceTo(oldB) > MAX_STEP) return null
        val scale = span / previous
        val x0 = oldB.x - oldA.x
        val z0 = oldB.z - oldA.z
        val x1 = b.x - a.x
        val z1 = b.z - a.z
        // A nearly vertical grip has no stable heading. Keep scale and pan.
        val yaw = if (x0 * x0 + z0 * z0 < MIN_SPAN * MIN_SPAN ||
            x1 * x1 + z1 * z1 < MIN_SPAN * MIN_SPAN) 0f
        else atan2(z0 * x1 - x0 * z1, x0 * x1 + z0 * z1)
        if (scale !in 0.5f..2f || yaw !in -1.2f..1.2f) return null
        val dx = ((a.x - oldA.x) + (b.x - oldB.x)) * 0.5f
        val dy = ((a.y - oldA.y) + (b.y - oldB.y)) * 0.5f
        val dz = ((a.z - oldA.z) + (b.z - oldB.z)) * 0.5f
        if (dx == 0f && dy == 0f && dz == 0f && scale == 1f && yaw == 0f) return null
        return Delta(dx, dy, dz, scale, yaw)
    }
}
