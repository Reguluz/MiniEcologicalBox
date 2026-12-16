package dev.godot.picospatial

import android.app.Application
import android.content.Intent
import android.os.Bundle
import android.util.Log
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.pico.spatial.core.math.Vector3
import com.pico.spatial.ui.design.PicoTheme
import com.pico.spatial.ui.design.Text
import com.pico.spatial.ui.foundation.content.SpatialView
import com.pico.spatial.ui.foundation.dsl.DefaultWindowContainer
import com.pico.spatial.ui.foundation.dsl.launch
import com.pico.spatial.ui.foundation.gesture.TargetEntity
import com.pico.spatial.ui.foundation.gesture.detectSpatialPointerEvent
import com.pico.spatial.ui.foundation.gesture.detectSpatialTapGesture
import com.pico.spatial.ui.foundation.gesture.detectSpatialDragGesture
import com.pico.spatial.ui.platform.LengthUnit
import com.pico.spatial.ui.platform.LocalPhysicalLengthConverter
import com.pico.spatial.ui.platform.stub.SpatialLaunchActivity
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private const val TAG = "GodotSpatial"

class LaunchActivity : SpatialLaunchActivity() {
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
        if (getProcessName() == "$packageName:godot") return
        launch {
            DefaultWindowContainer {
                PicoTheme { SceneVolume() }
            }
        }
    }
}

@Composable
private fun SceneVolume() {
    val context = LocalContext.current
    val converter = LocalPhysicalLengthConverter.current
    val density = LocalDensity.current
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    var resumed by remember(lifecycle) { mutableStateOf(lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) }
    fun meters(px: Float) = converter.dpToLength(with(density) { px.toDp() }, LengthUnit.Meters)
    var mountedScene by remember { mutableStateOf<MountedScene?>(null) }
    var session by remember { mutableStateOf<RuntimeSession?>(null) }
    var preview by remember { mutableStateOf<PreviewConnection?>(null) }
    val token = LaunchActivity.liveToken
    var failure by remember { mutableStateOf<String?>(null) }
    DisposableEffect(Unit) {
        onDispose { mountedScene?.close() }
    }
    DisposableEffect(mountedScene, token, lifecycle) {
        val mounted = mountedScene
        val live = if (mounted != null && token != null) connectPreview(token, mounted) else null
        preview = live
        val bridge = if (mounted != null && token == null) connectRuntime(context, mounted.scene, mounted.tree) {
            Log.e(TAG, it)
            failure = it
        } else null
        session = bridge
        val observer = LifecycleEventObserver { _, _ ->
            resumed = lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)
            bridge?.setActive(resumed)
        }
        lifecycle.addObserver(observer)
        onDispose {
            lifecycle.removeObserver(observer)
            bridge?.close()
            live?.close()
            session = null
            preview = null
        }
    }
    Box(Modifier.fillMaxSize()) {
        SpatialView(
            modifier = Modifier.fillMaxSize().pointerInput(context, resumed, session) {
                if (!resumed) return@pointerInput
                detectSpatialTapGesture(context = context, targetedToEntity = null) { tap ->
                    mountedScene?.tree?.tap(tap.targetEntity, session)?.let { hit ->
                        Log.i(TAG, "selection_changed node_id=${hit.selection}")
                        preview?.event("tap", hit.id)
                        preview?.event("selection", hit.selection)
                    }
                }
            }.pointerInput(context, density, converter, resumed, session) {
                if (!resumed) return@pointerInput
                var owner: String? = null
                detectSpatialDragGesture(context,
                    targetedToEntity = TargetEntity.any { part ->
                        val id = mountedScene?.tree?.dragTarget(part)
                        id != null && (session == null || id != TableGesture.TARGET)
                    },
                    onDragStart = { _, value -> owner = mountedScene?.tree?.dragTarget(value.targetEntity) },
                    onDragEnd = { owner = null },
                    onDragCancel = { owner = null },
                ) { value ->
                    val id = owner ?: return@detectSpatialDragGesture
                    val d = value.dragAmount
                    mountedScene?.tree?.drag(id, Vector3(meters(d.x), meters(-d.y), meters(d.z)), session)?.let {
                        preview?.event("drag", id, it)
                    }
                }
            }.pointerInput(context, density, converter, resumed, session) {
                val runtime = session ?: return@pointerInput
                val tree = mountedScene?.tree ?: return@pointerInput
                if (!resumed) return@pointerInput
                // PICO latches each pointer's target at down. Only tray contacts
                // participate. The 3D points preserve a stationary-centre pinch.
                val gesture = TableGesture()
                detectSpatialPointerEvent(context,
                    targetedToEntity = TargetEntity.any { tree.dragTarget(it) == TableGesture.TARGET },
                ) { pointers ->
                    val hands = pointers.mapNotNull { pointer ->
                        if (!pointer.pressed) return@mapNotNull null
                        val p = pointer.position3D
                        TableGesture.Contact(pointer.pointerId.value, meters(p.x), meters(-p.y), meters(p.z))
                    }
                    val consumed = gesture.consuming
                    val motion = gesture.update(hands, pointers.any { it.isDownEvent() })
                    if (motion != null) {
                        if (hands.size == 2) runtime.transformTable(motion)
                        else tree.drag(TableGesture.TARGET, Vector3(motion.x, motion.y, motion.z), runtime)
                    }
                    // Main pass runs from the innermost modifier to the tap
                    // detector. Let genuine clicks through, never drag releases.
                    gesture.consuming || (hands.isEmpty() && consumed)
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
        failure?.let { Text(text = "Cannot display scene\n$it") }
    }
}
