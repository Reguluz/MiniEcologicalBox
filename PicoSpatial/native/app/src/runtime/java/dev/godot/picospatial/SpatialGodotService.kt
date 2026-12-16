package dev.godot.picospatial

import android.app.Activity
import android.app.Presentation
import android.app.Service
import android.content.Intent
import android.graphics.PixelFormat
import android.hardware.display.DisplayManager
import android.hardware.display.VirtualDisplay
import android.media.ImageReader
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.Process
import android.os.RemoteException
import android.util.Log
import android.view.WindowManager
import org.godotengine.godot.Godot
import org.godotengine.godot.GodotHost

// Each Godot singleton can initialize only once per process. The second
// service can recover even if a driver blocks the first service's main loop.
class CompatibilityGodotService : SpatialGodotService()

/** Godot 4.7 requires an attached surface, even for a logic-only project.
 * A private presentation supplies it without attaching any view to the PICO window. */
open class SpatialGodotService : Service(), GodotHost {
    private val main = Handler(Looper.getMainLooper())
    private val engine by lazy { Godot.getInstance(applicationContext) }
    private lateinit var bridge: PicoSpatialBridge
    @Volatile private var client: Messenger? = null
    private var initialized = false
    private var requestedActive = false
    private var running = false
    private var reader: ImageReader? = null
    private var display: VirtualDisplay? = null
    private var presentation: Presentation? = null

    private val incoming: Messenger = Messenger(Handler(Looper.getMainLooper()) { message ->
        val sender = message.replyTo ?: return@Handler true
        if (message.what != BridgeMessage.OPEN && sender != client) return@Handler true
        val data = message.data
        when (message.what) {
            BridgeMessage.OPEN -> if (client == null) {
                client = sender
                bridge = PicoSpatialBridge(engine, EcoboxCache(cacheDir, data.getLong("session")), ::reply)
                requestedActive = data.getBoolean("active")
                startEngine(data.getString("scene"))
            } else if (client == sender) {
                requestedActive = data.getBoolean("active")
                updateLifecycle()
                if (bridge.ready) reply(BridgeMessage.READY, Bundle())
            } else {
                // The live runtime owns another window's model cache and transforms.
                // Report the conflict rather than accepting clicks for that window.
                sendTo(sender, BridgeMessage.ERROR, Bundle().apply {
                    putString("reason", "Another PICO window owns the Godot runtime. Close it and reopen the app.")
                })
            }
            BridgeMessage.ACTIVE -> { requestedActive = data.getBoolean("active"); updateLifecycle() }
            BridgeMessage.TAP -> data.getString("id")?.let(bridge::tap)
            BridgeMessage.ECOBOX_RESULT -> bridge.published(data.getInt("revision"), data.getBoolean("success"))
            BridgeMessage.DRAG -> {
                val id = data.getString("id")
                val delta = data.getFloatArray("delta")
                if (id != null && delta?.size == 3 && delta.all { it.isFinite() }) bridge.drag(id, delta)
            }
            BridgeMessage.TABLE_TRANSFORM -> {
                val delta = data.getFloatArray("delta")
                if (delta?.size == 5 && delta.all { it.isFinite() } && delta[3] > 0f) bridge.transformTable(delta)
            }
        }
        true
    })

    override fun onBind(intent: Intent): IBinder = incoming.binder
    override fun getActivity(): Activity? = null
    override fun getGodot(): Godot = engine
    override fun onGodotSetupCompleted() {
        Log.i("GodotSpatial", "Godot setup completed")
    }
    override fun onGodotMainLoopStarted() {
        Log.i("GodotSpatial", "Godot main loop started")
    }
    override fun runOnHostThread(action: Runnable) {
        if (Looper.myLooper() == Looper.getMainLooper()) action.run() else main.post(action)
    }

    private fun startEngine(scene: String?) {
        try {
            // Release Android templates accept a main-pack override only inside the APK's assets.
            // Both modes keep the same native PICO renderer. Only Godot's
            // private script host needs a different backend on a failed boot.
            val compat = this is CompatibilityGodotService
            val args = listOf("--main-pack", "res://spatial_runtime.pck",
                "--rendering-method", if (compat) "gl_compatibility" else "mobile",
                "--rendering-driver", if (compat) "opengl3" else "vulkan",
                "--disable-render-loop", "--disable_godot_splash")
            // Scene overrides are also disabled in the official AAR. The pack defines its main scene.
            if (scene != null) Log.i("GodotSpatial", "Starting PCK for exported scene $scene compat=$compat")
            check(engine.initEngine(this@SpatialGodotService, args, setOf(bridge))) { "Godot initialization failed" }
            val view = checkNotNull(engine.onInitRenderView(this@SpatialGodotService)) { "No Godot render view" }
            val frames = ImageReader.newInstance(32, 32, PixelFormat.RGBA_8888, 2)
            reader = frames
            frames.setOnImageAvailableListener({ it.acquireLatestImage()?.close() }, main)
            val flags = DisplayManager.VIRTUAL_DISPLAY_FLAG_OWN_CONTENT_ONLY or DisplayManager.VIRTUAL_DISPLAY_FLAG_PRESENTATION
            val privateDisplay = checkNotNull(getSystemService(DisplayManager::class.java)
                .createVirtualDisplay("Godot script runtime", 32, 32, 160, frames.surface, flags))
            display = privateDisplay
            presentation = Presentation(this@SpatialGodotService, privateDisplay.display).also {
                it.window?.addFlags(WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE or WindowManager.LayoutParams.FLAG_NOT_TOUCHABLE)
                it.setContentView(view)
                it.show()
            }
            initialized = true
            updateLifecycle()
        } catch (e: Exception) {
            fail("Cannot start Godot: ${e.message}")
        } catch (e: LinkageError) {
            fail("Cannot load Godot native library: ${e.message}")
        }
    }

    private fun updateLifecycle() {
        if (!initialized || running == requestedActive) return
        running = requestedActive
        Log.i("GodotSpatial", "Godot service active=$running ready=${bridge.ready}")
        if (running) {
            engine.onStart(this)
            engine.onResume(this)
        } else {
            engine.onPause(this)
            engine.onStop(this)
        }
    }

    private fun reply(what: Int, bundle: Bundle): Boolean {
        val target = client ?: return false
        return sendTo(target, what, bundle)
    }

    private fun sendTo(target: Messenger, what: Int, bundle: Bundle): Boolean {
        return try {
            target.send(Message.obtain(null, what).also { it.data = bundle; it.replyTo = incoming })
            true
        } catch (e: RemoteException) {
            Log.w("GodotSpatial", "PICO window disconnected", e)
            false
        }
    }

    private fun fail(reason: String) {
        Log.e("GodotSpatial", reason)
        reply(BridgeMessage.ERROR, Bundle().apply { putString("reason", reason) })
    }

    override fun onGodotForceQuit(instance: Godot) {
        runOnHostThread { if (initialized) fail("The Godot project exited") }
    }

    override fun onDestroy() {
        main.removeCallbacksAndMessages(null)
        requestedActive = false
        updateLifecycle()
        val shouldDestroy = initialized
        initialized = false
        if (::bridge.isInitialized) bridge.close()
        client = null
        if (shouldDestroy) engine.onDestroy(this)
        presentation?.dismiss()
        display?.release()
        reader?.close()
        super.onDestroy()
        // Godot's Android singleton is process-wide and cannot initialize a second project after
        // shutdown. Each service owns its private process, as in upstream GodotService.
        Process.killProcess(Process.myPid())
    }
}
