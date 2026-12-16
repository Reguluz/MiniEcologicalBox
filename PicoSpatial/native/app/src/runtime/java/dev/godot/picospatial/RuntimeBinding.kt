package dev.godot.picospatial

import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.ServiceConnection
import android.content.res.AssetFileDescriptor
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.ParcelFileDescriptor
import android.os.RemoteException
import android.util.Log
import com.pico.spatial.core.ecs.Entity
import com.pico.spatial.core.ecs.ModelFormat
import com.pico.spatial.core.math.Vector3
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.cancelChildren
import kotlinx.coroutines.launch
import org.json.JSONArray

internal object BridgeMessage {
    const val OPEN = 1
    const val ACTIVE = 2
    const val TAP = 3
    const val DRAG = 4
    const val READY = 5
    const val TRANSFORMS = 6
    const val ERROR = 7
    const val ECOBOX = 8
    const val ECOBOX_RESULT = 9
    const val TABLE_TRANSFORM = 10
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
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var receiver: EcoboxReceiver<Entity>? = null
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
            BridgeMessage.ECOBOX -> receiveEcobox(message.data.getInt("revision"))
        }
        true
    })
    private val bound = context.bindService(Intent(context, SpatialGodotService::class.java), this, Context.BIND_AUTO_CREATE)

    init {
        if (!bound) onError("Android could not bind the Godot runtime service")
    }

    private fun receiveEcobox(revision: Int) = scope.launch {
        val success = try {
            receiver?.replace(revision) == true
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            // Keep the previous landscape playable on decode or attachment failure.
            Log.w("GodotSpatial", "Rejected ecobox $revision", error)
            false
        }
        if (!closed) send(BridgeMessage.ECOBOX_RESULT, Bundle().apply {
            putInt("revision", revision)
            putBoolean("success", success)
        })
    }

    private fun send(what: Int, data: Bundle) {
        try {
            remote?.send(Message.obtain(null, what).also { it.data = data; it.replyTo = replies })
        } catch (e: RemoteException) {
            if (!closed) onError("Godot service connection failed: ${e.message}")
        }
    }

    override fun onServiceConnected(name: ComponentName, binder: IBinder) {
        if (closed) return
        val session = System.nanoTime()
        receiver = EcoboxReceiver(
            EcoboxCache(context.cacheDir, session),
            load = { file ->
                // The descriptor overload maps the GLB read-only instead of copying it
                // into a Java byte array. Keep it open until the SDK finishes loading.
                val length = file.length()
                check(length > 0L) { "Missing or empty ecobox GLB" }
                val fd = ParcelFileDescriptor.open(file, ParcelFileDescriptor.MODE_READ_ONLY)
                AssetFileDescriptor(fd, 0L, length).use { Entity.loadSuspend(it, ModelFormat.GLTF) }
            },
            install = tree::replaceLandscape,
            release = { if (it.valid) it.destroy() },
        )
        remote = Messenger(binder)
        send(BridgeMessage.OPEN, Bundle().apply {
            putString("scene", scene)
            putBoolean("active", active)
            putLong("session", session)
        })
    }

    override fun onServiceDisconnected(name: ComponentName) {
        scope.coroutineContext.cancelChildren()
        receiver = null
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
        if (active && ready) send(BridgeMessage.TAP, Bundle().apply { putString("id", id) })
    }

    override fun drag(id: String, delta: Vector3) {
        if (active && ready) send(BridgeMessage.DRAG, Bundle().apply {
            putString("id", id)
            putFloatArray("delta", floatArrayOf(delta.x, delta.y, delta.z))
        })
    }

    override fun transformTable(delta: TableGesture.Delta) {
        if (active && ready) send(BridgeMessage.TABLE_TRANSFORM, Bundle().apply {
            putFloatArray("delta", floatArrayOf(delta.x, delta.y, delta.z, delta.scale, delta.yaw))
        })
    }

    override fun close() {
        if (closed) return
        closed = true
        // Compose can dispose the window before ON_PAUSE. Pause Godot audio
        // explicitly instead of waiting for Android to destroy the service.
        setActive(false)
        ready = false
        scope.cancel()
        receiver = null
        if (bound) context.unbindService(this)
        remote = null
    }
}
