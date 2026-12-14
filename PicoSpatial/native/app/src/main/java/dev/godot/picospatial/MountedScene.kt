package dev.godot.picospatial

import com.pico.spatial.core.container.SpatialViewContent
import com.pico.spatial.core.math.Vector3
import java.io.Closeable

/** One SpatialView owns the current tree, including any replacement installed during preview. */
internal class MountedScene(val content: SpatialViewContent, var tree: SpatialEntityTree, var scene: SpatialScene) {
    fun close() = tree.close()
}

internal interface PreviewConnection : Closeable {
    fun event(kind: String, id: String?, delta: Vector3? = null)
}
