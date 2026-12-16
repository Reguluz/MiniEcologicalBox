package dev.godot.picospatial

import dev.godot.picospatial.TableGesture.Contact

/** Capture the logical control on down. A release on a different child mesh
 * or without a second ray hit still belongs to the original control. */
internal class SpatialPointerRouter(
    private val enabled: (String) -> Boolean,
    private val tap: (String) -> Unit,
    private val drag: (String, TableGesture.Delta) -> Unit,
    private val transform: (TableGesture.Delta) -> Unit,
) {
    data class Pointer(val point: Contact, val down: Boolean, val up: Boolean,
                       val pressed: Boolean, val owner: SpatialInputs.Owners?)

    private class Capture(val target: SpatialInputs.Owners, val start: Contact) {
        var previous = start
        var moved = false
    }

    private val captures = mutableMapOf<Long, Capture>()
    private val table = TableGesture()

    fun update(pointers: List<Pointer>): Boolean {
        val hands = mutableListOf<Contact>()
        var claim = false
        var newHand = false
        // A cancellation can remove a pointer without an up. Never replay it
        // if the OS later recycles its ID.
        captures.keys.removeAll { id -> pointers.none { it.point.id == id } }
        for (pointer in pointers) {
            val p = pointer.point
            if (pointer.down) {
                captures.remove(p.id)
                val owner = pointer.owner ?: continue
                if (p.valid && (owner.tap != null || owner.drag != null)) {
                    captures[p.id] = Capture(owner, p)
                }
            }
            val press = captures[p.id] ?: continue
            val target = press.target
            val slider = target.drag
            // A ray that leaves the volume may have no position on release.
            // Trust the captured press, but discard invalid motion samples.
            if ((!p.valid && !pointer.up) || !enabled(slider ?: target.tap!!)) {
                captures.remove(p.id)
                continue
            }
            claim = true
            if (pointer.up || !pointer.pressed) {
                captures.remove(p.id)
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
            if (dx * dx + dy * dy > 0.018f * 0.018f) press.moved = true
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
