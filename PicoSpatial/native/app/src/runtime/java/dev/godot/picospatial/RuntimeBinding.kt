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
import android.os.SystemClock
import android.util.Log
import com.pico.spatial.core.ecs.Entity
import com.pico.spatial.core.ecs.ModelFormat
import com.pico.spatial.core.math.Vector3
import dev.godot.picospatial.RuntimeStartup.Stage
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
    const val WORLD_READY = 11
}

internal fun connectRuntime(context: Context, scene: SpatialScene, tree: SpatialEntityTree,
                           onStatus: (String?) -> Unit, onError: (String) -> Unit): RuntimeSession =
    WindowRuntime(context.applicationContext, scene, tree, onStatus, onError)

private class WindowRuntime(
    private val context: Context, private val scene: SpatialScene, private val tree: SpatialEntityTree,
    private val onStatus: (String?) -> Unit,
    private val onError: (String) -> Unit,
) : RuntimeSession {
    private val main = Handler(Looper.getMainLooper())
    private val boot = RuntimeStartup(scene.nodes.any { it.id == "Tilt/Turntable/Landscape" })
    private var connection: GodotConnection? = null
    private var active = false
    private var closed = false
    private val timeout = Runnable { failed("等待超时") }
    private val hint = Runnable {
        val prefix = if (boot.compatibility) "兼容模式 · " else ""
        onStatus("${prefix}正在${boot.stage.label}…")
    }

    private fun arm() {
        main.removeCallbacks(timeout)
        main.removeCallbacks(hint)
        if (active && !closed && boot.stage.timeoutMs > 0) {
            main.postDelayed(timeout, boot.stage.timeoutMs)
            main.postDelayed(hint, if (boot.compatibility) 0L else 2_000L)
        } else onStatus(null)
    }

    private fun open() {
        val compat = boot.compatibility
        val service = if (compat) CompatibilityGodotService::class.java else SpatialGodotService::class.java
        connection = GodotConnection(context, scene.runtimeScene, tree, service, { next ->
            if (!closed && compat == boot.compatibility && boot.advance(next)) {
                Log.i("GodotSpatial", "Startup ${boot.stage}, compatibility=$compat")
                arm()
            }
        }, { reason ->
            // Binding can fail synchronously. Dispose only after construction
            // and ignore pending callbacks from the previous attempt.
            main.post { if (!closed && compat == boot.compatibility) failed(reason) }
        })
    }

    private fun failed(reason: String) {
        val detail = "${boot.stage.label}失败 · $reason"
        Log.w("GodotSpatial", "$detail (compatibility=${boot.compatibility})")
        main.removeCallbacks(timeout)
        main.removeCallbacks(hint)
        connection?.close()
        connection = null
        if (boot.retry()) {
            // The next host publishes a complete initial transform batch.
            // Keep the existing native scene until it replaces the model.
            if (active) {
                open()
                connection?.setActive(true)
                arm()
            }
        } else {
            closed = true
            onError(detail)
        }
    }

    override fun setActive(active: Boolean) {
        if (closed || active == this.active) return
        this.active = active
        if (active && connection == null) open()
        connection?.setActive(active)
        arm()
    }

    override fun tap(id: String) { connection?.tap(id) }
    override fun drag(id: String, delta: Vector3) { connection?.drag(id, delta) }
    override fun transformTable(delta: TableGesture.Delta) { connection?.transformTable(delta) }

    override fun close() {
        closed = true
        arm()
        connection?.close()
        connection = null
    }
}

private class GodotConnection(
    private val context: Context, private val scene: String?, private val tree: SpatialEntityTree,
    service: Class<out SpatialGodotService>,
    private val progress: (Stage) -> Unit,
    private val onError: (String) -> Unit,
) : ServiceConnection, RuntimeSession {
    private var remote: Messenger? = null
    private var closed = false
    private var active = false
    private var ready = false
    // The scene is visible before the bound process starts. Keep recent clicks
    // in order, but never replay a hand trajectory after the user lets go.
    private val startingTaps = ArrayDeque<Pair<Long, String>>()
    private var loggedInput = false
    private var loggedAck = false
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var receiver: EcoboxReceiver<Entity>? = null
    private val replies = Messenger(Handler(Looper.getMainLooper()) { message ->
        if (!closed && remote != null && message.replyTo == remote) when (message.what) {
            BridgeMessage.READY -> {
                ready = true
                progress(Stage.TERRAIN)
                Log.i("GodotSpatial", "Godot runtime ready, active=$active queued taps=${startingTaps.size}")
                val now = SystemClock.uptimeMillis()
                while (active && startingTaps.isNotEmpty()) {
                    val (expires, id) = startingTaps.removeFirst()
                    if (expires >= now) tap(id)
                }
            }
            BridgeMessage.TRANSFORMS -> try {
                tree.applyTransforms(JSONArray(message.data.getString("json")))
            } catch (e: Exception) {
                onError("Invalid Godot transform batch: ${e.message}")
            }
            BridgeMessage.ERROR -> {
                startingTaps.clear()
                onError(message.data.getString("reason") ?: "Godot runtime failed")
            }
            BridgeMessage.ECOBOX -> {
                progress(Stage.MODEL)
                receiveEcobox(message.data.getInt("revision"))
            }
            BridgeMessage.WORLD_READY -> progress(Stage.PLAYING)
        }
        true
    })
    private val bound = context.bindService(Intent(context, service), this, Context.BIND_AUTO_CREATE)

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
        if (!closed && !loggedAck) {
            loggedAck = true
            Log.i("GodotSpatial", "First ecobox ACK revision=$revision success=$success")
            if (success) progress(Stage.CONFIRM) else onError("首个模型加载失败")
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
            ready = false
            startingTaps.clear()
            if (!closed) onError("Godot service connection failed: ${e.message}")
        }
    }

    override fun onServiceConnected(name: ComponentName, binder: IBinder) {
        if (closed) return
        if (remote?.binder == binder) return
        if (remote != null) clearConnection()
        Log.i("GodotSpatial", "Opening Godot runtime, active=$active")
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

    private fun clearConnection() {
        scope.coroutineContext.cancelChildren()
        startingTaps.clear()
        loggedInput = false
        loggedAck = false
        receiver = null
        remote = null
        ready = false
    }

    override fun onServiceDisconnected(name: ComponentName) {
        clearConnection()
        if (!closed) onError("Godot runtime disconnected")
    }

    override fun onNullBinding(name: ComponentName) {
        clearConnection()
        if (!closed) onError("Android returned an empty Godot service binding")
    }

    override fun onBindingDied(name: ComponentName) {
        clearConnection()
        if (!closed) onError("Godot service binding expired. Reopen the app.")
    }

    override fun setActive(active: Boolean) {
        if (active == this.active) return
        this.active = active
        if (!active) startingTaps.clear()
        send(BridgeMessage.ACTIVE, Bundle().apply { putBoolean("active", active) })
    }

    private fun acceptInput(kind: String): Boolean {
        if (!loggedInput) {
            loggedInput = true
            Log.i("GodotSpatial", "First input $kind active=$active ready=$ready bound=${remote != null}")
        }
        return active && !closed && ready
    }

    override fun tap(id: String) {
        if (acceptInput("tap $id")) {
            send(BridgeMessage.TAP, Bundle().apply { putString("id", id) })
        } else if (active && !closed && bound) {
            if (startingTaps.size == 8) startingTaps.removeFirst()
            startingTaps.addLast((SystemClock.uptimeMillis() + 2000L) to id)
        }
    }

    override fun drag(id: String, delta: Vector3) {
        if (acceptInput("drag")) send(BridgeMessage.DRAG, Bundle().apply {
            putString("id", id)
            putFloatArray("delta", floatArrayOf(delta.x, delta.y, delta.z))
        })
    }

    override fun transformTable(delta: TableGesture.Delta) {
        if (acceptInput("transform")) send(BridgeMessage.TABLE_TRANSFORM, Bundle().apply {
            putFloatArray("delta", floatArrayOf(delta.x, delta.y, delta.z, delta.scale, delta.yaw))
        })
    }

    override fun close() {
        if (closed) return
        closed = true
        // Compose can dispose the window before ON_PAUSE. Pause Godot audio
        // explicitly instead of waiting for Android to destroy the service.
        setActive(false)
        clearConnection()
        scope.cancel()
        if (bound) context.unbindService(this)
    }
}
