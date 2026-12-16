package dev.godot.picospatial

import dev.godot.picospatial.RuntimeStartup.Stage
import org.junit.Assert.*
import org.junit.Test

class RuntimeStartupTest {
    @Test fun anyStalledStartupStageCanRecoverOnce() {
        for (stage in listOf(Stage.ENGINE, Stage.TERRAIN, Stage.MODEL, Stage.CONFIRM)) {
            val boot = RuntimeStartup(true)
            boot.advance(stage)
            assertTrue(boot.stage.timeoutMs > 0)
            assertTrue(boot.retry())
            assertTrue(boot.compatibility)
            assertEquals(Stage.ENGINE, boot.stage)
            boot.advance(stage)
            assertFalse(boot.retry())
        }
    }

    @Test fun onlyTheGamesConfirmationEndsTheWatchdog() {
        val boot = RuntimeStartup(true)
        assertTrue(boot.advance(Stage.TERRAIN))
        assertTrue(boot.advance(Stage.MODEL))
        assertTrue(boot.advance(Stage.CONFIRM))
        assertFalse(boot.advance(Stage.TERRAIN))
        assertFalse(boot.advance(Stage.CONFIRM))
        assertTrue(boot.advance(Stage.PLAYING))
        assertEquals(0L, boot.stage.timeoutMs)
        assertFalse(boot.retry())
    }

    @Test fun ordinaryScenesNeedNoModelCallback() {
        val boot = RuntimeStartup(false)
        boot.advance(Stage.TERRAIN)
        assertEquals(Stage.PLAYING, boot.stage)
        assertFalse(boot.retry())
    }
}
