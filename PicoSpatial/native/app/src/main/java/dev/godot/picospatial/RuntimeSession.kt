package dev.godot.picospatial

import com.pico.spatial.core.math.Vector3
import java.io.Closeable

internal interface RuntimeSession : Closeable {
    fun setActive(active: Boolean)
    fun tap(id: String)
    fun drag(id: String, delta: Vector3)
    fun transformTable(delta: TableGesture.Delta)
}
