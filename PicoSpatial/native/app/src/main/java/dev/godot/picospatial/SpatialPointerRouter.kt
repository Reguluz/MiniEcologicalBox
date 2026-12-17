package dev.godot.picospatial

import dev.godot.picospatial.TableGesture.Contact
import kotlin.math.abs

/** Capture the logical control on down. A release on a different child mesh
 * or without a second ray hit still belongs to the original control. */
internal class SpatialPointerRouter(
    private val enabled: (String) -> Boolean,
    private val tap: (String) -> Unit,
    private val drag: (String, TableGesture.Delta) -> Unit,
    private val transform: (TableGesture.Delta) -> Unit,
    private val feedback: (String, Boolean) -> Unit = { _, _ -> },
    verticalSurface: Boolean = false,
) {
    data class Pointer(val point: Contact, val down: Boolean, val up: Boolean,
                       val pressed: Boolean, val owner: SpatialInputs.Owners?)

    private class Capture(val target: SpatialInputs.Owners, val start: Contact) {
        var previous = start
        var reported = start
        var moved = false

        fun outsideTap(point: Contact): Boolean {
            // Depth changes when a finger presses through a 3D button.
            val dx = point.x - start.x
            val dy = point.y - start.y
            val slop = if (target.drag == TableGesture.TARGET) TableGesture.TAP_SLOP else 0.018f
            return dx * dx + dy * dy > slop * slop
        }

        fun displacement(id: String, p: Contact): TableGesture.Delta? {
            val old = previous
            previous = p
            if (p.discontinuousFrom(old)) {
                reported = p
                moved = true
                return null
            }
            // All mixer and latitude tracks run parallel to the window's X
            // axis. A poke into the panel must not change the reading.
            val track = id.endsWith("/Track")
            val x = p.x - reported.x
            val dx = if (!track) TableGesture.fineDelta(x) else if (abs(x) >= 0.0012f) x else 0f
            val dy = if (track) 0f else TableGesture.fineDelta(p.y - reported.y)
            val dz = if (track) 0f else TableGesture.fineDelta(p.z - reported.z, 0.0019f)
            if (dx == 0f && dy == 0f && dz == 0f) return null
            reported = p.copy(x = reported.x + dx, y = reported.y + dy, z = reported.z + dz)
            moved = true
            return TableGesture.Delta(dx, dy, dz, 1f, 0f)
        }
    }

    private val captures = mutableMapOf<Long, Capture>()
    private val table = TableGesture(verticalSurface)

    private fun release(id: Long) {
        captures.remove(id)?.target?.pressTarget?.let { feedback(it, false) }
    }

    fun cancel() {
        captures.keys.toList().forEach(::release)
        table.update(emptyList())
    }

    fun cancelHidden() {
        if (captures.isEmpty()) return
        captures.filterValues { !enabled(it.target.drag ?: it.target.tap!!) }.keys.forEach(::release)
    }

    fun update(pointers: List<Pointer>): Boolean {
        val hands = mutableListOf<Contact>()
        var claim = false
        var newHand = false
        // A cancellation can remove a pointer without an up. Never replay it
        // if the OS later recycles its ID.
        captures.keys.filter { id -> pointers.none { it.point.id == id } }.forEach(::release)
        for (pointer in pointers) {
            val p = pointer.point
            if (pointer.down) {
                release(p.id)
                val owner = pointer.owner ?: continue
                val id = owner.drag ?: owner.tap ?: continue
                if (!p.valid || !enabled(id)) continue
                val button = owner.pressTarget
                // Only the tray accepts two hands. A second contact must not
                // fight a slider's owner or release a held button.
                if (id != TableGesture.TARGET && captures.values.any { (it.target.drag ?: it.target.tap) == id }) {
                    claim = true
                    continue
                }
                captures[p.id] = Capture(owner, p)
                if (button != null) feedback(button, true)
            }
            val press = captures[p.id] ?: continue
            val target = press.target
            val slider = target.drag
            // A ray that leaves the volume may have no position on release.
            // Trust the captured press, but discard invalid motion samples.
            if ((!p.valid && !pointer.up) || !enabled(slider ?: target.tap!!)) {
                release(p.id)
                continue
            }
            claim = true
            if (pointer.up || !pointer.pressed) {
                release(p.id)
                // A fast swipe can have a down and an up but no move event.
                if (pointer.up && !press.moved && (!p.valid || !press.outsideTap(p))) target.tap?.let(tap)
                continue
            }
            if (slider == TableGesture.TARGET) {
                newHand = newHand || pointer.down
                hands.add(p)
                continue
            }
            if (slider == null) {
                if (press.outsideTap(p)) release(p.id)
            } else press.displacement(slider, p)?.let { drag(slider, it) }
        }
        val motion = table.update(hands, newHand)
        if (table.consuming) hands.forEach { captures[it.id]?.moved = true }
        if (motion != null) {
            if (hands.size == 2) transform(motion) else drag(TableGesture.TARGET, motion)
        }
        return claim
    }
}
