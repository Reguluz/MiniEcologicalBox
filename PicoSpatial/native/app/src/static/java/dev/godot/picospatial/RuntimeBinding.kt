package dev.godot.picospatial

import android.content.Context

@Suppress("UNUSED_PARAMETER")
internal fun connectRuntime(context: Context, scene: SpatialScene, tree: SpatialEntityTree,
                           onStatus: (String?) -> Unit, onError: (String) -> Unit): RuntimeSession? = null
