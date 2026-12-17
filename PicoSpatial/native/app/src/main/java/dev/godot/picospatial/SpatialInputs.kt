package dev.godot.picospatial

/** The nearest exported node owns the routing decision, including explicit false flags. */
internal class SpatialInputs(nodes: List<SceneNode>) {
    data class Owners(val tap: String?, val drag: String?) {
        // Tracks and the tray must stay rigid while moving. The dock grip
        // should depress like a button, but it never sends a click.
        val pressTarget: String? get() = when (drag) {
            null -> tap
            "Dock/Handle" -> drag
            else -> null
        }
    }

    private val byId = nodes.associateBy { it.id }
    private val hidden = nodes.filterNot { it.visible }.mapTo(mutableSetOf()) { it.id }
    private val disabledMasks = mutableMapOf<String, String>()
    private val targets = mutableMapOf<String, Owners>()

    init {
        // SpatialScene parses in parent-before-child order.
        for (node in nodes) {
            val parent = targets[node.parent]
            if (node.parent != null && node.id == "${node.parent}/Disabled" && parent?.tap == node.parent) {
                disabledMasks[node.parent] = node.id
            }
            targets[node.id] = Owners(
                interactionOwner(node.selectable, node.id, parent?.tap),
                interactionOwner(node.draggable, node.id, parent?.drag),
            )
        }
    }

    fun owners(id: String): Owners = targets.getValue(id)

    fun needsMeshCollider(id: String): Boolean {
        val owner = owners(id)
        return (owner.tap != null && byId.getValue(owner.tap).hitBox == null) ||
            (owner.drag != null && byId.getValue(owner.drag).hitBox == null)
    }

    /** True when a previously valid capture may now be invalid. */
    fun setVisible(id: String, visible: Boolean): Boolean {
        val changed = if (visible) hidden.remove(id) else hidden.add(id)
        return changed && (!visible || id.endsWith("/Disabled"))
    }

    fun active(id: String): Owners? {
        var node = byId[id] ?: return null
        while (true) {
            if (node.id in hidden || disabledMasks[node.id]?.let { it !in hidden } == true) return null
            node = byId[node.parent] ?: break
        }
        return owners(id)
    }
}

internal fun interactionOwner(flag: Boolean?, id: String, inherited: String?): String? = when (flag) {
    true -> id
    false -> null
    null -> inherited
}
