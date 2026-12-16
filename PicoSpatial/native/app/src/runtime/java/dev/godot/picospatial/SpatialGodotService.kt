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

/** Godot 4.7 requires an attached surface, even for a logic-only project.
 * A private presentation supplies it without attaching any view to the PICO window. */
class SpatialGodotService : Service(), GodotHost {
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

    private val incoming = Messenger(Handler(Looper.getMainLooper()) { message ->
        val data = message.data
        when (message.what) {
            BridgeMessage.OPEN -> if (client == null) {
                client = message.replyTo
                bridge = PicoSpatialBridge(engine, EcoboxCache(cacheDir, data.getLong("session")), ::reply)
                requestedActive = data.getBoolean("active")
                startEngine(data.getString("scene"))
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
    override fun runOnHostThread(action: Runnable) {
        if (Looper.myLooper() == Looper.getMainLooper()) action.run() else main.post(action)
    }

    private fun startEngine(scene: String?) {
        try {
            // Release Android templates accept a main-pack override only inside the APK's assets.
            // The shared window is drawn by PICO. Godot only submits Vulkan
            // compute when rolling a seed, with its 3D render loop disabled.
            val args = listOf("--main-pack", "res://spatial_runtime.pck", "--rendering-method", "mobile",
                "--rendering-driver", "vulkan", "--disable-render-loop", "--disable_godot_splash")
            // Scene overrides are also disabled in the official AAR. The pack defines its main scene.
            if (scene != null) Log.i("GodotSpatial", "Starting PCK for exported scene $scene")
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

    private val startupTimeout = Runnable {
        if (!bridge.ready) fail("Godot did not call runtime_ready(). Check the exported PCK and its PicoSpatialRuntime scene node.")
    }

    private fun updateLifecycle() {
        if (!initialized || running == requestedActive) return
        running = requestedActive
        if (running) {
            engine.onStart(this)
            engine.onResume(this)
            if (!bridge.ready) main.postDelayed(startupTimeout, 30_000)
        } else {
            main.removeCallbacks(startupTimeout)
            engine.onPause(this)
            engine.onStop(this)
        }
    }

    private fun reply(what: Int, bundle: Bundle): Boolean {
        val target = client ?: return false
        return try {
            target.send(Message.obtain(null, what).also { it.data = bundle })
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
        // shutdown. This service is its only component in :godot, as in upstream GodotService.
        Process.killProcess(Process.myPid())
    }
}
