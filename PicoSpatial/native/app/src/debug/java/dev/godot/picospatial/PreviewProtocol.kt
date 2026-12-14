package dev.godot.picospatial

import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.MessageDigest
import java.util.Base64

internal const val PREVIEW_FRAME_LIMIT = 32 * 1024 * 1024

internal fun DataInputStream.readFrame(): String {
    val size = readInt()
    require(size in 1..PREVIEW_FRAME_LIMIT) { "Invalid preview frame length" }
    val data = ByteArray(size)
    readFully(data)
    return Charsets.UTF_8.newDecoder().decode(ByteBuffer.wrap(data)).toString()
}

internal fun DataOutputStream.writeFrame(message: JSONObject) {
    val bytes = message.toString().toByteArray(Charsets.UTF_8)
    require(bytes.size in 1..PREVIEW_FRAME_LIMIT) { "Invalid preview frame length" }
    writeInt(bytes.size)
    write(bytes)
    flush()
}

internal data class PreviewScene(val scene: SpatialScene, val glbs: Map<String, ByteArray>) {
    companion object {
        private val assetPath = Regex("assets/([0-9a-f]{64})\\.glb")

        fun parse(message: JSONObject, packaged: SpatialScene): PreviewScene {
            require(message.string("type") == "scene") { "Expected a scene frame" }
            val scene = SpatialScene.parse(message.getJSONObject("scene").toString())
            require(scene.title == packaged.title && scene.mode == packaged.mode && scene.size == packaged.size) {
                "Window title, mode, or dimensions changed. Rebuild the preview APK."
            }
            val referenced = scene.nodes.mapNotNull { (it.mesh as? SceneMesh.Glb)?.path }.toSet()
            val assets = message.getJSONObject("assets")
            require(assets.keys().asSequence().toSet() == referenced) { "GLB payloads must match the scene's asset paths" }
            val decoded = referenced.associateWith { path ->
                val name = assetPath.matchEntire(path) ?: error("Expected a SHA-256 GLB path: $path")
                val data = Base64.getDecoder().decode(assets.string(path))
                val hash = MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }
                require(hash == name.groupValues[1]) { "GLB checksum mismatch: $path" }
                validateGlb(data)
                data
            }
            return PreviewScene(scene, decoded)
        }
    }
}

private fun validateGlb(bytes: ByteArray) {
    require(bytes.size >= 20) { "GLB header is incomplete" }
    val buffer = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
    require(buffer.int == 0x46546c67 && buffer.int == 2 && buffer.int == bytes.size) { "Invalid GLB 2.0 header" }
    val jsonLength = buffer.int
    require(buffer.int == 0x4e4f534a && jsonLength in 1..buffer.remaining() && jsonLength % 4 == 0) {
        "Invalid GLB JSON chunk"
    }
    val model = JSONObject(String(bytes, buffer.position(), jsonLength, Charsets.UTF_8))
    require(model.getJSONObject("asset").string("version") == "2.0") { "Expected glTF 2.0" }
    for (key in listOf("buffers", "images")) {
        val entries = model.optJSONArray(key) ?: continue
        for (i in 0 until entries.length()) {
            val entry = entries.getJSONObject(i)
            require(!entry.has("uri") || entry.string("uri").startsWith("data:")) { "GLB contains an external $key URI" }
        }
    }
    buffer.position(buffer.position() + jsonLength)
    while (buffer.hasRemaining()) {
        require(buffer.remaining() >= 8) { "Incomplete GLB chunk" }
        val length = buffer.int
        buffer.int // Chunk type. glTF permits unknown chunks after the JSON chunk.
        require(length in 0..buffer.remaining() && length % 4 == 0) { "Invalid GLB chunk length" }
        buffer.position(buffer.position() + length)
    }
}

internal fun SpatialScene.sameGeometry(other: SpatialScene): Boolean = nodes.size == other.nodes.size &&
    nodes.zip(other.nodes).all { (a, b) ->
        a.id == b.id && a.parent == b.parent && a.mesh == b.mesh &&
            a.selectable == b.selectable && a.draggable == b.draggable
    }
