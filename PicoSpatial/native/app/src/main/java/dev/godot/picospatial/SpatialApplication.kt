package dev.godot.picospatial

import android.app.Application
import android.content.Intent
import android.os.Bundle
import android.util.Log
import android.view.KeyEvent
import android.view.MotionEvent
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.pico.spatial.core.math.Vector3
import com.pico.spatial.ui.design.PicoTheme
import com.pico.spatial.ui.design.Text
import com.pico.spatial.ui.foundation.content.SpatialView
import com.pico.spatial.ui.foundation.dsl.DefaultWindowContainer
import com.pico.spatial.ui.foundation.dsl.launch
import com.pico.spatial.ui.foundation.dsl.Stage
import com.pico.spatial.ui.foundation.gesture.detectSpatialPointerEvent
import com.pico.spatial.ui.platform.LengthUnit
import com.pico.spatial.ui.platform.LocalPhysicalLengthConverter
import com.pico.spatial.ui.platform.containers.LocalSpatialNavigator
import com.pico.spatial.ui.platform.stub.SpatialLaunchActivity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private const val TAG = "GodotSpatial"

class LaunchActivity : SpatialLaunchActivity() {
    internal var gamepad: ControllerGamepad? = null

    override fun dispatchGenericMotionEvent(event: MotionEvent): Boolean =
        (hasWindowFocus() && gamepad?.motion(event) == true) || super.dispatchGenericMotionEvent(event)

    override fun dispatchKeyEvent(event: KeyEvent): Boolean =
        (hasWindowFocus() && gamepad?.key(event) == true) || super.dispatchKeyEvent(event)

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        if (!hasFocus) gamepad?.reset()
        super.onWindowFocusChanged(hasFocus)
    }

    internal companion object {
        var liveToken by mutableStateOf<String?>(null)
            private set
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        liveToken = previewToken(intent)
        super.onCreate(savedInstanceState)
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        liveToken = previewToken(intent)
    }
}

class SpatialApplication : Application() {
    override fun onCreate() {
        super.onCreate()
        // A scripted build runs Godot's native library in a private bound service process.
        if (getProcessName().startsWith("$packageName:godot")) return
        val handoff = StageHandoff()
        launch {
            DefaultWindowContainer {
                PicoTheme { SceneVolume(handoff) }
            }
            Stage(WALK_STAGE) {
                PicoTheme { WalkStage(handoff) }
            }
        }
    }
}

@Composable
private fun SceneVolume(handoff: StageHandoff) {
    val context = LocalContext.current
    val navigator = LocalSpatialNavigator.current
    val scope = rememberCoroutineScope()
    val inStage = handoff.owner != null
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    var visible by remember(lifecycle) { mutableStateOf(lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) }
    var mountedScene by remember { mutableStateOf<MountedScene?>(null) }
    var session by remember { mutableStateOf<RuntimeSession?>(null) }
    var preview by remember { mutableStateOf<PreviewConnection?>(null) }
    val token = LaunchActivity.liveToken
    var failure by remember { mutableStateOf<String?>(null) }
    var startup by remember { mutableStateOf<String?>(null) }
    DisposableEffect(Unit) {
        onDispose {
            handoff.release(mountedScene)
            mountedScene?.close()
        }
    }
    // Losing focus releases any previous hand without disabling a visible
    // shared volume. Its next down event still works while STARTED.
    val focused = LocalWindowInfo.current.isWindowFocused
    LaunchedEffect(focused) {
        if (!focused && handoff.owner == null) mountedScene?.tree?.cancelInput()
    }
    DisposableEffect(mountedScene, token, lifecycle) {
        val mounted = mountedScene
        val live = if (mounted != null && token != null) connectPreview(token, mounted) else null
        preview = live
        val bridge = if (mounted != null && token == null) connectRuntime(context, mounted.scene, mounted.tree, { startup = it }) {
            Log.e(TAG, it)
            failure = it
        } else null
        session = bridge
        // PICO shared volumes can remain STARTED while another window has focus.
        // Bind to visibility and synchronise on mount, including late service binds.
        fun syncVisibility() {
            visible = lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)
            handoff.windowVisible = visible
            if (handoff.owner == null) bridge?.setActive(visible)
        }
        Log.i(TAG, "Volume mounted=${mounted != null} lifecycle=${lifecycle.currentState}")
        val observer = LifecycleEventObserver { _, event ->
            if (handoff.owner == null && (event == Lifecycle.Event.ON_PAUSE || event == Lifecycle.Event.ON_STOP)) {
                mounted?.tree?.cancelInput()
            }
            syncVisibility()
        }
        lifecycle.addObserver(observer)
        syncVisibility()
        onDispose {
            lifecycle.removeObserver(observer)
            handoff.release(mounted)
            bridge?.close()
            live?.close()
            session = null
            preview = null
        }
    }
    LaunchedEffect(handoff.notice) {
        if (handoff.notice != null) {
            kotlinx.coroutines.delay(3_500)
            handoff.notice = null
        }
    }
    WindowControllers(session, visible && focused && !inStage)
    Box(Modifier.fillMaxSize()) {
        SpatialView(
            modifier = sceneInput(mountedScene, visible && !inStage, session, preview) {
                val mounted = mountedScene
                val runtime = session
                if (mounted != null && runtime != null && mounted.tree.isInputTarget("Header/Enter")) {
                    handoff.open(mounted, runtime, scope, navigator)
                }
            },
            initial = { content, _ ->
                val tree = SpatialEntityTree()
                var mounted = false
                try {
                    val loadedScene = withContext(Dispatchers.IO) {
                        context.assets.open("scene.json").bufferedReader().use { SpatialScene.parse(it.readText()) }
                    }
                    tree.populate(loadedScene)
                    content.addEntity(tree.root)
                    tree.mountInput()
                    mountedScene = MountedScene(content, tree, loadedScene)
                    mounted = true
                    Log.i(TAG, "Loaded '${loadedScene.title}' with ${loadedScene.nodes.size} exported nodes")
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    Log.e(TAG, "Cannot display scene", error)
                    failure = error.message ?: error.javaClass.simpleName
                } finally {
                    if (!mounted) tree.close()
                }
            },
        )
        if (failure != null) Text(text = "生态盒暂时无法运行\n$failure")
        else (startup ?: handoff.notice)?.let { Text(text = it) }
    }
}

@Composable
internal fun sceneInput(
    mountedScene: MountedScene?, visible: Boolean, session: RuntimeSession?,
    preview: PreviewConnection? = null, inStage: Boolean = false, onSwitch: () -> Unit,
): Modifier {
    val context = LocalContext.current
    val token = LaunchActivity.liveToken
    val converter = LocalPhysicalLengthConverter.current
    val density = LocalDensity.current
    val switch by rememberUpdatedState(onSwitch)
    fun meters(px: Float) = converter.dpToLength(with(density) { px.toDp() }, LengthUnit.Meters)
    return Modifier.fillMaxSize().pointerInput(context, density, converter, mountedScene, visible, session, inStage, token) {
        val mounted = mountedScene ?: return@pointerInput
        if (!visible) return@pointerInput
        val runtime = session
        if (token == null && runtime == null) return@pointerInput
        val router = SpatialPointerRouter(
            verticalSurface = inStage,
            enabled = { mounted.tree.isInputTarget(it) },
            tap = { id ->
                if (runtime != null && id == (if (inStage) "Explore/Leave" else "Header/Enter")) {
                    switch()
                } else mounted.tree.tapById(id, runtime)?.let { hit ->
                    preview?.event("tap", hit.id)
                    preview?.event("selection", hit.selection)
                }
            },
            drag = { id, d ->
                mounted.tree.drag(id, Vector3(d.x, d.y, d.z), runtime)?.let {
                    preview?.event("drag", id, it)
                }
            },
            transform = { runtime?.transformTable(it) },
            feedback = { id, pressed -> mounted.tree.press(id, pressed) },
        )
        var firstDown = true
        // One recognizer arbitrates taps, sliders and tray gestures. It
        // never requires a matching up UUID or a system TAP verdict.
        try {
            detectSpatialPointerEvent(context, targetedToEntity = null) { pointers ->
                // Live preview may have replaced the tree since the last down.
                val tree = mounted.tree
                tree.pointerRouter = router
                router.update(pointers.map { pointer ->
                    val down = pointer.isDownEvent()
                    val hit = if (down) {
                        val entity = pointer.targetedEntity
                        val tap = tree.tapTarget(entity)
                        val drag = tree.dragTarget(entity)
                        val surface = inStage && tap == null && (drag == "Explore/Surface" || entity == null)
                        SpatialInputs.Owners(tap, if (surface) TableGesture.TARGET else drag).also {
                            if (firstDown) {
                                Log.i(TAG, "First spatial down: entity=${entity?.id} tap=${it.tap} drag=${it.drag}")
                                firstDown = false
                            }
                        }
                    } else null
                    val p = pointer.position3D
                    val point = TableGesture.Contact(pointer.pointerId.value,
                        meters(p.x), meters(-p.y), if (p.z.isFinite()) meters(p.z) else 0f, pointer.uptimeMillis)
                    SpatialPointerRouter.Pointer(point, down, pointer.isUpEvent(), pointer.pressed, hit)
                })
            }
        } finally {
            val tree = mounted.tree
            if (tree.pointerRouter === router) {
                tree.cancelInput()
                tree.pointerRouter = null
            }
        }
    }
}
