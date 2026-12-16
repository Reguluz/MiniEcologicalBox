package dev.godot.picospatial

import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** Both application processes can access this private directory. Binder only carries a revision. */
internal class EcoboxCache(cacheDir: File, private val session: Long) {
    private val directory = File(cacheDir, "pico-ecobox")

    // A restarted Godot process begins again at revision 1. A decoder from
    // the previous session must never delete the replacement session's file.
    fun file(revision: Int) = File(directory, "$session-$revision.glb")

    fun write(revision: Int, bytes: ByteArray) {
        require(revision > 0 && bytes.size in 24..(24 * 1024 * 1024)) { "Invalid ecobox size or revision" }
        val header = ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN)
        require(header.int == 0x46546c67 && header.int == 2 && header.int == bytes.size) {
            "Expected a complete GLB 2 file"
        }
        directory.mkdirs()
        val tmp = File.createTempFile("$session-stage-", ".tmp", directory)
        try {
            tmp.writeBytes(bytes)
            Files.move(tmp.toPath(), file(revision).toPath(), StandardCopyOption.ATOMIC_MOVE)
        } finally {
            tmp.delete()
        }
    }

    fun clear() {
        // A slow Vulkan shutdown can overlap a compatibility startup. Only
        // remove this session's files and stale leftovers from previous runs.
        val stale = System.currentTimeMillis() - 24 * 60 * 60 * 1000L
        directory.listFiles()?.forEach {
            if (it.name.startsWith("$session-") || it.lastModified() < stale) it.delete()
        }
    }
}

/** Called on the spatial main thread. Only one native model is decoded at a time.
 * An in-flight decode can finish after another request or after the window closes. */
internal class EcoboxReceiver<T : Any>(
    private val cache: EcoboxCache,
    private val load: suspend (File) -> T,
    private val install: (T) -> Unit,
    private val release: (T) -> Unit,
) {
    private val decoding = Mutex()
    private var latest = 0

    suspend fun replace(revision: Int): Boolean {
        if (revision <= latest) return false
        latest = revision
        val file = cache.file(revision)
        var candidate: T? = null
        try {
            decoding.withLock {
                if (latest != revision) return false
                // Open and map the file off the main thread. Capture even a cancelled
                // request's result so that the main thread can destroy the unused entity.
                withContext(Dispatchers.IO + NonCancellable) {
                    candidate = load(file)
                }
                currentCoroutineContext().ensureActive()
                if (latest != revision) return false
                install(checkNotNull(candidate))
                candidate = null
                return true
            }
        } finally {
            file.delete()
            candidate?.let(release)
        }
    }
}
