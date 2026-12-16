package dev.godot.picospatial

import org.json.JSONArray
import org.json.JSONObject
import kotlin.math.abs

internal data class SpatialScene(val title: String, val nodes: List<SceneNode>, val runtimeScene: String?,
                                val mode: String, val size: List<Float>) {
    companion object {
        fun parse(json: String): SpatialScene {
            val doc = JSONObject(json)
            require((doc.get("schema_version") as? Number)?.toDouble() == 1.0) {
                "Unsupported scene schema_version (expected 1)"
            }
            val window = doc.getJSONObject("window")
            val title = window.string("title")
            require(!window.has("mode") || window.string("mode") in setOf("volumetric", "planar")) {
                "window.mode must be volumetric or planar"
            }
            val runtimeScene = if (doc.has("runtime_scene")) doc.string("runtime_scene").also {
                require(it.startsWith("res://") && (it.endsWith(".tscn") || it.endsWith(".scn")) &&
                    it.removePrefix("res://").split('/').none { part -> part == ".." || part.isEmpty() }) {
                    "runtime_scene must be a res:// scene path"
                }
            } else null
            val size = if (window.has("size_m")) window.numbers("size_m", 3, positive = true)
                else listOf(1.2f, 0.8f, 0.6f)
            val array = doc.getJSONArray("nodes")
            val byId = linkedMapOf<String, SceneNode>()
            for (index in 0 until array.length()) {
                val obj = array.getJSONObject(index)
                val id = obj.string("id")
                require(id !in byId) { "Duplicate node id '$id'" }
                try {
                    val parent = if (obj.get("parent_id") === JSONObject.NULL) null else obj.string("parent_id")
                    val transform = obj.getJSONObject("transform")
                    val rotation = transform.numbers("rotation", 4)
                    require(abs(rotation.sumOf { it.toDouble() * it } - 1.0) < 0.002) {
                        "rotation must be a normalized [x,y,z,w] quaternion"
                    }
                    val mesh = if (obj.has("mesh")) parseMesh(obj.getJSONObject("mesh")) else null
                    val selectable = obj.optionalFlag("selectable")
                    val draggable = obj.optionalFlag("draggable")
                    val hitBox = if (obj.has("hit_box")) {
                        require(selectable == true || draggable == true) { "hit_box requires an input owner" }
                        val box = obj.getJSONObject("hit_box")
                        HitBox(box.numbers("size_m", 3, positive = true), box.numbers("center_m", 3))
                    } else null
                    byId[id] = SceneNode(id, parent, transform.numbers("position", 3), rotation,
                        transform.numbers("scale", 3, positive = true), mesh,
                        selectable, draggable, obj.flag("visible", true), hitBox)
                } catch (error: Exception) {
                    throw IllegalArgumentException("Invalid node '$id': ${error.message}", error)
                }
            }

            // An exported child may precede its parent. Sorting here also detects cycles.
            val children = byId.values.groupBy { it.parent }
            for (parent in children.keys.filterNotNull()) {
                require(parent in byId) { "Missing parent node '$parent'" }
            }
            val order = mutableListOf<SceneNode>()
            val queue = ArrayDeque(children[null].orEmpty())
            while (queue.isNotEmpty()) {
                val node = queue.removeFirst()
                order += node
                queue.addAll(children[node.id].orEmpty())
            }
            require(order.size == byId.size) { "Scene contains a parent cycle" }
            return SpatialScene(title, order, runtimeScene, window.optString("mode", "volumetric"), size)
        }

        private fun parseMesh(obj: JSONObject): SceneMesh = when (val kind = obj.string("kind")) {
            "box" -> {
                val color = obj.numbers("color", 4)
                require(color.all { it in 0f..1f }) { "color must be sRGB RGBA in [0,1]" }
                SceneMesh.Box(obj.numbers("size_m", 3, positive = true), color)
            }
            "glb" -> {
                val path = obj.string("path")
                require(path.startsWith("assets/") && path.endsWith(".glb") &&
                    path.split('/').all { it.matches(Regex("[A-Za-z0-9._-]+")) && it != "." && it != ".." }) {
                    "Invalid packaged GLB asset path '$path'"
                }
                SceneMesh.Glb(path)
            }
            else -> error("Unsupported mesh kind '$kind'")
        }
    }
}

internal data class SceneNode(
    val id: String,
    val parent: String?,
    val position: List<Float>,
    val rotation: List<Float>,
    val scale: List<Float>,
    val mesh: SceneMesh?,
    val selectable: Boolean?,
    val draggable: Boolean?,
    val visible: Boolean,
    val hitBox: HitBox? = null,
)

internal data class HitBox(val size: List<Float>, val center: List<Float>)

internal sealed interface SceneMesh {
    data class Box(val size: List<Float>, val color: List<Float>) : SceneMesh
    data class Glb(val path: String) : SceneMesh
}

internal fun JSONObject.string(key: String): String =
    (get(key) as? String)?.takeIf { it.isNotBlank() } ?: error("'$key' must be a nonempty string")

private fun JSONObject.optionalFlag(key: String): Boolean? =
    if (!has(key)) null else get(key) as? Boolean ?: error("'$key' must be a boolean")

internal fun JSONObject.flag(key: String, default: Boolean): Boolean = optionalFlag(key) ?: default

internal fun JSONObject.numbers(key: String, length: Int, positive: Boolean = false): List<Float> {
    val array = get(key) as? JSONArray ?: error("'$key' must be an array")
    require(array.length() == length) { "'$key' requires $length elements" }
    return List(length) { index ->
        val value = (array.get(index) as? Number)?.toFloat() ?: error("'$key[$index]' must be numeric")
        require(value.isFinite() && (!positive || value > 0f)) { "Invalid '$key[$index]'" }
        value
    }
}
