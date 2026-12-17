package dev.godot.picospatial

import android.content.Context
import android.content.ContextWrapper
import android.hardware.input.InputManager
import android.view.Choreographer
import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.ui.platform.LocalContext
import androidx.lifecycle.compose.LocalLifecycleOwner

private tailrec fun Context.controllerHost(): LaunchActivity? = when (this) {
    is LaunchActivity -> this
    is ContextWrapper -> baseContext.controllerHost()
    else -> null
}

/** Only for conventional Android gamepads in the shared window. The host
 * activity owns the PICO Compose content, so no invisible focusable UI is needed. */
@Composable
internal fun WindowControllers(session: RuntimeSession?, active: Boolean) {
    val host = LocalLifecycleOwner.current as? LaunchActivity ?: LocalContext.current.controllerHost()
    if (!active || host == null || session == null) return
    val input = host.getSystemService(InputManager::class.java) ?: return
    DisposableEffect(host, session, input) {
        val pad = ControllerGamepad(session)
        input.registerInputDeviceListener(pad, null)
        host.gamepad = pad
        onDispose {
            if (host.gamepad === pad) host.gamepad = null
            input.unregisterInputDeviceListener(pad)
            pad.reset()
        }
    }
}

/** Android sends changes, unlike TrackingPack's continuous snapshots. Integrate
 * held controls on display frames and cancel immediately on focus/device loss. */
internal class ControllerGamepad(private val session: RuntimeSession) :
    InputManager.InputDeviceListener, Choreographer.FrameCallback {
    private val frames = Choreographer.getInstance()
    private val keys = mutableSetOf<Int>()
    private var deviceId: Int? = null
    private var sticks = ControllerAxes()
    private var lastFrame = 0L

    private fun selectDevice(id: Int) {
        if (deviceId != id) {
            reset()
            deviceId = id
        }
    }

    fun motion(event: MotionEvent): Boolean {
        if (!event.isFromSource(InputDevice.SOURCE_JOYSTICK)) return false
        val device = event.device ?: return false
        if (event.actionMasked == MotionEvent.ACTION_CANCEL) {
            if (deviceId == event.deviceId) reset()
            return true
        }
        if (event.actionMasked != MotionEvent.ACTION_MOVE) return false
        fun axis(code: Int) = event.getAxisValue(code)
        fun has(code: Int) = device.getMotionRange(code, event.source) != null
        val useZ = has(MotionEvent.AXIS_Z) && has(MotionEvent.AXIS_RZ)
        val next = ControllerAxes(
            right = axis(MotionEvent.AXIS_X) + axis(MotionEvent.AXIS_HAT_X),
            forward = -axis(MotionEvent.AXIS_Y) - axis(MotionEvent.AXIS_HAT_Y),
            turn = axis(if (useZ) MotionEvent.AXIS_Z else MotionEvent.AXIS_RX),
            zoom = -axis(if (useZ) MotionEvent.AXIS_RZ else MotionEvent.AXIS_RY),
        )
        // A trigger-only event can also be a JOYSTICK move. Do not swallow
        // changes to axes which this app doesn't bind.
        val previous = if (event.deviceId == deviceId) sticks else ControllerAxes()
        if (next == previous) return false
        selectDevice(event.deviceId)
        sticks = next
        schedule()
        return true
    }

    fun key(event: KeyEvent): Boolean {
        val device = event.device ?: return false
        if (!device.supportsSource(InputDevice.SOURCE_GAMEPAD) &&
            !device.supportsSource(InputDevice.SOURCE_JOYSTICK)) return false
        // Leave A/B, triggers, system back and ordinary keyboard navigation alone.
        when (event.keyCode) {
            KeyEvent.KEYCODE_DPAD_LEFT, KeyEvent.KEYCODE_DPAD_RIGHT,
            KeyEvent.KEYCODE_DPAD_UP, KeyEvent.KEYCODE_DPAD_DOWN,
            KeyEvent.KEYCODE_BUTTON_L1, KeyEvent.KEYCODE_BUTTON_R1,
            KeyEvent.KEYCODE_BUTTON_THUMBR -> Unit
            else -> return false
        }
        if (event.action == KeyEvent.ACTION_UP || event.isCanceled) {
            if (deviceId == event.deviceId && keys.remove(event.keyCode)) schedule()
            return true
        }
        if (event.action != KeyEvent.ACTION_DOWN) return false
        if (event.repeatCount > 0) return true
        selectDevice(event.deviceId)
        if (keys.add(event.keyCode)) {
            if (event.keyCode == KeyEvent.KEYCODE_BUTTON_THUMBR) session.tap("View/Center")
            else schedule()
        }
        return true
    }

    private fun schedule() {
        if (lastFrame != 0L) return
        lastFrame = System.nanoTime()
        frames.postFrameCallback(this)
    }

    override fun doFrame(frameTimeNanos: Long) {
        val seconds = ((frameTimeNanos - lastFrame) * 1e-9f).coerceAtLeast(0.001f)
        lastFrame = frameTimeNanos
        fun pressed(code: Int) = if (code in keys) 1f else 0f
        val motion = sticks.copy(
            right = sticks.right + pressed(KeyEvent.KEYCODE_DPAD_RIGHT) - pressed(KeyEvent.KEYCODE_DPAD_LEFT),
            forward = sticks.forward + pressed(KeyEvent.KEYCODE_DPAD_UP) - pressed(KeyEvent.KEYCODE_DPAD_DOWN),
            lift = pressed(KeyEvent.KEYCODE_BUTTON_R1) - pressed(KeyEvent.KEYCODE_BUTTON_L1),
        ).delta(seconds)
        if (motion == null || KeyEvent.KEYCODE_BUTTON_THUMBR in keys) {
            lastFrame = 0L
            return
        }
        session.transformTable(motion)
        frames.postFrameCallback(this)
    }

    fun reset() {
        frames.removeFrameCallback(this)
        lastFrame = 0L
        deviceId = null
        keys.clear()
        sticks = ControllerAxes()
    }

    override fun onInputDeviceAdded(id: Int) = Unit
    override fun onInputDeviceRemoved(id: Int) { if (id == deviceId) reset() }
    override fun onInputDeviceChanged(id: Int) { if (id == deviceId) reset() }
}
