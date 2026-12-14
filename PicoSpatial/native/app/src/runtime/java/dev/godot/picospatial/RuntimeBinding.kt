package dev.godot.picospatial

import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.RemoteException
import android.util.Log
import com.pico.spatial.core.math.Vector3
import org.json.JSONArray

internal object BridgeMessage {
    const val OPEN = 1
    const val ACTIVE = 2
    const val TAP = 3
    const val DRAG = 4
    const val READY = 5
    const val TRANSFORMS = 6
    const val ERROR = 7
}

internal fun connectRuntime(context: Context, scene: SpatialScene, tree: SpatialEntityTree,
                           onError: (String) -> Unit): RuntimeSession =
    GodotConnection(context.applicationContext, scene.runtimeScene, tree, onError)

private class GodotConnection(
    private val context: Context, private val scene: String?, private val tree: SpatialEntityTree,
    private val onError: (String) -> Unit,
) : ServiceConnection, RuntimeSession {
    private var remote: Messenger? = null
    private var closed = false
    private var active = false
    private var ready = false
    private val replies = Messenger(Handler(Looper.getMainLooper()) { message ->
        if (!closed) when (message.what) {
            BridgeMessage.READY -> {
                ready = true
                Log.i("GodotSpatial", "Godot runtime ready")
            }
            BridgeMessage.TRANSFORMS -> try {
                tree.applyTransforms(JSONArray(message.data.getString("json")))
            } catch (e: Exception) {
                onError("Invalid Godot transform batch: ${e.message}")
            }
            BridgeMessage.ERROR -> onError(message.data.getString("reason") ?: "Godot runtime failed")
        }
        true
    })
    private val bound = context.bindService(Intent(context, SpatialGodotService::class.java), this, Context.BIND_AUTO_CREATE)

    init {
        if (!bound) onError("Android could not bind the Godot runtime service")
    }

    private fun send(what: Int, data: Bundle) {
        try {
            remote?.send(Message.obtain(null, what).also { it.data = data; it.replyTo = replies })
        } catch (e: RemoteException) {
            onError("Godot service connection failed: ${e.message}")
        }
    }

    override fun onServiceConnected(name: ComponentName, binder: IBinder) {
        if (closed) return
        remote = Messenger(binder)
        send(BridgeMessage.OPEN, Bundle().apply { putString("scene", scene); putBoolean("active", active) })
    }

    override fun onServiceDisconnected(name: ComponentName) {
        remote = null
        ready = false
        if (!closed) onError("Godot runtime disconnected")
    }

    override fun setActive(active: Boolean) {
        if (active == this.active) return
        this.active = active
        send(BridgeMessage.ACTIVE, Bundle().apply { putBoolean("active", active) })
    }

    override fun tap(id: String) {
        if (ready) send(BridgeMessage.TAP, Bundle().apply { putString("id", id) })
    }

    override fun drag(id: String, delta: Vector3) {
        if (ready) send(BridgeMessage.DRAG, Bundle().apply {
            putString("id", id)
            putFloatArray("delta", floatArrayOf(delta.x, delta.y, delta.z))
        })
    }

    override fun close() {
        closed = true
        if (bound) context.unbindService(this)
        remote = null
    }
}
