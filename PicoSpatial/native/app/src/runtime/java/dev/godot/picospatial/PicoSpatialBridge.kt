package dev.godot.picospatial

import android.os.Bundle
import android.util.Log
import org.godotengine.godot.Godot
import org.godotengine.godot.plugin.GodotPlugin
import org.godotengine.godot.plugin.SignalInfo
import org.godotengine.godot.plugin.UsedByGodot
import org.json.JSONArray

internal class PicoSpatialBridge(godot: Godot, private val send: (Int, Bundle) -> Unit) : GodotPlugin(godot) {
    @Volatile var ready = false
        private set
    private var loggedBatch = false

    override fun getPluginName() = "PicoSpatialBridge"
    override fun getPluginSignals() = setOf(
        SignalInfo("entity_tapped", String::class.java),
        SignalInfo("entity_dragged", String::class.java, FloatArray::class.java),
    )

    @UsedByGodot
    fun runtime_ready() {
        ready = true
        send(BridgeMessage.READY, Bundle())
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
}
