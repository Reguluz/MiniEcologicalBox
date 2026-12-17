package dev.godot.picospatial

import android.util.Log
import androidx.activity.OnBackPressedCallback
import androidx.activity.OnBackPressedDispatcherOwner
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.pico.spatial.core.container.SpatialViewContent
import com.pico.spatial.core.ecs.Entity
import com.pico.spatial.core.ecs.TransformComponent
import com.pico.spatial.core.math.Quat
import com.pico.spatial.core.math.Vector3
import com.pico.spatial.tracking.hmd.HMDTrackingProvider
import com.pico.spatial.ui.foundation.content.SpatialView
import com.pico.spatial.ui.platform.containers.LocalSpatialNavigator
import com.pico.spatial.ui.platform.containers.OpenStageResult
import com.pico.spatial.ui.platform.containers.SpatialNavigator
import com.pico.spatial.ui.platform.containers.StageStyle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.sin

internal const val WALK_STAGE = "EcoWalk"
private const val TAG = "GodotSpatial"
private const val WINDOW_ID = "GodotScene"

// The shared window and Stage live in the same application. Transfer the
// actual entities, never start a second renderer, worker or soundscape.
internal class StageHandoff {
    class Owner(val mounted: MountedScene, val session: RuntimeSession) {
        var destination: SpatialViewContent? = null
        var windowParent: Entity? = null
        var entered = false
        var minimized = false

        fun restore(navigator: SpatialNavigator) {
            if (minimized) {
                minimized = !runCatching { navigator.restoreWindowContainer(WINDOW_ID) }.getOrDefault(false)
            }
        }
    }

    var owner by mutableStateOf<Owner?>(null)
        private set
    var windowVisible = true
    var notice by mutableStateOf<String?>(null)

    fun open(mounted: MountedScene, session: RuntimeSession, scope: CoroutineScope, navigator: SpatialNavigator) {
        if (owner != null) return
        val request = Owner(mounted, session)
        owner = request
        notice = null
        scope.launch {
            try {
                if (navigator.openStage(WALK_STAGE, StageStyle.Mixed) is OpenStageResult.Allowed) {
                    // Admission can precede the first SpatialView frame.
                    delay(12_000)
                    if (request.entered) return@launch
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                Log.w(TAG, "Cannot open exploration", error)
            }
            if (owner === request) {
                release(mounted)
                notice = "未能进入全空间，请稍后重试"
            }
        }
    }

    fun attach(request: Owner, content: SpatialViewContent, eyes: TransformComponent) {
        if (owner !== request || request.destination != null) return
        val mounted = request.mounted
        val tree = mounted.tree
        tree.cancelInput()
        request.windowParent = tree.root.getParent()
        request.destination = content
        mounted.content.removeEntity(tree.root)
        tree.root.enabled = false
        content.addEntity(tree.root)
        // HMD samples use Stage coordinates. The SpatialView may have a
        // non-identity parent even when it occupies the entire Stage.
        // SpatialViewContent.addEntity does not propagate addChild's result.
        val parent = checkNotNull(tree.root.getParent()) { "Stage did not mount the landscape" }
        check(tree.root.valid && parent !== request.windowParent) { "Landscape still belongs to the window" }
        val localEyes = TransformComponent(
            parent.convertPositionFrom(eyes.position, null),
            parent.convertRotationFrom(eyes.quaternion, null),
            Vector3(1f, 1f, 1f),
        )
        tree.changeSpace(true, localEyes)
        request.session.setActive(true)
        request.session.tap("Header/Enter")
        request.entered = true
        Log.i(TAG, "Stage attached, awaiting world transform")
    }

    fun release(mounted: MountedScene?) {
        val request = owner ?: return
        if (mounted == null || request.mounted !== mounted) return
        owner = null
        val tree = mounted.tree
        val session = request.session
        if (request.entered) {
            session.setActive(true)
            session.tap("Explore/Leave")
        }
        request.destination?.let { destination ->
            tree.cancelInput()
            tree.root.enabled = false
            runCatching { destination.removeEntity(tree.root) }
                .onFailure { Log.w(TAG, "Stage already detached", it) }
            try {
                mounted.content.addEntity(tree.root)
                val original = request.windowParent
                if (original != null && original.valid && tree.root.getParent() !== original) {
                    check(original.addChild(tree.root)) { "Window rejected the landscape" }
                }
                check(tree.root.valid && tree.root.getParent() != null) { "Landscape was detached" }
                tree.changeSpace(false, frame(Vector3(0f, 0f, 0f), 0f))
                Log.i(TAG, "Returned Stage landscape to window")
            } catch (error: Exception) {
                Log.e(TAG, "Cannot restore window entities", error)
                notice = "无法恢复沙盘，请重新打开应用"
            }
        }
        session.setActive(windowVisible)
    }
}

private fun frame(position: Vector3, yaw: Float) = TransformComponent(position,
    Quat(0f, sin(yaw * 0.5f), 0f, cos(yaw * 0.5f)), Vector3(1f, 1f, 1f))

// Stage space starts at the floor. Sample once, then leave all 6DoF head
// movement to the compositor. Never pitch or roll the horizon with the HMD.
private suspend fun initialEyes(): TransformComponent {
    try {
        val tracking = HMDTrackingProvider()
        try {
            tracking.start()
            val pose = withTimeoutOrNull(750L) {
                tracking.dataFlow.first {
                    val p = it.hmdPose.position
                    p.y in 0.25f..2.8f && p.x.isFinite() && p.z.isFinite()
                }.hmdPose
            }
            if (pose != null) {
                val q = pose.rotation
                val x = 2f * (q.w * q.y + q.x * q.z)
                val z = 1f - 2f * (q.x * q.x + q.y * q.y)
                return frame(pose.position, if (x * x + z * z > 0.01f) atan2(x, z) else 0f)
            }
        } finally {
            tracking.stop()
        }
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (error: Exception) {
        Log.w(TAG, "Using default Stage eye height", error)
    }
    return frame(Vector3(0f, 1.55f, 0f), 0f)
}

@Composable
internal fun WalkStage(handoff: StageHandoff) {
    val navigator = LocalSpatialNavigator.current
    val scope = rememberCoroutineScope()
    val request = handoff.owner
    if (request == null) {
        LaunchedEffect(Unit) { navigator.closeStage() }
        return
    }
    val mounted = request.mounted
    val session = request.session
    val host = LocalLifecycleOwner.current
    val lifecycle = host.lifecycle
    var visible by remember { mutableStateOf(lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)) }
    var closing by remember { mutableStateOf(false) }
    fun leave() {
        if (closing) return
        closing = true
        request.restore(navigator)
        scope.launch {
            try {
                // closeStage returns Unit even if the OS refused the close.
                // A real dismissal disposes this scope. Otherwise allow a retry.
                withTimeoutOrNull(2_500L) {
                    navigator.closeStage()
                    delay(1_500L)
                }
                if (handoff.owner === request) closing = false
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                Log.w(TAG, "Cannot close exploration", error)
                closing = false
            }
        }
    }
    val ready = mounted.tree.exploring
    val active = visible && ready && !closing
    LaunchedEffect(active) {
        if (active && !request.minimized) {
            request.minimized = runCatching { navigator.minimizeWindowContainer(WINDOW_ID) }
                .onFailure { Log.w(TAG, "Cannot minimize empty volume", it) }.getOrDefault(false)
        }
    }
    SpatialView(
        modifier = sceneInput(mounted, active, session, inStage = true, onSwitch = ::leave),
        initial = { content, _ ->
            try {
                handoff.attach(request, content, initialEyes())
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                Log.e(TAG, "Cannot transfer landscape to Stage", error)
                handoff.notice = "无法加载全空间，已返回沙盘"
                leave()
            }
        },
    )
    val navigation = remember(session) {
        object : RuntimeSession by session {
            override fun transformTable(delta: TableGesture.Delta) =
                session.transformTable(delta.forViewer())
        }
    }
    StageControllers(navigation, active && LocalWindowInfo.current.isWindowFocused, ::leave)
    LaunchedEffect(ready, closing) {
        if (!ready && !closing) {
            delay(6_000)
            handoff.notice = "全空间响应超时，已返回沙盘"
            leave()
        }
    }
    // Dispose before SpatialView tears down its content, including system back.
    DisposableEffect(request, lifecycle) {
        val observer = LifecycleEventObserver { _, _ ->
            visible = lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED)
            if (!lifecycle.currentState.isAtLeast(Lifecycle.State.RESUMED)) mounted.tree.cancelInput()
            if (request.entered) session.setActive(visible)
        }
        val back = object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() = leave()
        }
        (host as? OnBackPressedDispatcherOwner)?.onBackPressedDispatcher?.addCallback(host, back)
        lifecycle.addObserver(observer)
        onDispose {
            back.remove()
            lifecycle.removeObserver(observer)
            request.restore(navigator)
            if (handoff.owner === request) handoff.release(mounted)
        }
    }
}
