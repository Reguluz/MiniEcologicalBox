package dev.godot.picospatial

import dev.godot.picospatial.TableGesture.Contact

/** Capture the logical control on down. A release on a different child mesh
 * or without a second ray hit still belongs to the original control. */
internal class SpatialPointerRouter(
    private val enabled: (String) -> Boolean,
    private val tap: (String) -> Unit,
    private val drag: (String, TableGesture.Delta) -> Unit,
    private val transform: (TableGesture.Delta) -> Unit,
    private val feedback: (String, Boolean) -> Unit = { _, _ -> },
) {
    data class Pointer(val point: Contact, val down: Boolean, val up: Boolean,
                       val pressed: Boolean, val owner: SpatialInputs.Owners?)

    private class Capture(val target: SpatialInputs.Owners, val start: Contact) {
        var previous = start
        var moved = false
    }

    private val captures = mutableMapOf<Long, Capture>()
    private val table = TableGesture()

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
                // A second hand on an already held button must not release it
                // or generate a second click. Two hands on the tray are valid.
                if (button != null && captures.values.any { it.target.pressTarget == button }) {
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
                if (pointer.up && !press.moved) target.tap?.let(tap)
                continue
            }
            if (slider == TableGesture.TARGET) {
                newHand = newHand || pointer.down
                hands.add(p)
                continue
            }
            val dx = p.x - press.start.x
            val dy = p.y - press.start.y
            // Ignore depth when tapping with a fingertip through a button.
            if (dx * dx + dy * dy > 0.018f * 0.018f) {
                if (slider == null) {
                    release(p.id)
                    continue
                }
                press.moved = true
            }
            val old = press.previous
            if (slider != null && p.distanceTo(old) >= 0.001f) {
                press.previous = p
                press.moved = true
                if (p.distanceTo(old) <= 0.20f) {
                    drag(slider, TableGesture.Delta(p.x - old.x, p.y - old.y, p.z - old.z, 1f, 0f))
                }
            }
        }
        val motion = table.update(hands, newHand)
        if (table.consuming) hands.forEach { captures[it.id]?.moved = true }
        if (motion != null) {
            if (hands.size == 2) transform(motion) else drag(TableGesture.TARGET, motion)
        }
        return claim
    }
}
