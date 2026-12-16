package dev.godot.picospatial

import dev.godot.picospatial.TableGesture.Contact
import dev.godot.picospatial.SpatialPointerRouter.Pointer
import org.junit.Assert.*
import org.junit.Test

class SpatialPointerRouterTest {
    private val clicks = mutableListOf<String>()
    private val drags = mutableListOf<Pair<String, TableGesture.Delta>>()
    private val transforms = mutableListOf<TableGesture.Delta>()
    private val hidden = mutableSetOf<String>()
    private val router = SpatialPointerRouter(
        { it !in hidden }, clicks::add, { id, d -> drags.add(id to d) }, transforms::add)
    private val button = SpatialInputs.Owners("Controls/Shuffle", null)
    private val tray = SpatialInputs.Owners(TableGesture.TARGET, TableGesture.TARGET)
    private val slider = SpatialInputs.Owners(null, "Latitude/Track")
    private fun touch(x: Float, owner: SpatialInputs.Owners? = null, id: Long = 1, up: Boolean = false) =
        Pointer(Contact(id, x, 0f, 0f), owner != null, up, !up, owner)

    @Test fun releaseDoesNotNeedASecondMatchingHit() {
        assertTrue(router.update(listOf(touch(.1f, button))))
        router.update(listOf(touch(.104f)))
        router.update(listOf(touch(.105f, up = true)))
        assertFalse(router.update(listOf(touch(.105f, up = true))))
        assertEquals(listOf(button.tap), clicks)
        assertTrue(drags.isEmpty())
    }

    @Test fun missingTargetHiddenControlAndCancelledPressNeverActivate() {
        assertFalse(router.update(listOf(touch(0f, SpatialInputs.Owners(null, null)))))
        router.update(listOf(touch(.1f, button)))
        router.update(emptyList())
        router.update(listOf(touch(.1f, up = true)))
        router.update(listOf(touch(.1f, button)))
        hidden.add(button.tap!!)
        router.update(listOf(touch(.1f, up = true)))
        hidden.clear()
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(.25f)))
        router.update(listOf(touch(.1f, up = true)))
        assertTrue(clicks.isEmpty())
    }

    @Test fun missingReleaseCoordinatesStillCompleteTheCapturedTap() {
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(Float.NaN, up = true)))
        assertEquals(listOf(button.tap), clicks)
        router.update(listOf(touch(.1f, button)))
        router.update(listOf(touch(Float.NaN)))
        router.update(listOf(touch(.1f, up = true)))
        assertEquals(1, clicks.size)
    }

    @Test fun sliderRemainsSeparateFromMovingTray() {
        router.update(listOf(touch(.1f, slider), touch(.2f, tray, 2)))
        router.update(listOf(touch(.12f), touch(.25f, id = 2)))
        router.update(listOf(touch(.12f, up = true), touch(.25f, id = 2, up = true)))
        assertEquals(listOf(slider.drag, tray.drag), drags.map { it.first })
        assertEquals(.02f, drags[0].second.x, .0001f)
        assertTrue(clicks.isEmpty() && transforms.isEmpty())
    }

    @Test fun pinchCanChangeHandsAndNeverReopensTheHiddenInterface() {
        router.update(listOf(touch(-.1f, tray)))
        router.update(listOf(touch(-.1f), touch(.1f, tray, 2)))
        router.update(listOf(touch(.15f, id = 2), touch(-.15f)))
        router.update(listOf(touch(.15f, id = 2, up = true), touch(-.15f)))
        router.update(listOf(touch(-.15f, up = true)))
        assertTrue(clicks.isEmpty() && drags.isEmpty())
        assertEquals(1.5f, transforms.single().scale, .0001f)
        router.update(listOf(touch(.0f, tray)))
        router.update(listOf(touch(.0f, up = true)))
        assertEquals(listOf(tray.tap), clicks)
    }
}
