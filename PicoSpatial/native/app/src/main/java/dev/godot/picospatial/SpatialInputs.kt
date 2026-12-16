package dev.godot.picospatial

/** The nearest exported node owns the routing decision, including explicit false flags. */
internal class SpatialInputs(nodes: List<SceneNode>) {
    data class Owners(val tap: String?, val drag: String?)

    private val byId = nodes.associateBy { it.id }
    private val hidden = nodes.filterNot { it.visible }.mapTo(mutableSetOf()) { it.id }
    private val targets = mutableMapOf<String, Owners>()

    init {
        // SpatialScene parses in parent-before-child order.
        for (node in nodes) {
            val parent = targets[node.parent]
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

    fun setVisible(id: String, visible: Boolean) {
        if (visible) hidden.remove(id) else hidden.add(id)
    }

    fun active(id: String): Owners? {
        var node = byId[id] ?: return null
        while (true) {
            if (node.id in hidden) return null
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
