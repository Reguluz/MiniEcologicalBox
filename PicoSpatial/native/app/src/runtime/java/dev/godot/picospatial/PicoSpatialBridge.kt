package dev.godot.picospatial

import android.os.Bundle
import android.util.Log
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import org.godotengine.godot.Godot
import org.godotengine.godot.plugin.GodotPlugin
import org.godotengine.godot.plugin.SignalInfo
import org.godotengine.godot.plugin.UsedByGodot
import org.json.JSONArray

internal class PicoSpatialBridge(godot: Godot, private val cache: EcoboxCache,
                                private val send: (Int, Bundle) -> Boolean) : GodotPlugin(godot) {
    @Volatile var ready = false
        private set
    private var loggedBatch = false
    private val writer = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private var lastRevision = 0
    private data class Publication(val revision: Int, val glb: ByteArray)
    private val pending = Channel<Publication>(Channel.CONFLATED, onUndeliveredElement = {
        published(it.revision, false)
    })

    init {
        writer.launch {
            cache.clear() // Discard any partial transfer left by an interrupted service.
            for ((revision, bytes) in pending) {
                var accepted = false
                try {
                    cache.write(revision, bytes)
                    ensureActive()
                    accepted = send(BridgeMessage.ECOBOX, Bundle().apply { putInt("revision", revision) })
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    Log.w("GodotSpatial", "Cannot publish ecobox $revision", error)
                } finally {
                    if (!accepted) {
                        cache.file(revision).delete()
                        published(revision, false)
                    }
                }
            }
        }
    }

    override fun getPluginName() = "PicoSpatialBridge"
    override fun getPluginSignals() = setOf(
        SignalInfo("entity_tapped", String::class.java),
        SignalInfo("entity_dragged", String::class.java, FloatArray::class.java),
        SignalInfo("table_transformed", FloatArray::class.java),
        // JNI registers boxed primitives as Object, while GodotPlugin rejects
        // primitive Class.isInstance() checks. Use one stable "revision:status" string.
        SignalInfo("ecobox_published_token", String::class.java),
    )

    @UsedByGodot
    fun runtime_ready() {
        ready = true
        send(BridgeMessage.READY, Bundle())
    }

    @UsedByGodot
    fun world_ready() {
        send(BridgeMessage.WORLD_READY, Bundle())
    }

    @UsedByGodot
    fun publish_ecobox(revision: Int, bytes: ByteArray) {
        if (revision <= lastRevision) return published(revision, false)
        lastRevision = revision
        if (!pending.trySend(Publication(revision, bytes)).isSuccess) published(revision, false)
    }

    fun published(revision: Int, success: Boolean) {
        if (ready) emitSignal("ecobox_published_token", "$revision:${if (success) 1 else 0}")
    }

    fun close() {
        ready = false
        pending.cancel()
        writer.cancel()
        cache.clear()
    }

    @UsedByGodot
    fun submit_transforms(updates_json: String) {
        if (!loggedBatch) {
            Log.i("GodotSpatial", "Received first Godot transform batch")
            loggedBatch = true
        }
        // Binder has a shared transaction limit. Keep each message below 64 KiB in UTF-16.
        if (updates_json.length <= 30_000) {
            sendBatch(updates_json)
            return
        }
        try {
            val updates = JSONArray(updates_json)
            val chunk = StringBuilder("[")
            for (i in 0 until updates.length()) {
                val item = updates.getJSONObject(i).toString()
                require(item.length < 30_000) { "A single transform exceeds the message size limit" }
                if (chunk.length + item.length >= 30_000) {
                    sendBatch(chunk.append(']').toString())
                    chunk.setLength(1)
                }
                if (chunk.length > 1) chunk.append(',')
                chunk.append(item)
            }
            if (chunk.length > 1) sendBatch(chunk.append(']').toString())
        } catch (e: Exception) {
            send(BridgeMessage.ERROR, Bundle().apply { putString("reason", "Invalid transform batch: ${e.message}") })
        }
    }

    private fun sendBatch(json: String) =
        send(BridgeMessage.TRANSFORMS, Bundle().apply { putString("json", json) })

    fun tap(id: String) = emitSignal("entity_tapped", id)
    fun drag(id: String, delta: FloatArray) = emitSignal("entity_dragged", id, delta)
    fun transformTable(delta: FloatArray) = emitSignal("table_transformed", delta)
}
