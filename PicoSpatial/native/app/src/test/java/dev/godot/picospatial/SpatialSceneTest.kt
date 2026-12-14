package dev.godot.picospatial

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Test

class SpatialSceneTest {
    private fun node(id: String, parent: String? = null) = JSONObject()
        .put("id", id).put("parent_id", parent ?: JSONObject.NULL)
        .put("transform", JSONObject("""{"position":[0,0,0],"rotation":[0,0,0,1],"scale":[1,1,1]}"""))

    private fun doc(vararg nodes: JSONObject) = JSONObject().put("schema_version", 1)
        .put("window", JSONObject().put("title", "Window"))
        .put("nodes", JSONArray(nodes.toList()))

    private fun rejects(vararg nodes: JSONObject) {
        assertThrows(IllegalArgumentException::class.java) { SpatialScene.parse(doc(*nodes).toString()) }
    }

    @Test fun parentsMayFollowChildrenInTheExport() {
        val mesh = JSONObject().put("kind", "glb").put("path", "assets/sphere.glb")
        val result = SpatialScene.parse(doc(node("Mesh", ".").put("mesh", mesh), node(".")).toString())
        assertEquals(listOf(".", "Mesh"), result.nodes.map { it.id })
        assertEquals(SceneMesh.Glb("assets/sphere.glb"), result.nodes.last().mesh)
    }

    @Test fun rejectsBrokenHierarchies() {
        rejects(node("orphan", "missing"))
        rejects(node("same"), node("same"))
        rejects(node("A", "B"), node("B", "A"))
    }

    @Test fun runtimeSceneAndInteractionOverridesAreOptional() {
        val oldScene = SpatialScene.parse(doc(node(".")).toString())
        assertEquals(null, oldScene.runtimeScene)
        assertEquals(true, oldScene.nodes.single().visible)
        assertEquals("parent", interactionOwner(oldScene.nodes.single().selectable, ".", "parent"))
        val sceneDoc = doc(node("mesh").put("selectable", false).put("draggable", true).put("visible", false))
        sceneDoc.getJSONObject("window").put("mode", "planar")
        sceneDoc.put("runtime_scene", "res://project/demo.tscn")
        val parsed = SpatialScene.parse(sceneDoc.toString())
        assertEquals("res://project/demo.tscn", parsed.runtimeScene)
        val mesh = parsed.nodes.single()
        assertEquals(null, interactionOwner(mesh.selectable, mesh.id, "parent"))
        assertEquals(mesh.id, interactionOwner(mesh.draggable, mesh.id, "parent"))
        assertEquals(false, mesh.visible)
        rejects(node("mesh").put("draggable", 1))
        sceneDoc.put("runtime_scene", "res://../outside.tscn")
        assertThrows(IllegalArgumentException::class.java) { SpatialScene.parse(sceneDoc.toString()) }
    }

    @Test fun validatesNumbersAndQuaternion() {
        for ((key, vector) in listOf(
            "position" to """["1",0,0]""", "position" to "[1e100,0,0]",
            "rotation" to "[0,0,0,2]", "scale" to "[1,-1,1]", "scale" to "[1,1]",
        )) {
            val obj = node("bad")
            obj.getJSONObject("transform").put(key, JSONArray(vector))
            rejects(obj)
        }
        val badBox = JSONObject("""{"kind":"box","size_m":[1,1,1],"color":[1,1,1,2]}""")
        rejects(node("bad").put("mesh", badBox))
    }

    @Test fun rejectsExternalOrEscapingModelPaths() {
        for (path in listOf("../asset.glb", "assets/../outside.glb", "https://example.com/a.glb",
                "assets/sub%2foutside.glb", "assets/x.gltf")) {
            rejects(node("bad").put("mesh", JSONObject().put("kind", "glb").put("path", path)))
        }
    }

    @Test fun rejectsWrongVersionAndInvalidWindow() {
        for (version in listOf<Any>(2, "1", 1.5)) {
            assertThrows(IllegalArgumentException::class.java) {
                SpatialScene.parse(doc().put("schema_version", version).toString())
            }
        }
        val invalid = doc()
        invalid.getJSONObject("window").put("size_m", JSONArray("[0,1,1]"))
        assertThrows(IllegalArgumentException::class.java) { SpatialScene.parse(invalid.toString()) }
    }
}
