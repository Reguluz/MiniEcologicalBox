package dev.godot.picospatial

import kotlin.math.abs
import kotlin.math.atan2
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sign
import kotlin.math.sqrt

/** Pinch contacts in the SpatialView frame, in metres, with Y up. */
internal class TableGesture(private val verticalSurface: Boolean = false) {
    data class Contact(val id: Long, val x: Float, val y: Float, val z: Float, val uptimeMillis: Long = 0L) {
        val valid get() = x.isFinite() && y.isFinite() && z.isFinite()
        fun distanceTo(other: Contact): Float {
            val dx = x - other.x
            val dy = y - other.y
            val dz = z - other.z
            return sqrt(dx * dx + dy * dy + dz * dz)
        }

        fun discontinuousFrom(previous: Contact): Boolean {
            val step = distanceTo(previous)
            if (step > MAX_STEP) return true
            if (uptimeMillis == 0L || previous.uptimeMillis == 0L) return false
            // PICO's position3D falls back to XY with z=0 when the extra
            // spatial sample is missing. Ignore both ends of a depth dropout.
            if ((z == 0f || previous.z == 0f) && abs(z - previous.z) > MIN_SPAN) return true
            val elapsed = uptimeMillis - previous.uptimeMillis
            return elapsed < 0L || (elapsed > 250L && step > 0.012f) ||
                (elapsed > 0L && step > 0.016f + elapsed * 0.003f)
        }
    }

    data class Delta(val x: Float, val y: Float, val z: Float, val scale: Float, val yaw: Float)

    companion object {
        const val TARGET = "Tilt/Turntable"
        const val TAP_SLOP = 0.004f
        private const val MIN_SPAN = 0.035f
        private const val MAX_STEP = 0.20f

        // Compare against the last OUTPUT, not the last sensor sample.
        // Sub-millimetre motion therefore accumulates. Large moves have
        // unit gain and no temporal lag, even at a low frame rate.
        fun fineDelta(delta: Float, noise: Float = 0.0015f): Float = when {
            abs(delta) <= noise -> 0f
            abs(delta) >= 4f * noise -> delta
            else -> (delta - sign(delta) * noise) * (4f / 3f)
        }
    }

    private var first: Contact? = null
    private var second: Contact? = null
    private var dragging = false
    private var centreX = 0f
    private var centreY = 0f
    private var centreZ = 0f
    private var reportedSpan = 0f
    private var pendingYaw = 0f
    var consuming = false
        private set

    private fun rebase(a: Contact, b: Contact?) {
        centreX = if (b == null) a.x else (a.x + b.x) * 0.5f
        centreY = if (b == null) a.y else (a.y + b.y) * 0.5f
        centreZ = if (b == null) a.z else (a.z + b.z) * 0.5f
        reportedSpan = b?.distanceTo(a) ?: 0f
        pendingYaw = 0f
        dragging = false
    }

    private fun move(x: Float, y: Float, z: Float, scale: Float, yaw: Float): Delta? {
        val dx = fineDelta(x - centreX)
        val dy = fineDelta(y - centreY)
        val dz = fineDelta(z - centreZ, 0.0019f)
        if (dx == 0f && dy == 0f && dz == 0f && scale == 1f && yaw == 0f) return null
        centreX += dx
        centreY += dy
        centreZ += dz
        return Delta(dx, dy, dz, scale, yaw)
    }

    // Rebase on contact changes or tracking loss. Pointer order is immaterial.
    // A small single-hand movement is still a tap until it crosses the slop.
    fun update(points: List<Contact>, newContact: Boolean = false): Delta? {
        val pair = points.size == 2
        if (points.isEmpty() || points.size > 2 || points.any { !it.valid } ||
            (pair && points[0].id == points[1].id)) {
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
        first = a
        second = b
        if (newContact || oldA?.id != a.id || oldB?.id != b?.id) {
            rebase(a, b)
            consuming = pair || (oldB != null && !newContact)
            return null
        }
        if (a.discontinuousFrom(oldA) || (b != null && oldB != null && b.discontinuousFrom(oldB))) {
            rebase(a, b)
            consuming = true
            return null
        }
        if (b == null || oldB == null) {
            val x = a.x - centreX
            val y = a.y - centreY
            val z = a.z - centreZ
            if (!dragging && x * x + y * y + z * z <= TAP_SLOP * TAP_SLOP) return null
            consuming = true
            dragging = true
            return move(a.x, a.y, a.z, 1f, 0f)
        }

        val span = a.distanceTo(b)
        val previous = oldA.distanceTo(oldB)
        if (span < MIN_SPAN || previous < MIN_SPAN || span / previous !in 0.5f..2f) {
            rebase(a, b)
            return null
        }
        val x0 = oldB.x - oldA.x
        // Stage rays hit the same vertical sheet, so depth alone would
        // never provide a lever for turning. Map screen-up to forward.
        val z0 = if (verticalSurface) oldA.y - oldB.y else oldB.z - oldA.z
        val x1 = b.x - a.x
        val z1 = if (verticalSurface) a.y - b.y else b.z - a.z
        // Require a stable projected lever arm before interpreting twist.
        // Filter twist in metres of tangential travel and pinch in metres
        // of separation, independently of midpoint motion.
        val lever = sqrt(min(x0 * x0 + z0 * z0, x1 * x1 + z1 * z1))
        var yaw = 0f
        if (lever < max(MIN_SPAN, max(span, previous) * 0.20f)) {
            pendingYaw = 0f
        } else {
            val angle = atan2(z0 * x1 - x0 * z1, x0 * x1 + z0 * z1)
            if (abs(angle) > 1.2f) {
                rebase(a, b)
                return null
            }
            pendingYaw += angle
            yaw = fineDelta(pendingYaw, max(0.008f, 0.0025f / lever))
            pendingYaw -= yaw
        }
        val stretch = fineDelta(span - reportedSpan, max(0.0025f, reportedSpan * 0.005f))
        val nextSpan = reportedSpan + stretch
        val scale = nextSpan / reportedSpan
        reportedSpan = nextSpan
        return move((a.x + b.x) * 0.5f, (a.y + b.y) * 0.5f, (a.z + b.z) * 0.5f, scale, yaw)
    }
}
