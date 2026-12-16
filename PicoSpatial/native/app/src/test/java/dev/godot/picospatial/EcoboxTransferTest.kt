package dev.godot.picospatial

import java.io.IOException
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class EcoboxTransferTest {
    @get:Rule val temp = TemporaryFolder()
    private val cache by lazy { EcoboxCache(temp.root, 1) }
    private val glb = ByteBuffer.allocate(24).order(ByteOrder.LITTLE_ENDIAN)
        .putInt(0x46546c67).putInt(2).putInt(24).putInt(4).putInt(0x4e4f534a).putInt(0x20207d7b).array()

    @Test fun rejectsInvalidOrOversizedTransfersBeforeCreatingFiles() {
        val malformed = listOf(
            glb.copyOf(12), glb.copyOf(32), glb.copyOf().also { it[0] = 0 },
            glb.copyOf().also { it[4] = 1 }, ByteArray(24 * 1024 * 1024 + 1)
        )
        for (bytes in malformed) {
            assertThrows(IllegalArgumentException::class.java) { cache.write(1, bytes) }
        }
        assertThrows(IllegalArgumentException::class.java) { cache.write(0, glb) }
        assertFalse(cache.file(1).exists())
    }

    @Test fun onlyCompletedFilesAreVisibleAndConsumedOnce() = runBlocking {
        cache.write(1, glb)
        val file = cache.file(1)
        assertEquals(listOf(file), file.parentFile!!.listFiles()!!.toList())
        val installed = mutableListOf<ByteArray>()
        val receiver = EcoboxReceiver(cache, { staged ->
            assertEquals(file, staged)
            assertEquals(glb.size.toLong(), staged.length())
            staged.readBytes()
        }, { installed.add(it) }, { error("Released active model") })
        assertTrue(receiver.replace(1))
        assertFalse(receiver.replace(1))
        assertArrayEquals(glb, installed.single())
        assertFalse(file.exists())
    }

    @Test fun failedDecodeOrInstallCleansUpWithoutReplacingTheVisibleModel() {
        val released = mutableListOf<String>()
        var visible = "initial"
        val receiver = EcoboxReceiver(cache, {
            if (it.length() == 0L) throw IOException("bad file")
            "candidate"
        }, {
            check(it != "candidate") { "Attachment failed" }
            visible = it
        }, { released.add(it) })
        cache.write(1, glb)
        cache.file(1).writeBytes(byteArrayOf())
        assertThrows(IOException::class.java) { runBlocking { receiver.replace(1) } }
        cache.write(2, glb)
        assertThrows(IllegalStateException::class.java) { runBlocking { receiver.replace(2) } }
        assertEquals("initial", visible)
        assertEquals(listOf("candidate"), released)
        assertFalse(cache.file(1).exists())
        assertFalse(cache.file(2).exists())
    }

    @Test fun missingFileDoesNotPreventTheNextRevisionFromLoading() {
        var visible = "initial"
        val receiver = EcoboxReceiver(cache, { file ->
            if (!file.isFile) throw IOException("evicted")
            file.name
        }, { visible = it }, { error("Released active model") })
        assertThrows(IOException::class.java) { runBlocking { receiver.replace(1) } }
        assertEquals("initial", visible)
        cache.write(2, glb)
        assertTrue(runBlocking { receiver.replace(2) })
        assertEquals(cache.file(2).name, visible)
        assertFalse(cache.file(2).exists())
    }

    @Test(timeout = 5000) fun newerRequestWinsEvenIfOlderDecodeIsAlreadyRunning() = runBlocking {
        for (revision in 1..3) cache.write(revision, glb)
        val started = CompletableDeferred<Unit>()
        val finish = CompletableDeferred<Unit>()
        var loads = 0
        val attached = mutableListOf<Int>()
        val released = mutableListOf<Int>()
        val receiver = EcoboxReceiver(cache, {
            started.complete(Unit)
            finish.await()
            ++loads
        }, { attached.add(it) }, { released.add(it) })
        val first = async { receiver.replace(1) }
        started.await()
        val queued = async(start = CoroutineStart.UNDISPATCHED) { receiver.replace(2) }
        val newest = async(start = CoroutineStart.UNDISPATCHED) { receiver.replace(3) }
        finish.complete(Unit)
        assertFalse(first.await())
        assertFalse(queued.await())
        assertTrue(newest.await())
        assertEquals(2, loads)
        assertEquals(listOf(2), attached)
        assertEquals(listOf(1), released)
        assertTrue(cache.file(1).parentFile!!.listFiles()!!.isEmpty())
    }

    @Test(timeout = 5000) fun closingWindowReleasesLateResultWithoutDeletingRestartedTransfer() = runBlocking {
        cache.write(1, glb)
        val started = CompletableDeferred<Unit>()
        val finish = CompletableDeferred<Unit>()
        var released = false
        val receiver = EcoboxReceiver(cache, {
            started.complete(Unit)
            finish.await()
            "decoded"
        }, { error("Window is gone") }, { released = true })
        val loading = async { receiver.replace(1) }
        started.await()
        loading.cancel()
        val restarted = EcoboxCache(temp.root, 2)
        restarted.write(1, glb)
        finish.complete(Unit)
        loading.join()
        assertTrue(released)
        cache.clear()
        assertFalse(cache.file(1).exists())
        assertArrayEquals(glb, restarted.file(1).readBytes())
    }
}
