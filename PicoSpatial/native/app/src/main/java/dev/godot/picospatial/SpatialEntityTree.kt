package dev.godot.picospatial

import android.util.Log
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.pico.spatial.core.ecs.CollisionComponent
import com.pico.spatial.core.ecs.Entity
import com.pico.spatial.core.ecs.HoverEffectComponent
import com.pico.spatial.core.ecs.InteractableComponent
import com.pico.spatial.core.ecs.ModelComponent
import com.pico.spatial.core.ecs.ModelEntity
import com.pico.spatial.core.ecs.TransformComponent
import com.pico.spatial.core.ecs.resource.BlendingMode
import com.pico.spatial.core.ecs.resource.Material
import com.pico.spatial.core.ecs.resource.MeshResource
import com.pico.spatial.core.ecs.resource.PhysicallyBasedMaterial
import com.pico.spatial.core.ecs.resource.PhysicsMaterialResource
import com.pico.spatial.core.ecs.resource.Resource
import com.pico.spatial.core.ecs.resource.ShapeResource
import com.pico.spatial.core.math.Color4
import com.pico.spatial.core.math.Quat
import com.pico.spatial.core.math.Vector3
import java.io.Closeable
import org.json.JSONArray
import kotlin.math.abs
import kotlin.math.pow

/** Owns one SpatialView's ECS tree. All entry points run on the Android main thread. */
internal class SpatialEntityTree : Closeable {
    val root = Entity()
    var exploring by mutableStateOf(false)
        private set
    private var stage = false
    private var trayCollision: CollisionComponent? = null

    // A scaled tray collider would surround the observer and intercept
    // control rays. Only the fixed-size Surface receives drags in the Stage.
    fun changeSpace(inside: Boolean, pose: TransformComponent) {
        stage = inside
        root.components.set(pose)
        root.enabled = exploring == stage
        anchorIds.clear()
        for ((id, anchor) in anchors) anchorIds[anchor.id] = id
        val tray = anchors.getValue(TableGesture.TARGET).components
        if (inside) {
            trayCollision = tray[CollisionComponent::class.java]
            tray.remove(CollisionComponent::class.java)
        } else {
            trayCollision?.let { tray.set(it) }
            trayCollision = null
        }
    }

    private val ownedResources = mutableSetOf<Resource>()
    private lateinit var inputs: SpatialInputs
    private val anchorIds = mutableMapOf<Long, String>()
    private val boxes = mutableMapOf<String, HitBox>()
    private val legacyParts = mutableListOf<Entity>()
    private val anchors = mutableMapOf<String, Entity>()
    private val caps = mutableMapOf<String, ButtonCap>()
    var pointerRouter: SpatialPointerRouter? = null
    private val landscapeId = "Tilt/Turntable/Landscape"
    private var landscape: Entity? = null
    private val surfaces = mutableMapOf<String, MutableList<Surface>>()
    private var selected: String? = null
    private var loggedRuntimeTransform = false
    private var loggedMovement = false
    private val physics by lazy {
        PhysicsMaterialResource().also {
            it.toGlobal()
            ownedResources.add(it)
        }
    }
    private val highlight by lazy {
        PhysicallyBasedMaterial.create().also {
            retainMaterial(it)
            it.setBaseColor(Color4(1f, 0.55f, 0.04f, 1f))
        }
    }

    suspend fun populate(scene: SpatialScene, loadGlb: (suspend (String) -> Entity)? = null) {
        inputs = SpatialInputs(scene.nodes)
        for (node in scene.nodes) {
            val parent = node.parent?.let { caps[it]?.entity ?: anchors.getValue(it) } ?: root
            val anchor = Entity()
            attach(parent, anchor)
            anchors[node.id] = anchor
            anchor.setName(node.id)
            anchor.enabled = node.visible
            val rotation = node.rotation
            anchor.components.set(TransformComponent(node.position.vector(),
                Quat(rotation[0], rotation[1], rotation[2], rotation[3]), node.scale.vector()))
            val targets = inputs.owners(node.id)
            val (owner, dragOwner) = targets
            if (node.hitBox != null) boxes[node.id] = node.hitBox
            // Move artwork as a unit, including the active label and any
            // indicators. Never animate the collider or a slider's track.
            val artwork = if (node.hitBox != null && targets.pressTarget == node.id) {
                val child = Entity()
                attach(anchor, child)
                caps[node.id] = ButtonCap(child, dragOwner != null)
                child
            } else anchor
            val visual = when (val mesh = node.mesh) {
                is SceneMesh.Box -> createBox(mesh)
                is SceneMesh.Glb -> {
                    try {
                        loadGlb?.invoke(mesh.path) ?: Entity.loadSuspend("asset://${mesh.path}")
                    } catch (cancelled: kotlinx.coroutines.CancellationException) {
                        throw cancelled
                    } catch (error: Exception) {
                        throw IllegalArgumentException("Could not load '${mesh.path}' for '${node.id}'", error)
                    }
                }
                null -> continue
            }
            attach(artwork, visual)
            if (node.id == landscapeId) {
                require(owner == null && dragOwner == null) { "Landscape input must be on the turntable base" }
                landscape = visual
            }
            if (owner != null || dragOwner != null) collectParts(visual, owner, inputs.needsMeshCollider(node.id))
        }
    }

    /** Call once after SpatialViewContent.addEntity. IDs and native components now belong to this scene. */
    fun mountInput() {
        check(anchorIds.isEmpty()) { "Input already mounted" }
        for ((id, anchor) in anchors) anchorIds[anchor.id] = id
        for ((id, box) in boxes) {
            val anchor = anchors.getValue(id)
            val base = ShapeResource.createBox(box.size.vector()).also(ownedResources::add)
            val shape = if (box.center.all { it == 0f }) base
                else base.offsetByTranslation(box.center.vector()).also(ownedResources::add)
            anchor.components.set(CollisionComponent(mutableListOf(shape), physics))
            attachInput(anchor)
            // Some runtimes publish components at the end of the frame.
            // An immediate readback must never prevent the script service starting.
            if (anchor.components[CollisionComponent::class.java] == null ||
                anchor.components[InteractableComponent::class.java] == null) {
                Log.w("GodotSpatial", "Input components pending for '$id'")
            }
        }
        // Backward compatibility for scenes authored before hit_box was exported.
        var generated = 0
        for (part in legacyParts) {
            generated += part.createCollisionShapes(recursive = false)
            attachInput(part)
        }
        Log.i("GodotSpatial", "Spatial input: ${anchorIds.size} anchors, ${boxes.size} owner boxes, " +
            "${legacyParts.size} legacy meshes ($generated generated shapes)")
        legacyParts.clear()
    }

    private fun attachInput(entity: Entity) {
        entity.components.set(InteractableComponent())
        entity.components.set(HoverEffectComponent())
    }

    /** Keep the anchor's current rotation, scale and visibility. The caller owns
     * the replacement until both operations have succeeded on this frame. */
    fun replaceLandscape(replacement: Entity) {
        val anchor = anchors.getValue(landscapeId)
        val previous = checkNotNull(landscape)
        check(anchor.valid && anchor.addChild(replacement)) { "Cannot attach new landscape" }
        check(!previous.valid || previous.destroy()) { "Cannot retire previous landscape" }
        landscape = replacement
    }

    private fun attach(parent: Entity, child: Entity) {
        if (!parent.addChild(child)) {
            child.destroy()
            error("PICO ECS failed to attach child entity")
        }
    }

    private fun createBox(box: SceneMesh.Box): Entity {
        val rgba = box.color
        val blend = if (rgba[3] < 1f) BlendingMode.TRANSPARENT else BlendingMode.OPAQUE
        val material = PhysicallyBasedMaterial.create(blend).also(::retainMaterial)
        material.setBaseColor(Color4(linear(rgba[0]), linear(rgba[1]), linear(rgba[2]), rgba[3]))
        val mesh = MeshResource.createBox(size = box.size.vector()).also(ownedResources::add)
        return ModelEntity(mesh, material)
    }

    private fun collectParts(visual: Entity, owner: String?, legacy: Boolean) {
        val queue = ArrayDeque<Entity>()
        queue.add(visual)
        while (queue.isNotEmpty()) {
            val part = queue.removeFirst()
            queue.addAll(part.getChildren())
            val model = part.components[ModelComponent::class.java] ?: continue
            if (legacy) legacyParts.add(part)
            if (owner == null) continue
            val original = model.materials.toList().onEach(::retainMaterial)
            surfaces.getOrPut(owner) { mutableListOf() }.add(Surface(model, original))
        }
    }

    private fun retainMaterial(material: Material) {
        // Selection temporarily removes materials from the model that normally owns them.
        if (ownedResources.add(material)) material.toGlobal()
    }

    data class Tap(val id: String, val selection: String?)

    private fun resolve(part: Entity?): SpatialInputs.Owners? {
        var entity = part
        while (entity != null && entity.valid) {
            val id = anchorIds[entity.id]
            // Stop even on a disabled route (for example Landscape under Turntable).
            if (id != null) return inputs.active(id)
            if (entity === root) break
            entity = entity.getParent()
        }
        return null
    }

    fun tapTarget(part: Entity?): String? = resolve(part)?.tap
    fun dragTarget(part: Entity?): String? = resolve(part)?.drag

    fun isInputTarget(id: String): Boolean {
        val owners = inputs.active(id) ?: return false
        return owners.tap == id || owners.drag == id
    }

    fun press(id: String, down: Boolean) {
        caps[id]?.press(down)
    }

    fun cancelInput() {
        pointerRouter?.cancel()
        for (cap in caps.values) cap.reset()
    }

    private fun setVisible(id: String, visible: Boolean) {
        if (id == "Explore") {
            exploring = visible
            root.enabled = exploring == stage
        }
        if (!inputs.setVisible(id, visible)) return
        // A panel may close and reopen before another pointer event arrives.
        // Invalidate its old capture immediately, even if the button itself
        // retained its local visible flag.
        pointerRouter?.cancelHidden()
        for ((button, cap) in caps) if (cap.active && !isInputTarget(button)) cap.reset()
    }

    fun tap(target: Entity?, session: RuntimeSession?): Tap? = tapTarget(target)?.let { tapById(it, session) }

    fun tapById(id: String, session: RuntimeSession?): Tap? {
        val hit = id.takeIf { inputs.active(it)?.tap == it } ?: return null
        // The cap gives immediate feedback without replacing the label's material.
        if (session != null) {
            session.tap(hit)
            return Tap(hit, null)
        }
        val next = hit.takeUnless { it == selected }
        selected?.let { id -> surfaces[id]?.forEach { it.restore() } }
        next?.let { id ->
            surfaces[id]?.forEach { surface ->
                for (index in surface.original.indices) surface.model.materials[index] = highlight
            }
        }
        selected = next
        return Tap(hit, next)
    }

    fun drag(id: String, rootDelta: Vector3, session: RuntimeSession?): Vector3? {
        if (inputs.active(id)?.drag != id) return null
        val anchor = anchors[id] ?: return null
        if (!rootDelta.x.isFinite() || !rootDelta.y.isFinite() || !rootDelta.z.isFinite()) return null
        // Table motion should not speed up as the user shrinks the diorama.
        if (session != null && id == TableGesture.TARGET) {
            session.drag(id, rootDelta)
            return rootDelta
        }
        val parent = anchor.getParent() ?: return null
        // The gesture is in the SpatialView frame. Transform the vector through the parent's
        // inverse basis, including rotated and scaled ancestors, by subtracting two points.
        val endpoint = parent.convertPositionFrom(rootDelta, root)
        val origin = parent.convertPositionFrom(Vector3(0f, 0f, 0f), root)
        val delta = Vector3(endpoint.x - origin.x, endpoint.y - origin.y, endpoint.z - origin.z)
        if (session != null) {
            session.drag(id, delta)
        } else {
            val transform = anchor.components[TransformComponent::class.java] ?: return null
            val p = transform.position
            transform.setPosition(Vector3(p.x + delta.x, p.y + delta.y, p.z + delta.z))
        }
        return delta
    }

    fun applySceneTransforms(nodes: List<SceneNode>) {
        for (node in nodes) {
            val anchor = anchors.getValue(node.id)
            val transform = checkNotNull(anchor.components[TransformComponent::class.java])
            val r = node.rotation
            transform.setPosition(node.position.vector()).setQuaternion(Quat(r[0], r[1], r[2], r[3]))
                .setScaleVector(node.scale.vector())
            anchor.enabled = node.visible
            setVisible(node.id, node.visible)
        }
    }

    fun applyTransforms(updates: JSONArray) {
        for (i in 0 until updates.length()) {
            val update = updates.getJSONObject(i)
            val id = update.string("id")
            val anchor = anchors[id] ?: continue
            val position = update.numbers("position", 3)
            val rotation = update.numbers("rotation", 4)
            val scale = update.numbers("scale", 3, positive = true)
            require(abs(rotation.sumOf { it.toDouble() * it } - 1.0) < 0.002) { "Invalid runtime quaternion" }
            val transform = anchor.components[TransformComponent::class.java] ?: continue
            if (!loggedMovement) {
                val p = transform.position
                if (abs(p.x - position[0]) + abs(p.y - position[1]) + abs(p.z - position[2]) > 0.0001f) {
                    Log.i("GodotSpatial", "Godot moved node_id=${update.string("id")} position=$position")
                    loggedMovement = true
                }
            }
            transform.setPosition(position.vector()).setQuaternion(Quat(rotation[0], rotation[1], rotation[2], rotation[3]))
                .setScaleVector(scale.vector())
            if (update.has("visible")) {
                val visible = update.flag("visible", true)
                anchor.enabled = visible
                setVisible(id, visible)
            }
            if (!loggedRuntimeTransform) {
                Log.i("GodotSpatial", "Applied Godot transform node_id=${update.string("id")} position=$position")
                loggedRuntimeTransform = true
            }
        }
    }

    override fun close() {
        cancelInput()
        pointerRouter = null
        caps.clear()
        if (root.valid) root.destroy()
        anchorIds.clear()
        legacyParts.clear()
        boxes.clear()
        anchors.clear()
        landscape = null
        surfaces.clear()
        ownedResources.reversed().forEach { if (it.valid) it.close() }
        ownedResources.clear()
    }

    private data class Surface(val model: ModelComponent, val original: List<Material>) {
        fun restore() {
            original.forEachIndexed { index, material -> model.materials[index] = material }
        }
    }
}

private fun List<Float>.vector() = Vector3(this[0], this[1], this[2])

private fun linear(srgb: Float): Float =
    if (srgb <= 0.04045f) srgb / 12.92f else ((srgb + 0.055f) / 1.055f).pow(2.4f)
