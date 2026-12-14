package dev.godot.picospatial

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import java.io.*
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.MessageDigest
import java.util.Base64

class PreviewProtocolTest {
    private val transform = """{"position":[0,0,0],"rotation":[0,0,0,1],"scale":[1,1,1]}"""
    private fun document() = JSONObject("""{"schema_version":1,"window":{"title":"预览"},"nodes":[]}""").also {
        it.getJSONArray("nodes").put(JSONObject().put("id", "Block").put("parent_id", JSONObject.NULL)
            .put("transform", JSONObject(transform)))
    }
    private fun message(scene: JSONObject, assets: JSONObject = JSONObject()) =
        JSONObject().put("type", "scene").put("revision", 1).put("scene", scene).put("assets", assets)

    @Test fun framesUseBigEndianUtf8ByteLengthAndRejectTruncation() {
        val msg = message(document())
        val bytes = ByteArrayOutputStream()
        DataOutputStream(bytes).writeFrame(msg)
        val encoded = bytes.toByteArray()
        assertEquals(encoded.size - 4, ByteBuffer.wrap(encoded).int)
        assertEquals(msg.toString(), DataInputStream(encoded.inputStream()).readFrame())
        assertThrows(EOFException::class.java) { DataInputStream(encoded.copyOf(encoded.size - 1).inputStream()).readFrame() }
        for (size in listOf(0, -1, PREVIEW_FRAME_LIMIT + 1)) {
            val sizeOnly = ByteBuffer.allocate(4).putInt(size).array()
            assertThrows(IllegalArgumentException::class.java) { DataInputStream(sizeOnly.inputStream()).readFrame() }
        }
    }

    @Test fun windowChangesAreRejectedAndTransformsCanBePatched() {
        val doc = document()
        val packaged = SpatialScene.parse(doc.toString())
        val node = doc.getJSONArray("nodes").getJSONObject(0)
        node.getJSONObject("transform").put("position", JSONArray("[2,0,0]"))
        node.put("visible", false)
        assertTrue(packaged.sameGeometry(PreviewScene.parse(message(doc), packaged).scene))
        node.put("draggable", true)
        assertFalse(packaged.sameGeometry(PreviewScene.parse(message(doc), packaged).scene))
        doc.getJSONObject("window").put("mode", "planar")
        assertThrows(IllegalArgumentException::class.java) { PreviewScene.parse(message(doc), packaged) }
    }

    private fun glb(json: String): ByteArray {
        val raw = json.toByteArray()
        val padded = (raw.size + 3) and -4
        val buf = ByteBuffer.allocate(20 + padded).order(ByteOrder.LITTLE_ENDIAN)
        buf.putInt(0x46546c67).putInt(2).putInt(buf.capacity()).putInt(padded).putInt(0x4e4f534a).put(raw)
        while (buf.hasRemaining()) buf.put(32.toByte())
        return buf.array()
    }

    private fun glbFrame(data: ByteArray): JSONObject {
        val hash = MessageDigest.getInstance("SHA-256").digest(data).joinToString("") { "%02x".format(it) }
        val path = "assets/$hash.glb"
        val scene = document()
        scene.getJSONArray("nodes").getJSONObject(0).put("mesh", JSONObject().put("kind", "glb").put("path", path))
        return message(scene, JSONObject().put(path, Base64.getEncoder().encodeToString(data)))
    }

    @Test fun validatesContentAddressedSelfContainedGlbsBeforeMounting() {
        val packaged = SpatialScene.parse(document().toString())
        val valid = glb("""{"asset":{"version":"2.0"}}""")
        val ok = glbFrame(valid)
        assertArrayEquals(valid, PreviewScene.parse(ok, packaged).glbs.values.single())
        val assets = ok.getJSONObject("assets")
        val path = assets.keys().next()
        assets.put(path, Base64.getEncoder().encodeToString(byteArrayOf(0)))
        assertThrows(IllegalArgumentException::class.java) { PreviewScene.parse(ok, packaged) }
        assets.remove(path)
        assertThrows(IllegalArgumentException::class.java) { PreviewScene.parse(ok, packaged) }
        assertThrows(IllegalArgumentException::class.java) { PreviewScene.parse(glbFrame(valid.copyOf(10)), packaged) }
        val external = glb("""{"asset":{"version":"2.0"},"images":[{"uri":"external.png"}]}""")
        assertThrows(IllegalArgumentException::class.java) { PreviewScene.parse(glbFrame(external), packaged) }
    }
}
