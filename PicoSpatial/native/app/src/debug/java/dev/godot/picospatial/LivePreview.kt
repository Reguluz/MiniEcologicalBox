package dev.godot.picospatial

import android.content.Intent
import android.util.Log
import com.pico.spatial.core.ecs.Entity
import com.pico.spatial.core.ecs.ModelFormat
import com.pico.spatial.core.math.Vector3
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.EOFException
import java.net.InetSocketAddress
import java.net.Socket

private const val TAG = "GodotSpatialPreview"

internal fun previewToken(intent: Intent?): String? =
    intent?.getStringExtra("pico_live_preview_token")?.takeIf { it.matches(Regex("[a-fA-F0-9]{1,128}")) }

internal fun connectPreview(token: String, mounted: MountedScene): PreviewConnection = LivePreview(token, mounted)

private class LivePreview(token: String, private val mounted: MountedScene) : PreviewConnection {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val outgoing = Channel<JSONObject>(128)
    private val socket = Socket()
    private val packaged = mounted.scene
    // Scene commits and input callbacks access this field only on the main thread.
    private var appliedRevision = 0

    init {
        scope.launch {
            try {
                socket.connect(InetSocketAddress("127.0.0.1", 38671), 8000)
                socket.tcpNoDelay = true
                val output = DataOutputStream(socket.getOutputStream().buffered())
                output.writeFrame(JSONObject().put("type", "hello").put("version", 1).put("token", token))
                Log.i(TAG, "Connected to Godot editor")
                coroutineScope {
                    val writer = launch {
                        try {
                            for (message in outgoing) output.writeFrame(message)
                        } finally {
                            socket.close() // Also wakes the reader when writing fails.
                        }
                    }
                    try {
                        val input = DataInputStream(socket.getInputStream().buffered())
                        while (!socket.isClosed) receiveScene(input.readFrame())
                    } finally {
                        writer.cancel()
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: EOFException) {
                Log.i(TAG, "Editor ended live preview")
            } catch (e: Exception) {
                if (!socket.isClosed) Log.w(TAG, "Live preview disconnected: ${e.message}")
            } finally {
                outgoing.close()
                socket.close()
            }
        }
    }

    private suspend fun receiveScene(frame: String) {
        var revision = 0
        try {
            val message = JSONObject(frame)
            val raw = (message.get("revision") as? Number)?.toDouble() ?: error("Expected a numeric revision")
            require(raw >= 1 && raw <= Int.MAX_VALUE && raw == raw.toInt().toDouble()) { "Invalid scene revision" }
            revision = raw.toInt()
            val snapshot = PreviewScene.parse(message, packaged)
            withContext(Dispatchers.Main.immediate) {
                require(revision > appliedRevision) { "Revision $revision is stale" }
                val mode = applySnapshot(snapshot)
                send(JSONObject().put("type", "ack").put("revision", revision))
                appliedRevision = revision
                Log.i(TAG, "Applied revision=$revision mode=$mode nodes=${snapshot.scene.nodes.size}")
            }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (e: Exception) {
            val reason = e.message ?: e.javaClass.simpleName
            Log.w(TAG, "Rejected revision=$revision: $reason")
            send(JSONObject().put("type", "error").put("revision", revision).put("message", reason))
        }
    }

    private suspend fun applySnapshot(snapshot: PreviewScene): String {
        val previous = mounted.tree
        if (mounted.scene.sameGeometry(snapshot.scene)) {
            try {
                previous.applySceneTransforms(snapshot.scene.nodes)
            } catch (e: Exception) {
                previous.applySceneTransforms(mounted.scene.nodes)
                throw e
            }
            mounted.scene = snapshot.scene
            return "transforms"
        }
        val replacement = SpatialEntityTree()
        var attached = false
        try {
            replacement.populate(snapshot.scene) { path ->
                snapshot.glbs.getValue(path).inputStream().use { Entity.loadSuspend(it, ModelFormat.GLTF) }
            }
            mounted.content.addEntity(replacement.root)
            attached = true
            replacement.mountInput()
            mounted.content.removeEntity(previous.root)
        } catch (e: Throwable) {
            if (attached) mounted.content.removeEntity(replacement.root)
            replacement.close()
            throw e
        }
        mounted.tree = replacement
        mounted.scene = snapshot.scene
        previous.close()
        return "rebuild"
    }

    private fun send(message: JSONObject) {
        if (outgoing.trySend(message).isFailure) socket.close()
    }

    override fun event(kind: String, id: String?, delta: Vector3?) {
        if (appliedRevision == 0 || socket.isClosed) return
        val message = JSONObject().put("type", "event").put("revision", appliedRevision)
            .put("kind", kind).put("id", id ?: JSONObject.NULL)
        if (delta != null) message.put("delta", JSONArray(listOf(delta.x, delta.y, delta.z)))
        send(message)
    }

    override fun close() {
        socket.close()
        scope.cancel()
        outgoing.close()
    }
}
